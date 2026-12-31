using System.Text.RegularExpressions;

namespace EfTurso.Client;

/// <summary>One statement of a longer SQL text, with the names of the parameters it uses (without the prefix).</summary>
internal readonly record struct SqlStatement(string Text, IReadOnlyCollection<string> ParameterNames);

/// <summary>
/// Splits a SQL text at the semicolons that end a statement: the ones inside strings, quoted identifiers and comments
/// do not count. A Hrana request carries one statement at a time, while EF Core writes a whole batch of
/// <c>SaveChanges</c> as one text (#143).
/// </summary>
/// <remarks>
/// It knows nothing of the grammar, so it would cut the body of a <c>CREATE TRIGGER</c> in pieces. Use it only for
/// <c>INSERT</c>, <c>UPDATE</c>, <c>DELETE</c> and <c>SELECT</c>.
/// </remarks>
internal static partial class SqlStatementSplitter
{
    // Comments, strings, quoted names and parameters are matched so that the words in them are not taken for keywords.
    // replace( is the function; REPLACE INTO is a statement.
    [GeneratedRegex("""--[^\n]*|/\*[\s\S]*?(?:\*/|$)|'[^']*'|"[^"]*"|`[^`]*`|\[[^\]]*\]|[@:$]\w+|replace\s*\(|(?<word>\w+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    /// <summary>
    /// Whether the text is a <c>SELECT</c> or a <c>VALUES</c>, also after a <c>WITH</c>. When in doubt it says no. It
    /// does not look for a second statement, which the server refuses.
    /// </summary>
    public static bool IsQuery(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var with = false;
        for (var match = Words().Match(sql); match.Success; match = match.NextMatch())
        {
            var word = match.Groups["word"].ValueSpan;
            if (word.IsEmpty)
            {
                continue;
            }

            if (!with)
            {
                if (Is(word, "SELECT") || Is(word, "VALUES"))
                {
                    return true;
                }

                if (!Is(word, "WITH"))
                {
                    return false;
                }

                with = true;
            }
            else if (Is(word, "INSERT") || Is(word, "UPDATE") || Is(word, "DELETE") || Is(word, "REPLACE"))
            {
                return false;
            }
        }

        return with;

        static bool Is(ReadOnlySpan<char> word, string keyword) => word.Equals(keyword, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the statement can depend on <c>PRAGMA foreign_keys</c>: everything that can write, and a query that reads
    /// the setting itself, with <c>pragma_foreign_keys</c>. When in doubt it says yes.
    /// </summary>
    public static bool NeedsForeignKeys(string sql)
        => !IsQuery(sql) || sql.Contains("foreign_keys", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the text begins with a word of a statement that changes rows, tables or indexes, and that can run inside a
    /// transaction. A <c>WITH</c> counts too, because what it begins comes later.
    /// </summary>
    public static bool IsWrite(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        for (var match = Words().Match(sql); match.Success; match = match.NextMatch())
        {
            var word = match.Groups["word"].Value;
            if (word.Length > 0)
            {
                return word.ToUpperInvariant() is "INSERT" or "UPDATE" or "DELETE" or "REPLACE" or "WITH" or "CREATE" or "ALTER" or "REINDEX";
            }
        }

        return false;
    }

    /// <summary>The statements of <paramref name="sql"/> in order, without their semicolon and without empty ones.</summary>
    public static List<SqlStatement> Split(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var statements = new List<SqlStatement>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var start = 0;
        var hasContent = false;

        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (c == ';')
            {
                AddStatement(i);
                start = ++i;
            }
            else if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '-' && Next(i) == '-')
            {
                i = EndOf("\n", i + 2);
            }
            else if (c == '/' && Next(i) == '*')
            {
                i = EndOf("*/", i + 2);
            }
            else
            {
                hasContent = true;
                i = c switch
                {
                    '\'' or '"' or '`' => EndOfQuoted(c, i + 1),
                    '[' => EndOf("]", i + 1),
                    '@' or ':' or '$' => Parameter(i + 1),
                    _ when IsNameCharacter(c) => EndOfName(i + 1),
                    _ => i + 1,
                };
            }
        }

        AddStatement(sql.Length);
        return statements;

        char Next(int index) => index + 1 < sql.Length ? sql[index + 1] : '\0';

        // The position after the terminator, or the end of the text when it is missing: the server reports that error.
        int EndOf(string terminator, int from)
        {
            var end = sql.IndexOf(terminator, from, StringComparison.Ordinal);
            return end < 0 ? sql.Length : end + terminator.Length;
        }

        // A doubled quote is a quote inside the text.
        int EndOfQuoted(char quote, int from)
        {
            var end = EndOf(quote.ToString(), from);
            while (end < sql.Length && sql[end] == quote)
            {
                end = EndOf(quote.ToString(), end + 1);
            }

            return end;
        }

        int EndOfName(int from)
        {
            while (from < sql.Length && IsNameCharacter(sql[from]))
            {
                from++;
            }

            return from;
        }

        int Parameter(int from)
        {
            var end = EndOfName(from);
            if (end > from)
            {
                names.Add(sql[from..end]);
            }

            return end;
        }

        void AddStatement(int end)
        {
            if (hasContent)
            {
                statements.Add(new SqlStatement(sql[start..end].Trim(), names));
                names = new HashSet<string>(StringComparer.Ordinal);
            }

            hasContent = false;
        }
    }

    // As in SQLite: a "$" continues a name, so it starts a parameter only at the beginning of a token.
    private static bool IsNameCharacter(char c)
        => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || c >= 0x80;
}
