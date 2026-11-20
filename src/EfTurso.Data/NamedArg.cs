using System.Text.Json.Nodes;

namespace EfTurso.Data;

/// <summary>
/// A named argument for a Hrana statement (SQL uses <c>:name</c>, <c>@name</c> or <c>$name</c> bindings).
/// </summary>
internal sealed record NamedArg(string Name, JsonNode? Value);
