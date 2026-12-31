using System.Text.Encodings.Web;
using System.Text.Json;

namespace EfTurso.Client;

/// <summary>
/// The statements of one pipeline call and how they are sent. <paramref name="RowChecks"/> is only for
/// <see cref="HranaRequestKind.Atomic"/>: for each statement, whether it must change exactly one row.
/// </summary>
internal readonly record struct HranaRequest(
    IReadOnlyList<HranaBatchStatement> Statements, HranaRequestKind Kind, IReadOnlyList<bool>? RowChecks = null);

internal enum HranaRequestKind
{
    /// <summary>Each statement is an <c>execute</c> request.</summary>
    Execute,

    /// <summary>The only statement is the <c>BEGIN IMMEDIATE</c> of a transaction (#245). Sent like <see cref="Execute"/>.</summary>
    BeginImmediate,

    /// <summary>All of them are the steps of one <c>batch</c> request that stops at the first failure.</summary>
    Chain,

    /// <summary>Like <see cref="Chain"/>, but in a transaction of its own that begins and ends in the same batch (#275).</summary>
    Atomic,

    /// <summary>The only "statement" is a script: a text with several statements, sent as one <c>sequence</c> request.</summary>
    Sequence,

    /// <summary>The only statement is not run: the server says which columns it would return.</summary>
    Describe,

    /// <summary>The only statement is a query whose rows are streamed. For <c>/v3/cursor</c>, not for the pipeline.</summary>
    Cursor,
}

/// <summary>The request the client adds after the statements.</summary>
internal enum HranaTrailer
{
    None,

    /// <summary>Closes the stream.</summary>
    Close,

    /// <summary>Asks whether the transaction is still open.</summary>
    AutocommitCheck,
}

/// <summary>Writes the JSON body of the pipeline and cursor requests straight to UTF-8.</summary>
internal static class HranaRequestWriter
{
    // The server reads the base64 of a BLOB only if it has no escape sequence (#182), and the default encoder writes "+"
    // as \u002B. The relaxed one escapes only what JSON requires; it is called unsafe for JSON placed in an HTML page.
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// What every new stream that can write starts with on the new engine of Turso, which leaves the foreign keys off and
    /// would accept a row that refers to nothing without an error. libSQL enforces them by itself and does not get it.
    /// Inside a transaction the PRAGMA has no effect, so it goes before the <c>BEGIN</c>. With <c>Foreign Keys=False</c>
    /// the statement turns them off instead, on both.
    /// </summary>
    public const string ForeignKeysSql = "PRAGMA foreign_keys=ON";

    private static readonly HranaBatchStatement ForeignKeysOn = new(ForeignKeysSql);

    private static readonly HranaBatchStatement ForeignKeysOff = new("PRAGMA foreign_keys=OFF");

    private static readonly HranaBatchStatement Begin = new("BEGIN");

    private static readonly HranaBatchStatement Commit = new("COMMIT");

    private static readonly HranaBatchStatement Rollback = new("ROLLBACK");

    // Fails unless the statement before it changed exactly one row: a batch has no condition on a number of rows, but it
    // stops at an error, and json() of something that is not JSON is one. changes() does not count what triggers and
    // foreign key actions changed.
    private static readonly HranaBatchStatement RowCheck = new("SELECT CASE WHEN changes() = 1 THEN 1 ELSE json('rows') END");

    // Writing never awaits, so one writer per thread is enough.
    [ThreadStatic]
    private static Utf8JsonWriter? _writer;

    /// <param name="baton">The stream to continue, or null for a new one.</param>
    /// <param name="request">The statements of the caller.</param>
    /// <param name="foreignKeys">Whether a new stream enforces them, which goes before everything else; null to send nothing about it.</param>
    /// <param name="begin">Whether a <c>BEGIN</c> goes in front of them.</param>
    /// <param name="trailer">What goes after them.</param>
    public static byte[] Write(string? baton, HranaRequest request, bool? foreignKeys, bool begin, HranaTrailer trailer)
    {
        using var buffer = new PooledBuffer();
        var writer = _writer ??= new Utf8JsonWriter(buffer, Options);
        writer.Reset(buffer);
        try
        {
            writer.WriteStartObject();
            writer.WriteString("baton"u8, baton);
            if (request.Kind == HranaRequestKind.Cursor)
            {
                WriteSteps(writer, request.Statements);
            }
            else
            {
                WriteRequests(writer, request, foreignKeys, begin, trailer);
            }

            writer.WriteEndObject();
            writer.Flush();

            // A copy of the exact size, not the pooled buffer: HttpClient, or a handler of the application, may still
            // be reading the content after the call has ended (a timeout, an answer that comes before the whole request
            // is sent), and a reused buffer would then send the data of another request.
            return buffer.Written.ToArray();
        }
        finally
        {
            writer.Reset(); // after an error it still refers to the buffer, which goes back to the pool
        }
    }

    /// <summary>
    /// The body of a <c>/v3/cursor</c> request: one batch, with the query as its only step. It writes nothing, so it does
    /// not need <see cref="ForeignKeysSql"/>.
    /// </summary>
    public static byte[] WriteCursor(HranaBatchStatement query)
        => Write(null, new HranaRequest([query], HranaRequestKind.Cursor), foreignKeys: null, begin: false, HranaTrailer.None);

