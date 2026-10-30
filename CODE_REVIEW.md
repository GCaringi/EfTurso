# EfTurso — Code Review della codebase `src/`

> **Branch:** `rc/alpha` (aggiornato con `git fetch --all && git pull`: *Already up to date*, HEAD `e92d13b`)
> **Perimetro:** `src/EfTurso` e `src/EfTurso.Data` (23 file `.cs`, ~2.400 righe). `test/` escluso come richiesto.
> **Metodo:** lettura integrale di ogni file + `dotnet build -c Release` per raccogliere i warning del compilatore.
> **Limiti dichiarati:** è una review statica. Non ho eseguito i test né girato contro un database Turso reale.
> Le voci marcate **🔎 da verificare** sono ipotesi fondate sul confronto con `Microsoft.Data.Sqlite` / EF Core Sqlite che vanno confermate con un test prima di toccare il codice.

---

## 0. Sintesi

| Gravità | # | Significato |
|---|---|---|
| 🔴 **Critica** | 5 | Falla di sicurezza o bug di correttezza/perdita dati |
| 🟠 **Alta** | 14 | Violazione di contratto ADO.NET/EF, rischio concreto, grosso impatto performance |
| 🟡 **Media** | 17 | Robustezza, duplicazione, API pubblica non ideale |
| 🔵 **Bassa / Stile** | 12 | Convenzioni .NET, naming, `using`, documentazione |

**Cosa è già fatto bene** (da non toccare): `ConfigureAwait(false)` sistematico; semaforo `_streamLock` attorno al baton con commento che spiega il *perché*; `ObjectDisposedException.ThrowIf`; scelta di ereditare da `RelationalConnection`/`SqliteHistoryRepository` invece di reimplementare; fast-path `typeof(T) == …` in `GetFieldValue<T>`; documentazione "perché" nei commenti. La base è solida: quasi tutto quello che segue è *hardening*.

**Le 5 cose da fare per prime**

1. `DataSource` espone il token nei log (C1)
2. `http://` accettato → token in chiaro (C2)
3. Bug di binding parametri: `Guid`/`DateOnly`/`DateTime`/`uint`… (C3)
4. `ef_mod` riscritto con `%` su REAL → risultato errato (C4)
5. Stream Hrana mai chiusi lato server + doppio parsing JSON + sync‑over‑async (A1, A2, A3)

### Warning del compilatore oggi presenti nel build

| Codice | Dove | Note |
|---|---|---|
| CS8764 ×4 | `TursoCommand.cs:23`, `TursoConnection.cs:28`, `TursoParameter.cs:14,16` | Nullabilità di `CommandText`/`ConnectionString`/`ParameterName`/`SourceColumn` non coerente con la base (→ B-S1) |
| CS8604 | `TursoConnection.cs:80` | `string?` passato a `string` (→ B-S1) |
| CS8602/CS8603/CS8604 ×8 | `TursoSqlTranslatingExpressionVisitor.cs:78,102–139,268` | `Visit()` restituisce `Expression?`, cast mancanti (→ M7) |
| EF1001 ×30+ | ovunque si usi `Sqlite*.Internal` | API interne EF senza `#pragma`/policy esplicita (→ A9) |

Un progetto che vuole essere "inattaccabile" deve compilare a **0 warning** con `TreatWarningsAsErrors` (→ A13).

---

## 1. 🔴 Critiche

### C1 — `TursoConnection.DataSource` restituisce l'intera connection string (token incluso)
**File:** `EfTurso.Data/TursoConnection.cs:33`
```csharp
public override string DataSource => _connectionString ?? string.Empty;
```
**Perché è grave.** EF Core scrive `DbConnection.DataSource` nei log di `ConnectionOpening/Opened/Closing` e negli eventi diagnostici. Con questo codice il **JWT di Turso finisce in chiaro in ogni sink di log** (Serilog, App Insights, console…). È l'equivalente di loggare una password. Inoltre `ConnectionString` restituisce sempre il segreto, mentre ADO.NET lo nasconde quando `Persist Security Info=false`.

**Correzione.** `DataSource` deve restituire solo l'host (es. `my-db-org.turso.io`); `Database` il nome del DB (oggi costante `"turso"`, riga 32). Parsare una volta in `Open()`/setter e tenere un `TursoConnectionStringBuilder` in cache.
```csharp
public override string DataSource => _builder.Server is { } s && Uri.TryCreate(s, UriKind.Absolute, out var u) ? u.Host : string.Empty;
```
Aggiungere un test che verifichi che nessun log contenga il token.

---

### C2 — Schema `http://` accettato senza avvisi: il bearer token viaggia in chiaro
**File:** `EfTurso.Data/HranaHttpClient.cs:70-83`
`libsql://` viene convertito in `https://`, ma qualunque altro valore (`http://…`, `ftp://…`, `file:`) passa a `new Uri(...)` e il token viene comunque aggiunto come `Authorization: Bearer`.

**Correzione.** Whitelist esplicita: `https` sempre; `http` solo per loopback (`localhost`, `127.0.0.1`, `::1` — utile per `sqld` in sviluppo) oppure se un'opzione esplicita `AllowInsecureTransport=true` è impostata. Qualsiasi altro schema → `ArgumentException`. Validare anche che `Uri.IsWellFormedUriString` e che non ci sia `UserInfo`.

---

### C3 — `EncodeValue`: serializzazione dei parametri diversa da `Microsoft.Data.Sqlite` 🔎 da verificare
**File:** `EfTurso.Data/HranaHttpClient.cs:356-374`
Il provider eredita **type mapping, SQL literal e migrazioni da EF Sqlite**, che assumono il formato di scrittura di `Microsoft.Data.Sqlite` (MDS). Questo `switch` se ne discosta in più punti, e il fallback `IFormattable → ToString(null, Invariant)` è la fonte:

