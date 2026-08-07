using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Turso.EntityFrameworkCore.FunctionalTests.TestModels.Northwind;
using Turso.EntityFrameworkCore.FunctionalTests.TestUtilities;

namespace Microsoft.EntityFrameworkCore.BulkUpdates;

#nullable disable

/// <summary>
/// Northwind bulk-updates fixture for the Turso conformance suite, mirroring
/// <c>NorthwindBulkUpdatesSqliteFixture</c>.
///
/// <see cref="SharedStoreFixtureBase{TContext}.RecreateStore"/> is forced to <see langword="true"/>
/// for the same reason as <see cref="TursoNorthwindQueryFixture{TModelCustomizer}"/>: the single
/// shared Turso Cloud database always exists, so every test class must rebuild its schema
/// (drop-all tables, <c>EnsureCreated</c>, seed Northwind data) to stay order-independent.
/// </summary>
public class TursoNorthwindBulkUpdatesFixture<TModelCustomizer> : NorthwindBulkUpdatesRelationalFixture<TModelCustomizer>
    where TModelCustomizer : ITestModelCustomizer, new()
{
    protected override ITestStoreFactory TestStoreFactory
        => TursoNorthwindTestStoreFactory.Instance;

    protected override Type ContextType
        => typeof(NorthwindTursoContext);

    protected override bool RecreateStore
        => true;
}
