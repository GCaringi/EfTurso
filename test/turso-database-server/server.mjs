// Test-only server: SQL over HTTP (Hrana 3, JSON) in front of the real engine of Turso Database.
//
// Turso has no local server that EfTurso can use with this engine: `sqld` is libSQL, and
// `tursodb --sync-server` only has /v2/pipeline without transactions over several requests. The SQL, the
// types, the constraints and the conflicts seen through this file are those of the engine. The protocol is
// NOT: it is written here, so a green run proves nothing about the network behavior of Turso Cloud.
//
// As on Turso Cloud: MVCC mode, foreign keys off on a new connection, a stream without requests for 10 seconds
// is rolled back, and a busy database is waited for about 5 seconds.
import http from "node:http";
import zlib from "node:zlib";
import { randomUUID } from "node:crypto";
import { setTimeout as sleep, setImmediate as nextTurn } from "node:timers/promises";
import { Database } from "@tursodatabase/database/compat";

const PATH = process.env.DB_PATH ?? "/data/test.db";
const IDLE_MS = 10_000;
const BUSY_MS = 5_000;
const [ROW, DONE] = [1, 2];
const streams = new Map();

class SqlError extends Error {
  constructor(message, code) {
    super(message);
    this.code = code;
  }
}

class Stream {
  constructor() {
    this.db = new Database(PATH);
    this.native = this.db.db;
    this.used = Date.now();
    this.stored = new Map();
    this.queue = Promise.resolve();
    this.pending = 0;
  }

  // One request at a time, in the order they arrive.
  async exclusive(work) {
    this.pending++;
    const previous = this.queue;
    let done;
    this.queue = new Promise((resolve) => (done = resolve));
    await previous;
    try {
      return await work();
    } finally {
      this.pending--;
      this.used = Date.now();
      done();
    }
  }

  get autocommit() {
    return !this.native.inTransaction();
  }

  close() {
    try {
      if (!this.autocommit) this.db.exec("ROLLBACK");
    } catch (error) {
      console.error("rollback:", error.message);
    }
    this.db.close();
  }
}

const TOKEN = /'(?:[^']|'')*'|"(?:[^"]|"")*"|`(?:[^`]|``)*`|\[[^\]]*\]|--[^\n]*|\/\*[\s\S]*?(?:\*\/|$)|[@:$][A-Za-z_]\w*|\?\d*|[A-Za-z_]\w*|;|[^\s]/g;

// The statements of a script. The binding runs the first one and ignores the rest without an error.
function split(sql) {
  const parts = [];
  let start = 0;
  let words = [];
  const token = new RegExp(TOKEN);
  for (let match; (match = token.exec(sql)); ) {
    const text = match[0];
    if (text.startsWith("--") || text.startsWith("/*")) continue;
    if (text !== ";") {
      words.push(text.toUpperCase());
      continue;
    }
    // The body of a trigger has its own semicolons, and ends with "; END".
    const trigger = /^CREATE (TEMP |TEMPORARY )?TRIGGER /.test(words.slice(0, 4).join(" ") + " ");
    if (trigger && !(words.at(-1) === "END" && words.at(-2) === ";")) {
      words.push(";");
      continue;
    }
    if (words.length) parts.push({ sql: sql.slice(start, token.lastIndex), verb: words[0] });
    start = token.lastIndex;
    words = [];
  }
  if (words.length) parts.push({ sql: sql.slice(start), verb: words[0] });
  return parts;
}

function single(sql) {
  const parts = split(sql);
  if (parts.length === 0) throw new SqlError("SQL string does not contain any statement", "SQL_NO_STATEMENT");
  if (parts.length > 1) throw new SqlError("SQL string contains more than one statement", "SQL_MANY_STATEMENTS");
  return parts[0];
}

function decode(value) {
  switch (value.type) {
    case "null": return null;
    case "integer": return BigInt(value.value);
    case "float": return value.value;
    case "text": return value.value;
    case "blob": return Buffer.from(value.base64, "base64");
    default: throw new SqlError(`Unknown value type ${value.type}`, "HRANA_PROTO_ERROR");
  }
}

function encode(value) {
  if (value === null || value === undefined) return { type: "null" };
  if (typeof value === "bigint") return { type: "integer", value: value.toString() };
  if (typeof value === "number") return { type: "float", value };
  if (typeof value === "string") return { type: "text", value };
  return { type: "blob", base64: Buffer.from(value).toString("base64").replace(/=+$/, "") };
}

const columns = (statement) => statement.columns().map((c) => ({ name: c.name, decltype: c.type ?? null }));

// The values of the parameters, by position.
function parameters(statement, request) {
  const names = new Map();
  for (let i = 1; i <= statement.parameterCount(); i++) names.set(statement.parameterName(i), i);
  const values = new Map((request.args ?? []).map((value, i) => [i + 1, value]));
  for (const { name, value } of request.named_args ?? []) {
    const index = [name, "@" + name, ":" + name, "$" + name].map((n) => names.get(n)).find((i) => i);
    if (index) values.set(index, value);
  }
  return { names, values };
}

