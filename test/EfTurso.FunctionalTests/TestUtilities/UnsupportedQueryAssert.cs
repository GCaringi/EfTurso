using Xunit;

namespace EfTurso.FunctionalTests.TestUtilities;

/// <summary>
/// Assertions for upstream conformance tests that cannot pass on a provider built on the Sqlite
/// query pipeline. Each helper runs the inherited test body and asserts the exact translation
/// failure, so the limitation is documented and pinned (a change in behavior fails the test)
/// instead of the test being skipped.
/// </summary>
internal static class UnsupportedQueryAssert
{
    private const string ApplyNotSupportedMessage =
        "Translating this query requires the SQL APPLY operation, which is not supported on SQLite.";

    private const string EfPropertyOnDefaultEntityMessage =
        "Translation of 'EF.Property<int?>(default(Order), \"OrderID\")' failed. "
        + "Either the query source is not an entity type, or the specified property does not exist on the entity type.";

    /// <summary>The query needs SQL APPLY, which Sqlite (and so Turso/libSQL) does not support.</summary>
    public static Task ApplyNotSupported(Func<Task> test)
        => AssertMessage(test, ApplyNotSupportedMessage);

    /// <summary>A collection subquery over a projection that cannot identify its elements.</summary>
    public static Task InsufficientInformationToIdentifyCollectionJoin(Func<Task> test)
        => AssertMessageStartsWith(
            test,
            "Unable to translate a collection subquery in a projection since either parent or the subquery "
            + "doesn't project necessary information required to uniquely identify it");

    /// <summary>The LINQ expression has no SQL translation (e.g. a member access on a constructor call).</summary>
    public static Task ExpressionCouldNotBeTranslated(Func<Task> test)
        => AssertMessageStartsWith(test, "The LINQ expression '", mustContain: "' could not be translated.");

    /// <summary>An <c>EF.Property</c> on a default (unbound) entity inside a correlated SelectMany.</summary>
    public static Task EfPropertyOnDefaultEntity(Func<Task> test)
        => AssertMessage(test, EfPropertyOnDefaultEntityMessage);

    private static async Task AssertMessage(Func<Task> test, string expected)
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(test);
        Assert.Equal(expected, exception.Message);
    }

    private static async Task AssertMessageStartsWith(Func<Task> test, string expectedStart, string? mustContain = null)
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(test);
        Assert.StartsWith(expectedStart, exception.Message);
        if (mustContain is not null)
        {
            Assert.Contains(mustContain, exception.Message);
        }
    }
}
