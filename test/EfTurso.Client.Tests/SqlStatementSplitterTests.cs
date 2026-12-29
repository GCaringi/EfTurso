namespace EfTurso.Client.Tests;

/// <summary>How the text of a <c>SaveChanges</c> batch is split into statements and parameters (#143).</summary>
public class SqlStatementSplitterTests
{
    [Theory]
    [InlineData("SELECT 1", new[] { "SELECT 1" })]
    [InlineData("SELECT 1;", new[] { "SELECT 1" })]
    [InlineData("SELECT 1;\r\nSELECT 2;\r\n\r\n", new[] { "SELECT 1", "SELECT 2" })]
    [InlineData(" ; ;\n", new string[0])]
    [InlineData("", new string[0])]
    [InlineData("SELECT ';' ; SELECT 'it''s; here'", new[] { "SELECT ';'", "SELECT 'it''s; here'" })]
    [InlineData("SELECT \"a;b\"\"c;\", `d;e`, [f;g]; SELECT 2", new[] { "SELECT \"a;b\"\"c;\", `d;e`, [f;g]", "SELECT 2" })]
    [InlineData("-- a; b\nSELECT 1; /* c; d */ SELECT 2", new[] { "-- a; b\nSELECT 1", "/* c; d */ SELECT 2" })]
    [InlineData("SELECT 1; -- the end; really", new[] { "SELECT 1" })]
    [InlineData("SELECT 4 - 2 / 1; SELECT 2", new[] { "SELECT 4 - 2 / 1", "SELECT 2" })]
    [InlineData("SELECT 'never closed; SELECT 2", new[] { "SELECT 'never closed; SELECT 2" })]
    public void Semicolons_split_only_between_statements(string sql, string[] expected)
        => Assert.Equal(expected, SqlStatementSplitter.Split(sql).Select(s => s.Text));

    [Fact]
    public void Each_statement_names_only_its_own_parameters()
    {
        var statements = SqlStatementSplitter.Split(
            """
            INSERT INTO "T" ("a@x", b$c) VALUES (@p0, @p1, '@no', :p2, $p3); -- @comment
            UPDATE "T" SET "a" = @p10 WHERE "b" = @p10 AND "c" = @p1;
            DELETE FROM "T";
            """);

        Assert.Equal(["p0", "p1", "p2", "p3"], statements[0].ParameterNames.Order());
        Assert.Equal(["p1", "p10"], statements[1].ParameterNames.Order());
        Assert.Empty(statements[2].ParameterNames);
    }
}
