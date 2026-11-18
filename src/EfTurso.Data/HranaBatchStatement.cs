using System.Text.Json.Nodes;

namespace EfTurso.Data;

/// <summary>
/// One statement to run as part of a <see cref="HranaHttpClient.ExecuteBatchAsync"/> call.
/// </summary>
internal sealed record HranaBatchStatement(
    string Sql,
    IReadOnlyList<JsonNode?>? Args = null,
    IReadOnlyList<NamedArg>? NamedArgs = null,
    bool WantRows = false);