| CLR | Qui | MDS / aspettativa EF Sqlite | Effetto |
|---|---|---|---|
| `Guid` | `"d"` minuscolo | TEXT **MAIUSCOLO** | `WHERE Id = @p` non trova righe inserite da literal EF/`HasData` (confronto TEXT binario) |
| `DateOnly` | `ToString(null, Invariant)` → `"MM/dd/yyyy"` | `"yyyy-MM-dd"` | ordinamento/confronto per stringa errato |
| `TimeOnly` | formato breve `"HH:mm"` | `"HH:mm:ss.fffffff"` | perde i secondi |
| `DateTime` | `"O"` (`…T…0000000`, può avere `Z`) | `"yyyy-MM-dd HH:mm:ss.FFFFFFF"` | `' ' < 'T'`: confronti con literal EF sbagliati |
| `uint`/`ulong`/`ushort`/`sbyte` | cadono in `IFormattable` → **TEXT** | INTEGER | affinità/ordinamento diversi |
| `enum` | `IFormattable` → nome come TEXT | INTEGER (underlying) | solo uso ADO diretto, ma contratto sbagliato |
| `decimal` | `(double)m` → REAL | TEXT con 28 cifre | **perdita silenziosa di precisione** |
| `double.NaN/±Inf` | `JsonObject` lancia `ArgumentException` in `ToJsonString` | SQLite → NULL | crash invece di NULL |
| `char`, `TimeSpan` | `ToString()` | idem | ok, ma implicito |

**Correzione.** Estrarre un `TursoValueBinder` (internal, `static`) con **un case per ogni tipo supportato** che replichi MDS, `default` che lancia `NotSupportedException` (mai `ToString()` silenzioso: un parametro "strano" deve fallire forte, non essere scritto come testo). Scrivere un test parametrizzato "round‑trip" per ogni tipo CLR × (parametro, literal EF, lettura).

---

### C4 — `ef_mod` riscritto in `CAST(x AS REAL) % CAST(y AS REAL)` 🔎 da verificare
**File:** `EfTurso/Query/Internal/TursoSqlTranslatingExpressionVisitor.cs:123-128`
L'operatore `%` di SQLite **converte gli operandi in interi** prima del calcolo (`5.5 % 2 → 1`). Per un `decimal` frazionario il risultato è sbagliato e silenzioso. Stesso discorso, in generale, per la precisione: `CAST AS REAL` è IEEE‑754 double, quindi i `decimal` con >15 cifre significative confrontano/sommano in modo non esatto.

**Correzione.** Per il modulo usare la definizione `x - CAST(x / y AS INTEGER) * y` (oppure `mod(x, y)` se la build libSQL ha le math functions — da verificare sul server). Documentare nel README il limite di precisione dei decimali (REAL a 53 bit) e valutare di fallire in `ModelValidator` se un `decimal` ha una precisione dichiarata oltre 15 cifre.

---

### C5 — Il lock di migrazione scade dopo 5 minuti anche se il migrator è vivo
**File:** `EfTurso/Migrations/Internal/TursoHistoryRepository.cs:33, 118-122`
`LockTimeout = 5 min` + `DELETE … WHERE Timestamp < cutoff`. Una migrazione lunga (backfill, `CREATE INDEX` su tabella grande) supera facilmente i 5 minuti: il secondo migrator **ruba il lock** e due migrazioni girano in parallelo → schema o dati corrotti. In più il timestamp è preso con `DateTimeOffset.UtcNow` del *client*: con clock skew tra macchine il lock può essere ritenuto "stale" subito.

**Correzione.**
1. Calcolare il tempo **lato server**: `INSERT OR IGNORE … VALUES (1, strftime('%Y-%m-%dT%H:%M:%fZ','now'))` e `DELETE … WHERE "Timestamp" < strftime('%Y-%m-%dT%H:%M:%fZ','now','-5 minutes')`. Risolve skew e elimina l'interpolazione di stringhe in SQL.
2. Rendere il timeout configurabile (opzione di `TursoDbContextOptionsBuilder`) e/o aggiungere un *heartbeat* (`UPDATE … SET Timestamp = now` ogni N secondi mentre il lock è tenuto).
3. Dopo un `reclaim` riuscito (righe cancellate > 0) riprovare **subito** l'`INSERT` invece di dormire 1 s.

---

## 2. 🟠 Alte

### A1 — Gli stream Hrana non vengono mai chiusi lato server
**File:** `HranaHttpClient.cs` (`Dispose`, `PostPipelineAsync`), `TursoConnection.Close()`
Ogni comando fuori da una transazione apre uno stream, il server restituisce un `baton`, e `Close()` lo **butta via senza mandare la richiesta `{"type":"close"}`**. EF apre/chiude la connessione ad ogni operazione: lo stream resta vivo sul server fino al timeout, consumando risorse (e quota) lato Turso.

**Correzione.** Tracciare nel client `bool _inTransaction`. Per ogni statement *fuori* transazione aggiungere `{"type":"close"}` **nella stessa pipeline** (zero round‑trip extra, il baton torna `null`). Alla `Dispose`/`Close` con baton ancora attivo, tentare una `close` best‑effort con timeout breve. Questo elimina anche la classe di bug "stale baton" che oggi richiede `ResetStream()`.

### A2 — Il JSON di risposta viene parsato **due volte** e materializzato come `string`
**File:** `HranaHttpClient.cs:202-217, 244, 263`
`ReadAsStringAsync` (alloca la risposta come UTF‑16: 2× la memoria dei byte ricevuti) → `JsonDocument.Parse(body)` in `PostPipelineAsync` solo per leggere `baton` → di nuovo `JsonDocument.Parse(responseJson)` in `ParseExecuteResult`/`ParseBatchResult`.

**Correzione.** `await response.Content.ReadAsStreamAsync(ct)` + `await JsonDocument.ParseAsync(stream, ct)` **una sola volta**, e passare il `JsonDocument` ai parser. `PostPipelineAsync` restituisce `JsonDocument` (il chiamante lo `using`‑a). Per il percorso d'errore leggere la stringa solo se `!IsSuccessStatusCode` (e **troncarla**, vedi M6).

### A3 — Sync‑over‑async (`GetAwaiter().GetResult()`) nel percorso sincrono
**File:** `HranaHttpClient.cs:99`, usato da `TursoCommand.ExecuteCore`, `TursoTransaction.Execute`, `TursoTransaction.Dispose`
Blocca un thread del pool per tutta la durata della richiesta HTTP (fino a 100 s). Sotto carico → thread‑pool starvation; con un `SynchronizationContext` (UI legacy, ASP.NET classico) → deadlock (mitigato solo dai `ConfigureAwait(false)`).

**Correzione.** Implementare un vero ramo sincrono con `HttpClient.Send(HttpRequestMessage)` (disponibile da .NET 5) e `SemaphoreSlim.Wait`. Per evitare di duplicare tutta la pipeline, isolare in due soli metodi (`SendCore` / `SendCoreAsync`) e condividere build/parse. Annotare l'overload sync con `[Obsolete]`‑style doc "preferire Async".

