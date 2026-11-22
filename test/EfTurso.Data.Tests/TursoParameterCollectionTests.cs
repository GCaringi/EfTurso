using System.Data.Common;
using Xunit;

namespace EfTurso.Data.Tests;

/// <summary>Validation, name lookup and duplicate detection of <see cref="TursoParameterCollection" /> (#39).</summary>
public class TursoParameterCollectionTests
{
    private sealed class ForeignParameter : DbParameter
    {
        public override System.Data.DbType DbType { get; set; }
        public override System.Data.ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; } = "x";
        public override int Size { get; set; }
        public override string SourceColumn { get; set; } = string.Empty;
        public override bool SourceColumnNullMapping { get; set; }
        public override object? Value { get; set; }
        public override void ResetDbType() { }
    }

    private static TursoParameter P(string name, object? value = null) => new() { ParameterName = name, Value = value };

    [Fact]
    public void Add_null_is_rejected()
    {
        var c = new TursoParameterCollection();

        Assert.Throws<ArgumentNullException>(() => c.Add((object)null!));
        Assert.Throws<ArgumentNullException>(() => c.Add((TursoParameter)null!));
        Assert.Throws<ArgumentNullException>(() => c.Insert(0, null!));
        Assert.Empty(c);
    }

    [Fact]
    public void A_parameter_of_another_provider_is_rejected_with_a_clear_message()
    {
        var c = new TursoParameterCollection();
        var foreign = new ForeignParameter();

        var ex = Assert.Throws<InvalidCastException>(() => c.Add(foreign));

        Assert.Contains(nameof(TursoParameter), ex.Message, StringComparison.Ordinal);
        Assert.False(c.Contains(foreign));
        Assert.Equal(-1, c.IndexOf(foreign));
    }

    [Theory]
    [InlineData("@id", "id")]
    [InlineData(":id", "@id")]
    [InlineData("$id", "id")]
    [InlineData("id", ":id")]
    public void Lookup_ignores_the_prefix_the_command_ignores(string added, string looked)
    {
        var c = new TursoParameterCollection();
        c.Add(P(added, 1));

        Assert.True(c.Contains(looked));
        Assert.Equal(0, c.IndexOf(looked));
        Assert.Equal(1, ((DbParameterCollection)c)[looked].Value);
    }

    [Fact]
    public void Only_one_prefix_is_ignored_like_in_the_command()
    {
        var c = new TursoParameterCollection();
        c.Add(P("@@x"));

        Assert.False(c.Contains("x"));
        Assert.True(c.Contains("@@x"));
        Assert.False(c.Contains("@x"));
    }

    [Fact]
    public void A_duplicate_name_is_rejected_whatever_its_prefix()
    {
        var c = new TursoParameterCollection();
        c.Add(P("@id"));

        Assert.Throws<ArgumentException>(() => c.Add(P("id")));
        Assert.Throws<ArgumentException>(() => c.Add(P(":id")));
        Assert.Throws<ArgumentException>(() => c.Insert(0, P("$id")));
        Assert.Single(c);
    }

    [Fact]
    public void Unnamed_parameters_are_not_duplicates_of_each_other()
    {
        var c = new TursoParameterCollection();

        c.Add(P(""));
        c.Add(P("@"));

        Assert.Equal(2, c.Count);
    }

    [Fact]
    public void Unknown_name_throws_IndexOutOfRange_not_InvalidOperation()
    {
        var c = new TursoParameterCollection();
        c.Add(P("a"));

        Assert.Throws<IndexOutOfRangeException>(() => ((DbParameterCollection)c)["nope"]);
        Assert.Throws<IndexOutOfRangeException>(() => c.RemoveAt("nope"));
        Assert.Throws<IndexOutOfRangeException>(() => ((DbParameterCollection)c)["nope"] = P("nope"));
        Assert.Single(c);
    }

    [Fact]
    public void Setting_by_name_replaces_the_parameter()
    {
        var c = new TursoParameterCollection();
        c.Add(P("@a", 1));
        var replacement = P("a", 2);

        ((DbParameterCollection)c)["a"] = replacement;

        Assert.Same(replacement, c.Items[0]);
    }

    [Fact]
    public void Replacing_a_parameter_with_another_that_clashes_is_rejected()
    {
        var c = new TursoParameterCollection();
        c.Add(P("a"));
        c.Add(P("b"));

        Assert.Throws<ArgumentException>(() => ((DbParameterCollection)c)[1] = P("@a"));
        Assert.Equal(["a", "b"], c.Items.Select(p => p.ParameterName));
    }

    [Fact]
    public void AddRange_is_atomic()
    {
        var c = new TursoParameterCollection();
        c.Add(P("a"));

        Assert.Throws<ArgumentException>(() => c.AddRange(new[] { P("b"), P("c"), P("@b") }));
        Assert.Throws<ArgumentException>(() => c.AddRange(new[] { P("d"), P("a") }));
        Assert.Throws<InvalidCastException>(() => c.AddRange(new object[] { P("e"), "not a parameter" }));

        Assert.Single(c);
    }

    [Fact]
    public void Typed_overloads_return_the_parameter()
    {
        var c = new TursoParameterCollection();

        var p = c.AddWithValue("@name", "x");
        var q = c.Add(P("other", 5));

        Assert.Equal("x", p.Value);
        Assert.Same(q, c.Items[1]);
        Assert.Equal(2, c.Count);
    }

    [Fact]
    public void Remove_and_Contains_by_object_do_not_throw_for_foreign_values()
    {
        var c = new TursoParameterCollection();

        Assert.False(c.Contains("text"));
        Assert.False(c.Contains(new object()));
        Assert.Throws<InvalidCastException>(() => c.Remove("text"));
    }
}