    /// <summary>The request that only closes a stream.</summary>
    public static byte[] WriteClose(string baton) => Write(baton, new HranaRequest([], HranaRequestKind.Execute), foreignKeys: null, begin: false, HranaTrailer.Close);

    private static HranaBatchStatement Pragma(bool foreignKeys) => foreignKeys ? ForeignKeysOn : ForeignKeysOff;

    private static void WriteRequests(Utf8JsonWriter writer, HranaRequest request, bool? foreignKeys, bool begin, HranaTrailer trailer)
    {
        writer.WriteStartArray("requests"u8);
        if (foreignKeys is { } enforced)
        {
            WriteExecute(writer, Pragma(enforced));
        }

        if (begin)
        {
            WriteExecute(writer, Begin);
        }

        switch (request.Kind)
        {
            case HranaRequestKind.Chain:
                writer.WriteStartObject();
                writer.WriteString("type"u8, "batch"u8);
                WriteSteps(writer, request.Statements);
                writer.WriteEndObject();
                break;
            case HranaRequestKind.Atomic:
                writer.WriteStartObject();
                writer.WriteString("type"u8, "batch"u8);
                WriteAtomicSteps(writer, request);
                writer.WriteEndObject();
                break;
            case HranaRequestKind.Sequence or HranaRequestKind.Describe:
                writer.WriteStartObject();
                writer.WriteString("type"u8, request.Kind == HranaRequestKind.Sequence ? "sequence"u8 : "describe"u8);
                writer.WriteString("sql"u8, request.Statements[0].Sql);
                writer.WriteEndObject();
                break;
            default:
                for (var i = 0; i < request.Statements.Count; i++)
                {
                    WriteExecute(writer, request.Statements[i]);
                }

                break;
        }

        if (trailer != HranaTrailer.None)
        {
            writer.WriteStartObject();
            writer.WriteString("type"u8, trailer == HranaTrailer.Close ? "close"u8 : "get_autocommit"u8);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteExecute(Utf8JsonWriter writer, HranaBatchStatement statement)
    {
        writer.WriteStartObject();
        writer.WriteString("type"u8, "execute"u8);
        WriteStatement(writer, statement);
        writer.WriteEndObject();
    }

    private static void WriteSteps(Utf8JsonWriter writer, IReadOnlyList<HranaBatchStatement> statements)
    {
        writer.WriteStartObject("batch"u8);
        writer.WriteStartArray("steps"u8);
        for (var i = 0; i < statements.Count; i++)
        {
            WriteStep(writer, statements[i], i);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    // A step that runs only if the one before it succeeded.
    private static void WriteStep(Utf8JsonWriter writer, HranaBatchStatement statement, int index)
    {
        writer.WriteStartObject();
        if (index > 0)
        {
            writer.WriteStartObject("condition"u8);
            WriteOk(writer, index - 1);
            writer.WriteEndObject();
        }

        WriteStatement(writer, statement);
        writer.WriteEndObject();
    }

    private static void WriteOk(Utf8JsonWriter writer, int step)
    {
        writer.WriteString("type"u8, "ok"u8);
        writer.WriteNumber("step"u8, step);
    }

    // BEGIN, the statements, each followed by its check if it has one, COMMIT and ROLLBACK. HranaHttpClient reads the
    // results in the same order.
    private static void WriteAtomicSteps(Utf8JsonWriter writer, HranaRequest request)
    {
        writer.WriteStartObject("batch"u8);
        writer.WriteStartArray("steps"u8);
        var step = 0;
        WriteStep(writer, Begin, step++);
        for (var i = 0; i < request.Statements.Count; i++)
        {
            WriteStep(writer, request.Statements[i], step++);
            if (request.RowChecks![i])
            {
                WriteStep(writer, RowCheck, step++);
            }
        }

        var commit = step;
        WriteStep(writer, Commit, commit);

        // Only if the BEGIN succeeded and the COMMIT did not, whether it failed or was skipped.
        writer.WriteStartObject();
        writer.WriteStartObject("condition"u8);
        writer.WriteString("type"u8, "and"u8);
        writer.WriteStartArray("conds"u8);
        writer.WriteStartObject();
        WriteOk(writer, 0);
        writer.WriteEndObject();
        writer.WriteStartObject();
        writer.WriteString("type"u8, "not"u8);
        writer.WriteStartObject("cond"u8);
        WriteOk(writer, commit);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
        WriteStatement(writer, Rollback);
        writer.WriteEndObject();

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteStatement(Utf8JsonWriter writer, HranaBatchStatement statement)
    {
        writer.WriteStartObject("stmt"u8);
        writer.WriteString("sql"u8, statement.Sql);
        writer.WriteStartArray("args"u8);
        if (statement.Args is { } args)
        {
            for (var i = 0; i < args.Count; i++)
            {
                args[i].WriteTo(writer);
            }
        }

        writer.WriteEndArray();
        writer.WriteStartArray("named_args"u8);
        if (statement.NamedArgs is { } namedArgs)
        {
            for (var i = 0; i < namedArgs.Count; i++)
            {
                writer.WriteStartObject();
                writer.WriteString("name"u8, namedArgs[i].Name);
                writer.WritePropertyName("value"u8);
                namedArgs[i].Value.WriteTo(writer);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
        writer.WriteBoolean("want_rows"u8, statement.WantRows);
        writer.WriteEndObject();
    }
}