### A4 — `HranaException` non deriva da `DbException`
**File:** `EfTurso.Data/HranaException.cs:6`
Il contratto ADO.NET prevede che gli errori del provider siano `DbException`. Oggi qualunque `catch (DbException)` (Dapper, codice utente, logica di EF in vari punti) **non** vede gli errori di Turso. `DbException` offre inoltre `IsTransient` (virtuale da .NET 6), `SqlState`, `ErrorCode`, `BatchCommand`.

**Correzione.**
```csharp
public sealed class HranaException : DbException
{
    public HranaException(string message, int? statusCode = null, string? hranaCode = null, Exception? inner = null) : base(message, inner) { … }
    public int? StatusCode { get; }
    public string? HranaCode { get; }              // es. "SQLITE_CONSTRAINT"
    public override bool IsTransient => StatusCode is 408 or 425 or 429 or (>= 500 and <= 599);
}
```
Parsare e conservare `error.code` oggi scartato (`ParseResultEntry`, riga 284-288): serve per distinguere violazione di unique/FK da errori di sintassi. Due costruttori sovrapposti → uno con parametri opzionali.

### A5 — `CommandTimeout` ignorato, timeout HTTP fisso a 100 s e condiviso
**File:** `TursoCommand.cs:25`, `HranaHttpClient.cs:78`
`TursoCommand.CommandTimeout` è una auto‑property mai letta: `context.Database.SetCommandTimeout(5)` non ha effetto. `HttpClient.Timeout=100s` è cablato nell'istanza **statica condivisa**.

**Correzione.** `HttpClient.Timeout = Timeout.InfiniteTimeSpan` e, per ogni richiesta, `using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout)` con `timeout = CommandTimeout > 0 ? CommandTimeout : default`. Distinguere in catch il timeout (`TimeoutException`/`DbException{IsTransient}`) dalla cancellazione utente. Questo implementa anche `Cancel()` (oggi no‑op, `TursoCommand.cs:46`): tenere il `CancellationTokenSource` corrente del comando e cancellarlo.

### A6 — `TursoTransientExceptionDetector`: commento errato → la cancellazione utente viene ritentata
**File:** `Storage/Internal/TursoTransientExceptionDetector.cs:30-33`
Il commento afferma che la cancellazione utente emerge come `OperationCanceledException` semplice. Con `HttpClient` **non è vero**: sia il timeout sia il `CancellationToken` utente emergono come `TaskCanceledException` (nel primo caso con `InnerException: TimeoutException`). Il ramo `TaskCanceledException => true` classifica quindi come transitoria anche la cancellazione volontaria (EF poi si ferma al `Task.Delay(ct)`, ma solo per caso, e a ogni retry si sporca il log/`OnRetry`).

**Correzione.**
```csharp
TaskCanceledException { InnerException: TimeoutException } => true,
OperationCanceledException => false,
```
Con A4 (`HranaException.IsTransient`) e il timeout per‑comando di A5 il detector si riduce a: `ex is DbException { IsTransient: true } or HttpRequestException or TimeoutException`. `IOException => true` è troppo largo (include `FileNotFoundException`, ecc.): `HttpClient` incapsula già gli I/O di rete in `HttpRequestException`. Documentare nel `<remarks>` che ritentare un `COMMIT` andato in timeout può **duplicare** scritture non idempotenti.

