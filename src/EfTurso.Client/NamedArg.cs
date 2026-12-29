namespace EfTurso.Client;

/// <summary>
/// A named argument for a Hrana statement (SQL uses <c>:name</c>, <c>@name</c> or <c>$name</c> bindings).
/// </summary>
internal readonly record struct NamedArg(string Name, HranaValue Value);