// The binding sends a whole number such as 1.0 to the engine as an integer. For those parameters only, the SQL makes
// it a real again; "+ 0.0" gives the expression no affinity, as a parameter has none.
function keepReals(sql, { names, values }) {
  const whole = (index) => values.get(index)?.type === "float" && Number.isInteger(values.get(index).value);
  if (![...values.keys()].some(whole)) return sql;
  let last = 0;
  return sql.replace(TOKEN, (text) => {
    if (!/^(\?|[@:$]\w)/.test(text)) return text;
    const index = text === "?" ? last + 1 : text[0] === "?" ? Number(text.slice(1)) : names.get(text);
    last = Math.max(last, index);
    if (!whole(index)) return text;
    return `(${text === "?" ? "?" + index : text} + 0.0)`;
  });
}

// Runs one statement. `sink` gets the columns and then each row while it is read.
async function run(stream, request, sink) {
  const { sql, verb } = single(request.sql ?? stream.stored.get(request.sql_id) ?? "");
  const began = performance.now();
  for (;;) {
    let statement;
    let started = false;
    try {
      statement = stream.native.prepare(sql);
      const cols = columns(statement);
      const bound = parameters(statement, request);
      const sent = keepReals(sql, bound);
      if (sent !== sql) {
        statement.finalize();
        statement = undefined;
        statement = stream.native.prepare(sent);
      }
      statement.raw(true);
      statement.safeIntegers(true);
      for (const [index, value] of bound.values) statement.bindAt(index, decode(value));
      let rows = 0;
      for (;;) {
        const [step] = statement.stepSync();
        if (step === DONE) break;
        if (step !== ROW) {
          stream.native.ioLoopSync();
          continue;
        }
        if (!started) {
          started = true;
          await sink.columns(cols);
        }
        await sink.row(statement.row().map(encode));
        if (++rows % 200 === 0) await nextTurn();
      }
      if (!started) await sink.columns(cols);
      const writes = ["INSERT", "UPDATE", "DELETE", "REPLACE", "WITH"].includes(verb) && stream.native.classifySql(sql) === "write";
      return {
        affected_row_count: writes ? Number(stream.native.changes()) : 0,
        last_insert_rowid: String(stream.native.lastInsertRowid()),
        rows_read: 0,
        rows_written: 0,
        query_duration_ms: performance.now() - began,
      };
    } catch (error) {
      if (error.code?.startsWith("SQLITE_BUSY") && !started && performance.now() - began < BUSY_MS) {
        statement?.finalize();
        statement = undefined;
        await sleep(20);
        continue;
      }
      throw error;
    } finally {
      statement?.finalize();
    }
  }
}

async function execute(stream, request) {
  const result = { cols: [], rows: [] };
  const wanted = request.want_rows !== false;
  const end = await run(stream, request, {
    columns: (cols) => (result.cols = cols),
    row: (row) => wanted && result.rows.push(row),
  });
  return { ...result, ...end };
}

function failure(error) {
  if (!error.code) console.error(error);
  // The primary code, as `sqld` and libSQL on Turso Cloud send it: SQLITE_CONSTRAINT, not SQLITE_CONSTRAINT_UNIQUE.
  const code = /^SQLITE_(CONSTRAINT|BUSY)_/.test(error.code) ? error.code.split("_").slice(0, 2).join("_") : error.code;
  return { message: error.message, code: code ?? "SQLITE_UNKNOWN" };
}

function holds(condition, outcomes, stream) {
  if (!condition) return true;
  switch (condition.type) {
    case "ok": return outcomes[condition.step] === true;
    case "error": return outcomes[condition.step] === false;
    case "not": return !holds(condition.cond, outcomes, stream);
    case "and": return condition.conds.every((c) => holds(c, outcomes, stream));
    case "or": return condition.conds.some((c) => holds(c, outcomes, stream));
    case "is_autocommit": return stream.autocommit;
    default: throw new SqlError(`Unknown condition ${condition.type}`, "HRANA_PROTO_ERROR");
  }
}

async function batch(stream, steps) {
  const results = { step_results: [], step_errors: [] };
  const outcomes = [];
  for (const [i, step] of steps.entries()) {
    results.step_results[i] = results.step_errors[i] = null;
    if (!holds(step.condition, outcomes, stream)) continue;
    try {
      results.step_results[i] = await execute(stream, step.stmt);
      outcomes[i] = true;
    } catch (error) {
      results.step_errors[i] = failure(error);
      outcomes[i] = false;
    }
  }
  return results;
}

