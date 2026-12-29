namespace EfTurso.Client;

/// <summary>
/// One statement to run as part of a <see cref="HranaHttpClient.ExecuteBatchAsync"/> call.
/// </summary>
internal sealed record HranaBatchStatement(
    string Sql,
    IReadOnlyList<HranaValue>? Args = null,
    IReadOnlyList<NamedArg>? NamedArgs = null,
    bool WantRows = false);
