#if TURSO_DATABASE
namespace EfTurso.Database.Scaffolding.Internal;
#else
using EfTurso.Metadata.Internal;

namespace EfTurso.Scaffolding.Internal;
#endif

/// <summary>
/// Reads from the text of a <c>CREATE TABLE</c> the facts about its columns that no <c>PRAGMA</c> gives:
/// <c>AUTOINCREMENT</c> and the collation, which the Sqlite provider asks the native library for and a remote database does
/// not have, and the number of values of a vector, which Turso Database leaves out of the type.
/// </summary>
/// <remarks>
/// The text comes from <c>sqlite_master</c>, so SQLite has already accepted it: the parser relies on that and does not
/// look for errors. <c>COLLATE</c> and <c>AUTOINCREMENT</c> are reserved words, so without quotes they are never names.
/// </remarks>
internal static class CreateTableParser
{
    internal readonly record struct ColumnFacts(string? Collation, bool AutoIncrement, string? VectorType = null);

    private enum TokenKind
    {
        /// <summary>A keyword, a name without quotes or a number.</summary>
        Word,

        /// <summary>A name or a string in quotes; the text is without them.</summary>
        Quoted,

        Symbol,
    }

    // Depth is how many parentheses are open around the token: 1 for the columns and the constraints of the table.
    private readonly record struct Token(TokenKind Kind, string Text, int Depth)
    {
        public bool Is(string keyword) => Kind == TokenKind.Word && Text.Equals(keyword, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The columns that have a <c>COLLATE</c>, an <c>AUTOINCREMENT</c> or the type <c>F32_BLOB(n)</c>, by name.</summary>
    public static Dictionary<string, ColumnFacts> Parse(string sql)
    {
        var facts = new Dictionary<string, ColumnFacts>(StringComparer.OrdinalIgnoreCase);
        var definition = new List<Token>();
        foreach (var token in Tokenize(sql))
        {
            if (token is { Kind: TokenKind.Symbol, Depth: 1, Text: "," or ")" })
            {
                AddDefinition(definition, facts);
                definition.Clear();
                if (token.Text == ")")
                {
                    break; // what follows are the options of the table
                }
            }
            else if (token.Depth > 0 && token is not { Kind: TokenKind.Symbol, Depth: 1, Text: "(" })
            {
                definition.Add(token);
            }
        }

        return facts;
    }

#if !TURSO_DATABASE
    /// <summary>
    /// The column and the options of <c>CREATE INDEX ... (libsql_vector_idx(column, 'option=value', ...))</c>. <see langword="null"/>
    /// if the index has something else too, such as a <c>WHERE</c>.
    /// </summary>
    public static (string Column, VectorIndexOptions Options)? ParseVectorIndex(string sql)
    {
        var tokens = Tokenize(sql).ToList();
        var function = tokens.FindIndex(t => t is { Kind: not TokenKind.Symbol, Depth: 1 } && t.Text.Equals("libsql_vector_idx", StringComparison.OrdinalIgnoreCase));
        if (function < 0 || tokens[(function + 1)..] is not [{ Text: "(" }, { Kind: not TokenKind.Symbol } column, .. var rest, { Text: ")" }, { Text: ")" }])
        {
            return null;
        }

        var options = new List<string>();
        for (var i = 0; i < rest.Count; i += 2)
        {
            if (rest[i] is not { Kind: TokenKind.Symbol, Text: "," } || i + 1 == rest.Count || rest[i + 1].Kind != TokenKind.Quoted)
            {
                return null;
            }

            options.Add(rest[i + 1].Text);
        }

        return VectorIndexOptions.Parse(options) is { } parsed ? (column.Text, parsed) : null;
    }

#endif
    // One column, or one or more constraints of the table.
    private static void AddDefinition(List<Token> tokens, Dictionary<string, ColumnFacts> facts)
    {
        if (tokens.Count == 0)
        {
            return;
        }

        var first = tokens[0];
        if (first.Is("CONSTRAINT") || first.Is("PRIMARY") || first.Is("UNIQUE") || first.Is("CHECK") || first.Is("FOREIGN"))
        {
            // PRIMARY KEY (id AUTOINCREMENT): SQLite allows it for a single column.
            var primary = tokens.FindIndex(t => t.Depth == 1 && t.Is("PRIMARY"));
            if (primary >= 0 && primary + 3 < tokens.Count && tokens.Exists(t => t.Is("AUTOINCREMENT")))
            {
                var name = tokens[primary + 3].Text; // after PRIMARY, KEY and the parenthesis
                facts[name] = facts.GetValueOrDefault(name) with { AutoIncrement = true };
            }

            return;
        }

        // Only depth 1: a COLLATE inside the expression of a default, a check or a generated column is not of the column.
        var collate = tokens.FindLastIndex(t => t.Depth == 1 && t.Is("COLLATE"));
        var collation = collate >= 0 && collate + 1 < tokens.Count ? tokens[collate + 1].Text : null;
        var autoIncrement = tokens.Exists(t => t.Depth == 1 && t.Is("AUTOINCREMENT"));
        var vectorType = tokens is [_, { Text: var type }, { Text: "(" }, { Text: var count }, { Text: ")" }, ..]
            && TursoVectorTypeMapping.TryParse($"{type}({count})", out _)
                ? $"{type}({count})"
                : null;
        if (collation is not null || autoIncrement || vectorType is not null)
        {
            facts[first.Text] = new ColumnFacts(collation, autoIncrement, vectorType);
        }
    }

    // A parenthesis has the depth of what it encloses.
    private static IEnumerable<Token> Tokenize(string sql)
    {
        var depth = 0;
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var start = i;
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                i = EndOf(sql, "\n", i + 2);
            }
            else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                i = EndOf(sql, "*/", i + 2);
            }
            else if (c is '\'' or '"' or '`')
            {
                i = EndOf(sql, c.ToString(), i + 1);
                while (i < sql.Length && sql[i] == c)
                {
                    i = EndOf(sql, c.ToString(), i + 1); // a doubled quote is a quote inside the text
                }

                yield return new Token(TokenKind.Quoted, sql[(start + 1)..(i - 1)].Replace(new string(c, 2), c.ToString(), StringComparison.Ordinal), depth);
            }
            else if (c == '[')
            {
                i = EndOf(sql, "]", i + 1);
                yield return new Token(TokenKind.Quoted, sql[(start + 1)..(i - 1)], depth);
            }
            else if (IsNameCharacter(c))
            {
                while (i < sql.Length && IsNameCharacter(sql[i]))
                {
                    i++;
                }

                yield return new Token(TokenKind.Word, sql[start..i], depth);
            }
            else
            {
                i++;
                if (c == '(')
                {
                    depth++;
                }

                yield return new Token(TokenKind.Symbol, c.ToString(), depth);
                if (c == ')')
                {
                    depth--;
                }
            }
        }
    }

    private static int EndOf(string sql, string terminator, int from)
    {
        var end = sql.IndexOf(terminator, from, StringComparison.Ordinal);
        return end < 0 ? sql.Length : end + terminator.Length;
    }

    private static bool IsNameCharacter(char c)
        => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || c >= 0x80;
}