### A7 — `TursoCommand` ignora `Transaction`, `CommandType`, `CommandBehavior`; `ExecuteScalar` rompe la convenzione `DBNull`
**File:** `TursoCommand.cs:27, 35-38, 57-66, 76-80`
- `DbTransaction` mai letto (c'è un TODO). Un comando associato a una transazione *diversa* da quella attiva viene eseguito comunque. SqlClient/Sqlite lanciano `InvalidOperationException`.
- `CommandType.StoredProcedure`/`TableDirect` accettati e ignorati → correggere: `set` lancia `ArgumentException` se ≠ `Text`.
- `CommandBehavior` ignorato (`SchemaOnly`, `SingleRow`, `CloseConnection`).
- `ExecuteScalar` ritorna `null` sia per "nessuna riga" sia per "valore NULL"; ADO.NET (SqlClient, MDS) ritorna `null` per nessuna riga e **`DBNull.Value`** per NULL. Codice utente `result is DBNull` oggi non funziona.
- `checked((int)AffectedRowCount)`: `OverflowException` oltre 2³¹ → clamp o documentare.

**Correzione architetturale.** Far tracciare alla connessione la `TursoTransaction` corrente (`internal TursoTransaction? CurrentTransaction`), validarla in `PrepareForExecute()` e rifiutare `BeginTransaction` se ce n'è già una (SQLite: *"cannot start a transaction within a transaction"* oggi arriva come errore remoto opaco).

### A8 — `TursoDataReader`: contratto `DbDataReader` violato in più punti
**File:** `TursoDataReader.cs`
| Riga | Problema | Correzione |
|---|---|---|
| 41 | `IsClosed => _position >= _rows.Count`: un reader è "chiuso" dopo la **fine dei dati**, non dopo `Close()`. `while (r.Read())` seguito da `r.IsClosed` torna `true` senza che nessuno abbia chiuso. | campo `_closed`, `Close()` lo imposta; `Read()` lancia dopo la chiusura |
| 37, 264 | `_rows[_position]` con `_position = -1` o ≥ Count → `ArgumentOutOfRangeException` anziché `InvalidOperationException("No data is present")` | `EnsureOnRow()` privato |
| 65 | `GetEnumerator()` itera i valori della riga corrente; il contratto è `new DbEnumerator(this)` (itera i record) | `=> new DbEnumerator(this)` |
| 116 | `GetString` fa `(string)this[i]`: `InvalidCastException` se la colonna è INTEGER/REAL (SQLite è dinamicamente tipizzato; MDS converte) | `Convert.ToString(value, Invariant)` se non `string` |
| 47-52 | `GetBytes`/`GetChars` lanciano `NotSupportedException` | `GetBytes` è 10 righe (copia da `byte[]`); implementare |
| 59-61 vs 190-201 | `GetDateTime` accetta solo testo, `GetDateTimeOffset`/`GetDateOnly` anche numeri (Julian). Comportamento incoerente per la stessa colonna | un solo helper `ReadDateTime(object)` con gestione `long`/`double`/`string` |
| 195, 208, 222 | variabile `ticks` per un valore che è **Julian day / giorni**: nome fuorviante | rinominare `julianDay`/`days` |
| 17-22 | costruttore pubblico senza parametri crea un reader vuoto non utilizzabile | `internal` o rimuovere |
| 273 | `IsDBNull` con `==` su `object` (confronto di riferimento implicito); inoltre il `?? DBNull.Value` nell'indexer è inutile perché `DecodeValue` non produce mai `null` | `this[i] is DBNull` |
| 104-114 | `GetOrdinal` O(n) a ogni chiamata; usato in loop da indexer per nome diventa O(n·righe) | `Dictionary<string,int>` costruito lazy, `OrdinalIgnoreCase` |

### A9 — Dipendenza da API **interne** di EF Core Sqlite senza rete di sicurezza
**File:** `TursoServiceCollectionExtensions.cs`, `TursoHistoryRepository.cs`, `TursoSqlTranslatingExpressionVisitor.cs`, `TursoDesignTimeServices.cs`; `EfTurso.csproj:24`
Il build emette 30+ `EF1001`: il provider eredita e istanzia ~25 tipi `Microsoft.EntityFrameworkCore.Sqlite.*.Internal`, che *"may be changed or removed without notice in any release"*. La dipendenza è `Version="10.0.10"` esatta (NuGet la tratta come `>= 10.0.10`, quindi i consumer possono risolvere 10.0.x o 10.1 con firme diverse).

**Correzione.**
1. `#pragma warning disable EF1001` **mirato** (o `<NoWarn>` limitato) con commento "dipendenza interna voluta, vedi docs/INTERNALS.md", così ogni *nuovo* EF1001 resta visibile.
2. Intervallo di versione esplicito `[10.0.10,10.1.0)` + job CI settimanale che compila/testa contro l'ultima patch, per scoprire una rottura prima dei consumer.
3. Test "parità servizi": confronta i `ServiceDescriptor` di `AddEntityFrameworkTurso()` con quelli di `AddEntityFrameworkSqlite()` e asserisce che le uniche differenze sono quelle volute (connection, creator, history, visitor factory). Protegge da servizi aggiunti in futuro a Sqlite e non replicati qui.

### A10 — Si porta dietro il runtime nativo SQLite che non usa
**File:** `EfTurso.csproj:24, 39`
`Microsoft.EntityFrameworkCore.Sqlite` include `SQLitePCLRaw.bundle_e_sqlite3` → binari nativi per ogni RID nel pacchetto del consumer, mai caricati. La pezza `SQLitePCLRaw.lib.e_sqlite3 Version="3.53.3"` per NU1903 *impone* poi una versione nativa a tutti i consumer.

**Correzione.** Referenziare **`Microsoft.EntityFrameworkCore.Sqlite.Core`** (stesso codice del provider, **senza** bundle nativo). Si eliminano il riferimento esplicito a `e_sqlite3`, l'advisory NU1903 e decine di MB di nupkg/publish. Verificare che il `SqliteDesignTimeServices` e i tipi usati siano nel pacchetto `.Core` (lo sono nel codice sorgente di EF, da confermare con un build).

### A11 — Serializzazione richiesta: DOM `JsonNode` + `DeepClone` + doppia copia di stringa
**File:** `HranaHttpClient.cs:109-126, 155-176, 194-200`
Per ogni statement: si costruisce un albero `JsonObject`; i parametri (`EncodeValue` crea già nodi nuovi) vengono **clonati** con `DeepClone()` solo perché un `JsonNode` non può avere due padri; LINQ `Select(...).ToArray()` alloca array temporanei; `request.ToJsonString()` crea una `string` che `StringContent` ricodifica in UTF‑8 (due copie).

**Correzione.** Scrivere direttamente con `Utf8JsonWriter` su `ArrayBufferWriter<byte>` (o pooled) e inviare `ByteArrayContent`/`ReadOnlyMemoryContent`. `NamedArg`/`HranaBatchStatement` portano un `HranaValue` (struct tagged union: `Null | Integer(long) | Float(double) | Text(string) | Blob(ReadOnlyMemory<byte>)`) invece di `JsonNode?`. Ne guadagnano performance **e** la tipizzazione (oggi l'API pubblica espone `JsonNode`, tipo di un dettaglio di serializzazione).

### A12 — Decodifica risultati: allocazioni per cella e boxing
**File:** `HranaHttpClient.cs:298-349`, `TursoDataReader.cs`
- `DecodeValue` chiama `t.GetString()` per il tipo (alloca una stringa **per ogni cella**), poi `long.Parse(GetString())` (altra stringa).
- Ogni riga è un `List<object?>` con boxing di ogni `long`/`double`; il reader accede tramite due livelli di `IReadOnlyList<>` (dispatch su interfaccia).
- `PadBase64` alloca una stringa per ogni blob.

**Correzione.** `value.GetProperty("type").ValueEquals("integer"u8)` (zero alloc); per gli interi `Utf8Parser.TryParse` / `long.Parse(ReadOnlySpan<byte>)` (.NET 8+, `IUtf8SpanParsable`) sul `ValueSpan` oppure un `Utf8JsonReader` forward‑only; righe come `object?[]` dimensionate esattamente; per i blob `Base64.DecodeFromUtf8` su un buffer con padding calcolato (stackalloc fino a N byte). A regime: `HranaExecuteResult.Rows` → `IReadOnlyList<object?[]>` (o una struttura colonnare per tipo). Misurare prima con BenchmarkDotNet su 10k righe × 10 colonne.

### A13 — Nessun enforcement di qualità a livello di build
**File:** `Directory.Build.props`, `*.csproj`; assente `.editorconfig`
Il repository ha **zero** configurazione di analyzer/stile: niente `.editorconfig`, `TreatWarningsAsErrors`, `AnalysisMode`, `GenerateDocumentationFile`, `EnablePackageValidation`. Risultato visibile: i 15+ warning nullable del build non bloccano nulla e il codice di stile misto (parentesi graffe a volte omesse, `using` ridondanti).

**Correzione (in `Directory.Build.props`).**
```xml
<PropertyGroup>
  <LangVersion>latest</LangVersion>
  <Nullable>enable</Nullable>
  <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  <EnableNETAnalyzers>true</EnableNETAnalyzers>
  <AnalysisLevel>latest-recommended</AnalysisLevel>
  <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
  <GenerateDocumentationFile>true</GenerateDocumentationFile>
  <Deterministic>true</Deterministic>
  <ContinuousIntegrationBuild Condition="'$(GITHUB_ACTIONS)'=='true'">true</ContinuousIntegrationBuild>
  <EnablePackageValidation>true</EnablePackageValidation>
</PropertyGroup>
```
+ `.editorconfig` con `dotnet_sort_system_directives_first`, `csharp_prefer_braces=true:warning`, `IDE0005` (using inutili) a warning, naming rules (campi privati `_camelCase`, statici `s_camelCase`, costanti PascalCase). Per `EfTurso.Data` aggiungere `<IsAotCompatible>true</IsAotCompatible>` (usa solo `System.Text.Json` DOM/senza reflection: si può garantire trim/AOT).

### A14 — `TursoParameter.Direction` ha come default `0` (valore non valido)
**File:** `TursoParameter.cs:12`
`ParameterDirection` parte da `Input = 1`; l'auto‑property inizializza a `0`, che non corrisponde a nessun membro dell'enum. Codice che confronta `Direction == ParameterDirection.Input` (frequente in layer terzi) fallisce.
**Correzione.** `public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;` e rifiutare `Output/InputOutput/ReturnValue` in esecuzione (oggi ignorati silenziosamente). `ParameterName`/`SourceColumn` sono `[AllowNull] string` nella base: restituire `string` non‑null con default `""` (elimina CS8764 e i `?? string.Empty` sparsi).

---

## 3. 🟡 Medie

### M1 — Cache statica di `HttpClient` chiavata per `(Url, Token)`: mai svuotata, DNS mai rinfrescato
**File:** `HranaHttpClient.cs:51, 64-86`
- Il token (segreto) è la **chiave** di un dizionario statico che vive quanto il processo: rotazione dei token (comune con JWT a scadenza) → crescita illimitata + segreti vecchi in memoria.
- `new HttpClient()` senza `SocketsHttpHandler.PooledConnectionLifetime` → il DNS non viene mai rivalutato (failover/endpoint cambiato = connessioni zombie).
- Nessun controllo su `MaxResponseContentBufferSize` (default 2 GB): un server o un MITM malevolo può far allocare gigabyte (DoS).

**Correzione.** Una sola `HttpClient` per **host** (`ConcurrentDictionary<string, HttpClient>`), con `SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2), EnableMultipleHttp2Connections = true }`, e il bearer impostato **per richiesta** (`HttpRequestMessage.Headers.Authorization`) così il token non entra nella chiave. Meglio ancora: accettare un `HttpMessageHandler`/`HttpClient` iniettabile da `TursoConnection` per supportare `IHttpClientFactory`, test con handler finto, proxy, Polly. Impostare `MaxResponseContentBufferSize` ragionevole (es. 64 MB, configurabile). Rinominare `_sharedHttpClients` (campo `static`) → `s_httpClients`.

### M2 — Errore HTTP: il body grezzo finisce nel messaggio dell'eccezione
**File:** `HranaHttpClient.cs:206, 225-240`
Se il body non è JSON viene copiato per intero in `HranaException.Message`: può essere una pagina HTML da MB, contenere SQL o dati. Il messaggio poi viene loggato da EF.
**Correzione.** Troncare (es. 512 caratteri), eliminare i `\r\n`, mantenere il body completo in una proprietà opzionale non loggata di default.

### M3 — Il baton non viene azzerato su errore/cancellazione
**File:** `HranaHttpClient.cs:188-223`
Se la richiesta fallisce con `HttpRequestException`, timeout, o HTTP 4xx/5xx, `_baton` resta il valore *precedente*. Senza strategia di retry (`ResetStream` è chiamato solo da `OnRetry`) il comando successivo riusa un baton morto e riceve `stream not found`. Allo stesso tempo azzerare il baton **dentro una transazione** significherebbe proseguire in autocommit senza accorgersene.
**Correzione.** Modellare lo stato: `Idle | InTransaction | Broken`. Su errore in `InTransaction` → `Broken` (ogni comando successivo lancia `InvalidOperationException("transaction aborted")` finché non si fa rollback/chiusura); su errore in `Idle` → `_baton = null`. Se la risposta non contiene la proprietà `baton`, trattarlo come `null` (oggi lascia il vecchio valore, riga 213-216).

### M4 — Parsing risposta troppo permissivo
**File:** `HranaHttpClient.cs:261-277, 323-327, 340`
- `ParseBatchResult(responseJson, expectedCount)` non verifica che `results.Count == expectedCount`; `expectedCount` serve solo come capacity. Una risposta troncata sposta silenziosamente gli esiti.
- `long.Parse`/`GetInt64`/`GetProperty` possono lanciare `FormatException`/`KeyNotFoundException`/`InvalidOperationException`: per input del server malformato dovrebbe sempre emergere una `HranaException` (così `ShouldRetryOn` e i chiamanti hanno un solo tipo da gestire). Usare `TryGetProperty` + `long.TryParse`, e un `catch (JsonException)` che incapsula.
- `ParseExecuteResult` accetta `results[0]` ma una pipeline con `close` (A1) avrà 2 elementi: validare gli indici.
- Controlli argomento mancanti: `ArgumentNullException.ThrowIfNull(statements)`, `ArgumentException.ThrowIfNullOrWhiteSpace(sql)`.

### M5 — Duplicazione in `TursoCommand` (e builder JSON)
**File:** `TursoCommand.cs:105-148`; `HranaHttpClient.cs:109-126 vs 155-176`
`ExecuteCore` e `ExecuteCoreAsync` sono copia/incolla (validazione, mapping parametri). Idem la costruzione dello `stmt` JSON tra `ExecuteStmtAsync` e `ExecuteBatchAsync`, e `ExecuteScalar` sync/async.
**Correzione.** `private (TursoConnection, HranaHttpClient, IReadOnlyList<NamedArg>) Prepare()`, `private static object? ToScalar(HranaExecuteResult r)`, `private static JsonObject BuildStatement(...)`. `TursoConnection.EnsureOpen()` dovrebbe **restituire** il client (`internal HranaHttpClient GetOpenClient()`) per eliminare i `connection.Client!` / `_client!` (null‑forgiving, righe 109, 132 e connection:60).

### M6 — `TursoCommand`: gestione nomi parametro e cast
**File:** `TursoCommand.cs:118-122, 140-144`
- `foreach (var parameter in _parameters)` itera `object` (enumeratore non generico) e poi `(TursoParameter)parameter`. Esporre `internal IReadOnlyList<TursoParameter> Items` dalla collection e iterare tipizzato (niente cast, niente boxing dell'enumeratore).
- `TrimStart('@', ':', '$')` rimuove *tutti* i prefissi (`"@@x"` → `"x"`). Usare: `name.Length > 0 && name[0] is '@' or ':' or '$' ? name[1..] : name`.
- Parametri senza nome (`?`/posizionali) generano un named arg con nome vuoto → errore remoto criptico. Lanciare subito `InvalidOperationException` oppure inviare `args` posizionali.
- `DbConnection` (setter protected) accetta qualunque `DbConnection` ma la proprietà `Connection` fa cast `(TursoConnection?)`: `InvalidCastException` tardiva. Validare nel setter.
- `_parameters` → `readonly`. Costruttore `TursoCommand(string, TursoConnection)`: `ArgumentNullException.ThrowIfNull`.

### M7 — Visitor: warning di nullabilità, `Dependencies` duplicato, local function dopo `return`
**File:** `TursoSqlTranslatingExpressionVisitor.cs`
- 8 warning CS8602/CS8603/CS8604 (`Visit()` ritorna `Expression?`).
- Il campo `_dependencies` (riga 24) duplica `Dependencies`, già `protected` nella base (`RelationalSqlTranslatingExpressionVisitor`).
- `VisitArg` è una local function dichiarata **dopo** il `return` nel ramo `default:` di uno switch (righe 147-148): legale ma illeggibile e usata dai case precedenti. Spostarla come metodo privato.
- `arguments.SequenceEqual(functionExpression.Arguments)` usa `Equals` strutturale (costoso) invece del confronto per riferimento; `functionExpression.Instance` non viene visitata.
- Il `<summary>` copiato "This is an internal API that supports the EfTurso infrastructure…" su un tipo `public` di un pacchetto NuGet è fuorviante (è il testo di EF Core).
- `SqlConstantExpression { Value: 0 }` combacia solo con `int 0`; più robusto `{ Value: 0 or 0L }`.

### M8 — Rewriter: complessità quadratica e copertura incompleta
**File:** `TursoSqlTranslatingExpressionVisitor.cs:38-55, 152-251`
1. `VisitUnary` e `VisitBinary` creano un **nuovo** `DecimalFunctionRewriter` a ogni nodo e ne fanno visitare **l'intero sotto‑albero**, che è già stato riscritto quando il figlio è stato tradotto → su espressioni annidate il costo è O(n²) in fase di compilazione della query. Basta riscrivere il nodo *locale* (i figli sono già a posto) oppure tenere l'istanza in un campo.
2. ~25 override "ritorna invariato" (Select, Case, In, Like, Exists, Join, Union, …) significano che qualsiasi `ef_*` annidato in questi nodi **non viene riscritto** (in particolare `ef_sum/ef_avg/ef_min/ef_max` delle aggregazioni `decimal` 🔎 da verificare, che nascono nel translator *queryable*, non qui). Sul server Turso → `no such function: ef_sum`.
3. **Architettura migliore:** un unico rewriter derivato da `ExpressionVisitor` (non da `SqlExpressionVisitor`) che sovrascrive solo `VisitExtension` per `SqlFunctionExpression`/`SqlBinaryExpression` e lascia a `VisitChildren` la discesa; registrato come `IQueryTranslationPostprocessorFactory` (un solo passaggio a fine traduzione, su tutta la `SelectExpression`). Elimina ~150 righe di boilerplate, copre ogni nodo, ed è O(n).
4. Aggiungere un test che iteri **tutte** le funzioni `ef_*` registrate da `SqliteConnection` e verifichi che nessuna sopravviva nello SQL generato.

### M9 — `TursoConnection`: contratto di stato e API
**File:** `TursoConnection.cs`
- Il setter di `ConnectionString` deve lanciare `InvalidOperationException` se la connessione è aperta (convenzione ADO.NET).
- `Open`/`Close` non sollevano `StateChange` (`OnStateChange(new StateChangeEventArgs(old, new))`): componenti che si agganciano all'evento non vengono avvisati.
- `Open()` non fa alcun I/O: errori di rete/credenziali compaiono solo al primo comando. Documentarlo, o aggiungere un `OpenAsync` che fa un `SELECT 1` opzionale (`Validate Connection=true`).
- `ServerVersion` è una costante inventata e non lancia se chiusa (convenzione: `InvalidOperationException`).
- `BeginDbTransaction` ignora `IsolationLevel`: qualunque livello è accettato in silenzio. SQLite supporta serializzabile (e `ReadUncommitted` con pragma); lanciare `ArgumentException` per i livelli non supportati e documentare la mappatura (`BEGIN` vs `BEGIN IMMEDIATE`).
- `ExecuteBatchAsync` pubblico espone tipi Hrana (`HranaBatchStatement`, `HranaStatementOutcome`) sul tipo ADO.NET: mappare piuttosto su **`DbBatch`** (`CanCreateBatch => true`, `CreateDbBatch`), l'astrazione standard .NET 6+ che combacia con una pipeline Hrana.
- **Manca `TursoFactory : DbProviderFactory`** (+ override `DbProviderFactory` sulla connessione): senza, `DbProviderFactories`, ORM e tool basati su factory non possono istanziare il provider.
- `using System.Threading; using System.Threading.Tasks;` (righe 3-4) ridondanti con `ImplicitUsings`.

### M10 — `TursoTransaction`
**File:** `TursoTransaction.cs`
- `Commit()`/`Rollback()` chiamati due volte inviano comunque `COMMIT` → errore remoto `no transaction is active`. Prima: `EnsureActive()` → `InvalidOperationException("This transaction has already completed")`.
- `Dispose(bool)` fa **una richiesta HTTP bloccante** (fino al timeout) dentro `Dispose`; `DisposeAsync` usa `CancellationToken.None` → può restare appeso 100 s. Usare un timeout breve dedicato (es. 5 s) con `CancellationTokenSource`.
- `catch { }` generico (righe 90, 107) inghiotte anche eccezioni fatali (OOM, ThreadAbort). Catturare `HranaException`/`HttpRequestException`/`OperationCanceledException`/`ObjectDisposedException` e tracciare il motivo (`Debug.WriteLine` / `ILogger` / `DiagnosticSource`).
- Dopo il completamento `DbConnection` dovrebbe restituire `null` (doc ADO.NET). `_connection` e `DbConnection` duplicano lo stesso riferimento.
- `IsolationLevel` memorizzato ma mai usato (vedi M9).
- **Savepoint:** implementare `SupportsSavepoints => true`, `Save/Release/Rollback(string)`. EF Core 9+ li usa per far fallire `SaveChanges` in una transazione utente senza invalidarla; MDS li supporta.
- Una `TursoTransaction` usata dopo `Connection.Close()` → `Execute` lancia solo "The connection is not open." senza contesto.

### M11 — `TursoDatabaseCreator`
**File:** `TursoDatabaseCreator.cs`
- `(long)…ExecuteScalar(…)!` — cast diretto: se il valore è `int`/`DBNull` → `InvalidCastException`. Usare `Convert.ToInt64`/pattern `is long`.
- Argomenti posizionali `null, null` poco leggibili → argomenti con nome.
- Gli override async (`ExistsAsync`, `HasTablesAsync`, `CreateAsync`, `DeleteAsync`) non sono implementati: `EnsureCreatedAsync()` ricade sul ramo sincrono della base → sync‑over‑async nascosto (A3) 🔎 da verificare quali siano `abstract`/`virtual` nella 10.0.x. Implementarli esplicitamente.
- `Exists()` ritorna sempre `true` anche con token errato/DB irraggiungibile; l'errore compare dopo, in una fase meno chiara. Valutare un `SELECT 1` leggero.
- La query SQL è una stringa magica → `private const string HasTablesSql`.

### M12 — `TursoConnectionStringBuilder`
**File:** `TursoConnectionStringBuilder.cs`
- Non deriva da `DbConnectionStringBuilder`: nessun quoting/escaping (`;` o `=` in un valore rompono il parsing), niente sinonimi (`Data Source`, `Url`, `AuthToken`), niente validazione delle chiavi.
- **Chiavi sconosciute o refusi ignorati** (`Tokem=…`): la connessione parte *senza* autenticazione e fallisce con 401 lontano dalla causa. Lanciare `ArgumentException` su chiavi non riconosciute e su segmenti senza `=` (oggi scartati silenziosamente, riga 70).
- La proprietà `Database` non è usata da nessuna parte (la connessione ritorna `"turso"`): rimuoverla o implementarla.
- Costruttore `string connectionString` ma chiamato con `string?` (CS8604, `TursoConnection.cs:80`) → `string?`.
- `if (...) Parse(...)` senza graffe (righe 17-18, 59-62): incoerente con il resto del codice → `csharp_prefer_braces`.
- `ToString()` emette il token: gli ovvi rischi di leakage (`logger.LogInformation("{cs}", builder)`); aggiungere `ToString(bool includeSecrets)` o mascherare di default.
- Chiavi `"Server"`, `"Token"`, `"Database"` come literal ripetute → `private const`.

### M13 — `TursoParameterCollection`
**File:** `TursoParameterCollection.cs`
- `Add/Insert/Contains/IndexOf(object)` con cast diretto: tipo errato → `InvalidCastException`; ADO.NET prevede `ArgumentException`/`InvalidCastException` documentati — validare esplicitamente, e `ArgumentNullException` per null.
- `GetParameter(string)` usa `First` → `InvalidOperationException`; la convenzione è `IndexOutOfRangeException`. `SetParameter(string, …)` (riga 68-73) **ignora in silenzio** un nome inesistente: deve lanciare o aggiungere.
- Confronto nomi `==` ordinale: `"@id"` ≠ `"id"` ≠ `":id"` anche se il comando li normalizza allo stesso nome (`TrimStart`). Normalizzare con la stessa funzione in `IndexOf`/`Contains`, e rilevare duplicati.
- `Contains(string)` con LINQ `Any` + closure → un `for` senza allocazioni; `AddRange` non atomico; `foreach`/`if` senza graffe (righe 26-27, 56).
- Nessun overload tipizzato (`Add(TursoParameter)`, `AddWithValue(string, object?)`).

### M14 — `TursoRetryingExecutionStrategy` / `OnRetry`
**File:** `Storage/TursoRetryingExecutionStrategy.cs:99-104`
- `Dependencies.CurrentContext.Context.Database.GetDbConnection() as TursoConnection` → cast morbido che diventa no‑op silenzioso (es. connessione wrappata). Meglio iniettare/risolvere `ITursoRelationalConnection` dalle dipendenze e chiamare un metodo dedicato.
- 429 con header `Retry-After` ignorato: catturarlo in `HranaException` e sovrascrivere `GetNextDelay` rispettando `max(RetryAfter, backoff)`.
- Sei costruttori quasi identici (DbContext × Dependencies × 3 arità): è la forma di EF, ma almeno si può togliere il blocco di `<remarks>` ripetuto con `<inheritdoc/>`.

### M15 — `HranaHttpClient` espone troppa superficie pubblica
**File:** `HranaHttpClient.cs`
Cinque tipi `public` in un unico file (`HranaExecuteResult`, `NamedArg`, `HranaBatchStatement`, `HranaStatementOutcome`, `HranaHttpClient`): una sola classe per file, e soprattutto **`internal`** per tutto ciò che è dettaglio di trasporto (c'è già `InternalsVisibleTo`). Ogni tipo pubblico è un impegno di compatibilità SemVer che un pacchetto `0.0.1-alpha` non dovrebbe prendersi ora. `HranaStatementOutcome(bool IsError, string? ErrorMessage, HranaExecuteResult? Result)` rappresenta stati illegali (`IsError=true` con `Result` valorizzato): usare una forma a somma (`Result` **o** `Error`), con metodi fabbrica.

### M16 — Lock di migrazione: SQL per interpolazione e `Thread.Sleep`
**File:** `TursoHistoryRepository.cs:103-122`
Sicuro oggi (nomi interni, timestamp generato), ma un reviewer che vede `$"… '{timestamp}'"` e `"\r\n"` hard‑coded si fermerà: usare `Dependencies.SqlGenerationHelper.DelimitIdentifier(LockTableName)` e SQL costante (con `strftime` lato server, C5) — nessuna interpolazione residua. `Thread.Sleep` nel ramo sincrono è accettabile (API di migrazione sincrona) ma va documentato; aggiungere un limite massimo di attesa complessivo (oggi il ciclo può durare indefinitamente) con `TimeoutException` esplicita.

### M17 — Costo di round‑trip delle transazioni (roadmap prestazionale)
**File:** `TursoTransaction.cs`, `TursoConnection.cs`
Ogni `SaveChanges` transazionale = `BEGIN` (1 RTT) + N statement + `COMMIT` (1 RTT), ciascuno una richiesta HTTPS verso il cloud. Due ottimizzazioni compatibili con il modello Hrana:
1. **BEGIN pigro**: non inviare `BEGIN` in `BeginTransaction`; anteporlo allo *primo* statement nella stessa pipeline (−1 RTT/transazione).
2. **COMMIT piggy‑back**: se l'ultimo statement è seguito subito da `Commit()`, accodarlo nella stessa pipeline.
Da misurare con un benchmark end‑to‑end contro un DB Turso reale prima di implementare. Considerare in prospettiva Hrana v3 (`/v3/pipeline`, `batch` con condizioni) per transazioni atomiche in una richiesta.

---

## 4. 🔵 Basse / Stile / Convenzioni .NET

| # | File:riga | Osservazione | Correzione |
|---|---|---|---|
| B-S1 | `TursoCommand.cs:23`, `TursoConnection.cs:28`, `TursoParameter.cs:14,16` | CS8764: `string?` su proprietà che la base dichiara `[AllowNull] string` | allineare firme (`string`, default `""`) o usare `[AllowNull]` |
| B-S2 | `TursoConnection.cs:3-4`, `TursoTransientExceptionDetector.cs:1-2` | `using System.Threading`, `System.Threading.Tasks`, `System.IO`, `System.Net.Http` già in `ImplicitUsings` | rimuovere (IDE0005) |
| B-S3 | `HranaHttpClient.cs:51` | nome completo `System.Collections.Concurrent.ConcurrentDictionary` inline | `using System.Collections.Concurrent;`; campo statico → `s_httpClients` |
| B-S4 | `TursoDataReader.cs:231-260` | variabili locali `iJD`, `Z`, `A`, `B`, `C`, `D`, `E`, `X1` in PascalCase/sigle (violano CA1707/IDE1006) | rinominare (`julianMillis`, `z`, `a`… ) mantenendo il commento "port di date.c di SQLite", oppure `Microsoft.Data.Sqlite`‑style con suppress locale |
| B-S5 | `HranaHttpClient.cs:356-374` | pattern variable `s`, `b` riusate per tipi diversi (`string s`/`short s`, `bool b`/`byte b`) | nomi parlanti (`text`, `int16`, `flag`, `u8`) |
| B-S6 | `TursoOptionsExtension.cs:48-49` | proprietà privata `Extension` in `ExtensionInfo` **mai usata** (dead code, IDE0051) | eliminarla |
| B-S7 | `TursoRelationalConnection.cs:30-31`, `TursoDbContextOptionsBuilderExtensions.cs:90-92` | stesso messaggio duplicato in due punti, grammatica ("a EfTurso…" → "an") | `const`/resource condiviso; usare `nameof(TursoConnection)` |
| B-S8 | `TursoDbContextOptionsBuilderExtensions.cs` | `UseTurso(DbConnection …)` accetta `DbConnection` ma poi rifiuta tutto ciò che non è `TursoConnection` (e `connection.GetType()` è NRE su `null`) | firma `TursoConnection`; `ArgumentNullException.ThrowIfNull` su `optionsBuilder`/`connection` in tutte le overload |
| B-S9 | `TursoDbContextOptionsBuilderExtensions.cs:31,55,98,168` | il blocco `AddOrUpdateExtension + ConfigureWarnings + invoke action` è ripetuto 3 volte; `ConfigureWarnings` omonimo del metodo di EF → confonde | un helper `ApplyExtension(builder, extension, action)`; rinominare `ApplyDefaultWarningConfiguration` |
| B-S10 | tutti i file `EfTurso/*` | ordinamento `using`: `EfTurso.*` in fondo, dopo `Microsoft.*`; gli `using` di `EfTurso.Data` sono ordinati alfabeticamente (E < M) | `dotnet_sort_system_directives_first` + ordine alfabetico, imposto dall'`.editorconfig` |
| B-S11 | `*.csproj` | `<RootNamespace>` ridondante (coincide col nome progetto); `Directory.Build.props` ha il commento "intentionally contains NO build items" ma ora serve anche per lo stile (A13) | rimuovere `RootNamespace`; aggiornare il commento |
| B-S12 | `TursoDesignTimeServices.cs:9-13`, vari XML doc | frase troncata ("Everything that can be inherited… is reused as-is"); costruttori pubblici di `TursoHistoryRepository` senza doc (CS1591 non scatta solo perché manca `GenerateDocumentationFile`) | completare le doc; attivare A13 |

Altri dettagli di stile minori, non numerati:
- `TursoTransientExceptionDetector.cs:44`: `statusCode is 408 or 425 or 429 or >= 500 and <= 599` corretto per precedenza (`and` > `or`) ma meglio con parentesi `or (>= 500 and <= 599)`.
- Classi `public` non `sealed` dove l'ereditarietà non è prevista (`TursoDesignTimeServices`, `TursoDatabaseCreator`…): `sealed` quando il design di EF non richiede estensibilità, per devirtualizzazione e chiarezza d'intento. (Le classi in `*.Internal` che seguono il pattern EF possono restare aperte.)
- `HranaHttpClient._disposed` non è `volatile` e `Dispose` non è thread‑safe: usare `Interlocked.Exchange`. Il `SemaphoreSlim` non disposato è giustificato nel commento, ma l'analyzer CA2213 lo segnalerà → `[SuppressMessage]` con la stessa motivazione.
- Aggiungere osservabilità: `ActivitySource("EfTurso")` per ogni pipeline (durata, stato, bytes) → integrazione OpenTelemetry; oggi il provider è una scatola nera dal lato rete.

---

## 5. Piano di intervento consigliato

| Fase | Contenuto | Rischio | Beneficio |
|---|---|---|---|
| **1 — Sicurezza e correttezza** (subito) | C1, C2, C3, C4, C5, A14 | basso/medio, con test di parità | elimina leak del token, corruzione dati e query errate |
| **2 — Contratto ADO.NET** | A4, A5, A6, A7, A8, M3, M9, M10, M13 | medio (modifica comportamento osservabile) | il provider si comporta come un provider "vero" |
| **3 — Prestazioni** | A1, A2, A3, A11, A12, M1, M17 (+ benchmark) | medio | meno RTT, meno allocazioni, niente starvation |
| **4 — Architettura / manutenibilità** | A9, A10, A13, M7, M8, M15 | basso | rompe meno ad ogni update di EF; build a 0 warning |
| **5 — Rifinitura** | resto di M e tutta la sezione 🔵 | trascurabile | leggibilità, coerenza, doc |

**Prima di toccare qualunque cosa:** introdurre il punto A13 (analyzer + `.editorconfig` + `TreatWarningsAsErrors`) in un commit separato e solo-formattazione; poi la suite di test "round‑trip tipi" (C3) e "parità servizi" (A9) in modo che ogni correzione successiva sia verificata.

> *Nota onesta sui limiti:* le voci C3, C4, M8 (punto 2), M11 e A10 poggiano sul confronto col comportamento di `Microsoft.Data.Sqlite`/EF Core Sqlite così come lo conosco; non ho eseguito codice contro Turso né aperto i sorgenti della 10.0.10. Sono tutte verificabili in pochi minuti con un test mirato — conviene farlo prima di implementare.
