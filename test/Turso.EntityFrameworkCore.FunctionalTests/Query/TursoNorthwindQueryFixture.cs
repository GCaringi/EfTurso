using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Turso.EntityFrameworkCore.FunctionalTests.TestModels.Northwind;
using Turso.EntityFrameworkCore.FunctionalTests.TestUtilities;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

/// <summary>
/// Northwind fixture for the Turso conformance suite, mirroring
/// <c>NorthwindQuerySqliteFixture</c>.
///
/// <see cref="SharedStoreFixtureBase{TContext}.RecreateStore"/> is forced to <see langword="true"/>:
/// every test class gets a fresh, self-contained schema on the single shared Turso Cloud database
/// (drop-all tables, <c>EnsureCreated</c>, seed Northwind data). This keeps classes order-independent
/// even though they share one physical database.
/// </summary>
public class TursoNorthwindQueryFixture<TModelCustomizer> : NorthwindQueryRelationalFixture<TModelCustomizer>
    where TModelCustomizer : ITestModelCustomizer, new()
{
    protected override ITestStoreFactory TestStoreFactory
        => TursoNorthwindTestStoreFactory.Instance;

    protected override Type ContextType
        => typeof(NorthwindTursoContext);

    protected override bool RecreateStore
        => true;
}
