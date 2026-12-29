using EfTurso.FunctionalTests.TestUtilities;
using EfTurso.TestInfrastructure;

namespace Microsoft.EntityFrameworkCore.Query.Translations;

/// <summary>
/// Functions on strings, <c>string.Join</c> over a group included (#165). The overrides are the ones of the Sqlite provider
/// (<c>StringTranslationsSqliteTest</c>), except for the regular expressions.
/// </summary>
[Collection("Cloud")]
[TursoCloudCondition]
public class TursoStringTranslationsTest : StringTranslationsRelationalTestBase<TursoBasicTypesQueryFixture>
{
    public TursoStringTranslationsTest(TursoBasicTypesQueryFixture fixture, ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        fixture.TestSqlLoggerFactory.Clear();
        fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }

    public override Task Join_non_aggregate()
        => AssertTranslationFailed(base.Join_non_aggregate);

    // Turso Cloud has a REGEXP function, sqld has none (#247), and both local engines have one (#271, #272).
    public override Task Regex_IsMatch()
        => AssertRegexp(base.Regex_IsMatch);

    public override Task Regex_IsMatch_constant_input()
        => AssertRegexp(base.Regex_IsMatch_constant_input);

    private static async Task AssertRegexp(Func<Task> test)
    {
        if (TursoTestTarget.IsCloud || TursoTestTarget.IsLocalFile)
        {
            await test();
            return;
        }

        Assert.Contains("no such function: REGEXP", (await Assert.ThrowsAsync<HranaException>(test)).Message, StringComparison.Ordinal);
    }
}
