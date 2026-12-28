using EfTurso.FunctionalTests.TestUtilities;
using Microsoft.EntityFrameworkCore.TestUtilities;

namespace Microsoft.EntityFrameworkCore.Query.Translations;

/// <summary>
/// The fixture of the official translation suites, on the selected Turso server. The schema is created again for every
/// class, as in <see cref="TursoNorthwindQueryFixture{TModelCustomizer}"/>.
/// </summary>
public class TursoBasicTypesQueryFixture : BasicTypesQueryFixtureBase, ITestSqlLoggerFactory
{
    protected override ITestStoreFactory TestStoreFactory
        => TursoTestStoreFactory.Instance;

    protected override bool RecreateStore
        => true;

    public TestSqlLoggerFactory TestSqlLoggerFactory
        => (TestSqlLoggerFactory)ListLoggerFactory;
}
