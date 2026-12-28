using EfTurso.Data;
using EfTurso.FunctionalTests.TestUtilities;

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

    // The server has no REGEXP function (#247).
    public override Task Regex_IsMatch()
        => AssertNoRegexp(base.Regex_IsMatch);

    public override Task Regex_IsMatch_constant_input()
        => AssertNoRegexp(base.Regex_IsMatch_constant_input);

    private static async Task AssertNoRegexp(Func<Task> test)
        => Assert.Contains("REGEXP", (await Assert.ThrowsAsync<HranaException>(test)).Message, StringComparison.OrdinalIgnoreCase);
}