async function answer(stream, request) {
  switch (request.type) {
    case "execute": return { result: await execute(stream, request.stmt) };
    case "batch": return { result: await batch(stream, request.batch.steps) };
    case "sequence":
      for (const { sql } of split(request.sql ?? stream.stored.get(request.sql_id) ?? "")) await execute(stream, { sql });
      return {};
    case "describe": {
      const { sql, verb } = single(request.sql ?? stream.stored.get(request.sql_id) ?? "");
      const statement = stream.native.prepare(sql);
      try {
        const params = Array.from({ length: statement.parameterCount() }, (_, i) => ({ name: statement.parameterName(i + 1) ?? null }));
        return { result: { params, cols: columns(statement), is_explain: verb === "EXPLAIN", is_readonly: stream.native.classifySql(sql) === "read" } };
      } finally {
        statement.finalize();
      }
    }
    case "store_sql": stream.stored.set(request.sql_id, request.sql); return {};
    case "close_sql": stream.stored.delete(request.sql_id); return {};
    case "get_autocommit": return { is_autocommit: stream.autocommit };
    case "close": return {};
    default: throw new SqlError(`Unknown request ${request.type}`, "HRANA_PROTO_ERROR");
  }
}

async function pipeline(stream, baton, body, response) {
  const results = [];
  let closed = false;
  for (const request of body.requests ?? []) {
    try {
      if (closed) throw new SqlError("The stream is closed", "STREAM_CLOSED");
      results.push({ type: "ok", response: { type: request.type, ...(await answer(stream, request)) } });
      closed = request.type === "close";
    } catch (error) {
      results.push({ type: "error", error: failure(error) });
    }
  }
  if (closed) {
    streams.delete(baton);
    stream.close();
  }
  send(response, 200, { baton: closed ? null : baton, base_url: null, results });
}

async function cursor(stream, baton, body, response) {
  let gone = false;
  let wake = () => {};
  response.on("close", () => {
    gone = true;
    wake();
  });
  response.on("drain", () => wake());
  const write = async (entry) => {
    if (gone) throw new SqlError("The client went away", "CURSOR_CLOSED");
    if (!response.write(JSON.stringify(entry) + "\n")) await new Promise((resolve) => (wake = resolve));
  };
  response.writeHead(200, { "content-type": "application/json" });
  const outcomes = [];
  try {
    await write({ baton, base_url: null });
    for (const [i, step] of body.batch.steps.entries()) {
      if (!holds(step.condition, outcomes, stream)) continue;
      try {
        const end = await run(stream, step.stmt, {
          columns: (cols) => write({ type: "step_begin", step: i, cols }),
          row: (row) => write({ type: "row", row }),
        });
        outcomes[i] = true;
        await write({ type: "step_end", affected_row_count: end.affected_row_count, last_insert_rowid: end.last_insert_rowid });
      } catch (error) {
        if (gone) break;
        outcomes[i] = false;
        await write({ type: "step_error", step: i, error: failure(error) });
      }
    }
  } catch (error) {
    if (!gone) throw error;
  }
  response.end();
}

function send(response, status, body) {
  const bytes = Buffer.from(JSON.stringify(body));
  response.writeHead(status, { "content-type": "application/json", "content-length": bytes.length });
  response.end(bytes);
}

async function handle(request, response) {
  if (request.method === "GET") {
    return request.url === "/health" || request.url === "/v3" ? send(response, 200, {}) : send(response, 404, { message: "not found" });
  }
  const work = { "/v2/pipeline": pipeline, "/v3/pipeline": pipeline, "/v3/cursor": cursor }[request.url];
  const chunks = [];
  for await (const chunk of request) chunks.push(chunk);
  if (!work) return send(response, 404, { message: "not found" });
  let body;
  try {
    const bytes = Buffer.concat(chunks);
    body = JSON.parse(request.headers["content-encoding"] === "gzip" ? zlib.gunzipSync(bytes) : bytes);
  } catch (error) {
    return send(response, 400, { message: error.message, code: "HRANA_PROTO_ERROR" });
  }
  const old = body.baton ? streams.get(body.baton) : undefined;
  if (body.baton && !old) return send(response, 404, { message: "stream not found", code: "STREAM_NOT_FOUND" });
  const stream = old ?? new Stream();
  // A baton is good for one request.
  if (old) streams.delete(body.baton);
  const baton = randomUUID();
  streams.set(baton, stream);
  await stream.exclusive(() => work(stream, baton, body, response));
}

const keeper = new Database(PATH); // Keeps the database open between requests.
console.log(`engine mode: ${JSON.stringify(keeper.pragma("journal_mode=mvcc"))}`);

setInterval(() => {
  for (const [baton, stream] of streams) {
    if (stream.pending === 0 && Date.now() - stream.used > IDLE_MS) {
      streams.delete(baton);
      stream.close();
    }
  }
}, 500);

http
  .createServer((request, response) =>
    handle(request, response).catch((error) => {
      console.error(error);
      if (response.headersSent) response.destroy();
      else send(response, 500, failure(error));
    }),
  )
  .listen(Number(process.env.PORT ?? 8080), "0.0.0.0", 1024);
process.on("SIGTERM", () => process.exit(0));
