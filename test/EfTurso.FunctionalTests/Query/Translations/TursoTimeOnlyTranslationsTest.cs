using EfTurso.FunctionalTests.TestUtilities;

namespace Microsoft.EntityFrameworkCore.Query.Translations.Temporal;

/// <summary>
/// Functions on <c>TimeOnly</c>, <c>Hour</c>, <c>Minute</c> and <c>Second</c> of EF Core 11 included (#165).
/// The overrides are the ones of the Sqlite provider (<c>TimeOnlyTranslationsSqliteTest</c>), whose pipeline this provider reuses.
/// </summary>
[Collection("Cloud")]
[TursoCloudCondition]
public class TursoTimeOnlyTranslationsTest : TimeOnlyTranslationsTestBase<TursoBasicTypesQueryFixture>
{
    public TursoTimeOnlyTranslationsTest(TursoBasicTypesQueryFixture fixture, ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        fixture.TestSqlLoggerFactory.Clear();
        fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }

    public override Task Millisecond()
        => AssertTranslationFailed(base.Millisecond);

    public override Task Microsecond()
        => AssertTranslationFailed(base.Microsecond);

    public override Task Nanosecond()
        => AssertTranslationFailed(base.Nanosecond);

    public override Task AddHours()
        => AssertTranslationFailed(base.AddHours);

    public override Task AddMinutes()
        => AssertTranslationFailed(base.AddMinutes);

    public override Task Add_TimeSpan()
        => AssertTranslationFailed(base.Add_TimeSpan);

    public override Task IsBetween()
        => AssertTranslationFailed(base.IsBetween);

    public override Task Subtract()
        => AssertTranslationFailed(base.Subtract);

    public override Task FromDateTime_compared_to_property()
        => AssertTranslationFailed(base.FromDateTime_compared_to_property);

    public override Task FromDateTime_compared_to_parameter()
        => AssertTranslationFailed(base.FromDateTime_compared_to_parameter);

    public override Task FromDateTime_compared_to_constant()
        => AssertTranslationFailed(base.FromDateTime_compared_to_constant);

    public override Task FromTimeSpan_compared_to_property()
        => AssertTranslationFailed(base.FromTimeSpan_compared_to_property);

    public override Task FromTimeSpan_compared_to_parameter()
        => AssertTranslationFailed(base.FromTimeSpan_compared_to_parameter);

    public override Task Order_by_FromTimeSpan()
        => AssertTranslationFailed(base.Order_by_FromTimeSpan);
}
