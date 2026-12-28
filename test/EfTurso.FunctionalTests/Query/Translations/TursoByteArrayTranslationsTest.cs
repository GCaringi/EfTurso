using EfTurso.FunctionalTests.TestUtilities;

namespace Microsoft.EntityFrameworkCore.Query.Translations;

/// <summary>
/// Functions on <c>byte[]</c> (#165).
/// The overrides are the ones of the Sqlite provider (<c>ByteArrayTranslationsSqliteTest</c>), whose pipeline this provider reuses.
/// </summary>
[Collection("Cloud")]
[TursoCloudCondition]
public class TursoByteArrayTranslationsTest : ByteArrayTranslationsTestBase<TursoBasicTypesQueryFixture>
{
    public TursoByteArrayTranslationsTest(TursoBasicTypesQueryFixture fixture, ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        fixture.TestSqlLoggerFactory.Clear();
        fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }

    // Access by position is not translated: dotnet/efcore#16428.
    public override Task Index()
        => AssertTranslationFailed(base.Index);

    public override Task First()
        => AssertTranslationFailed(base.First);
}
