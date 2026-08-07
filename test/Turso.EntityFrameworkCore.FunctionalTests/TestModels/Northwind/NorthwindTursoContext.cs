using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.TestModels.Northwind;

namespace Turso.EntityFrameworkCore.FunctionalTests.TestModels.Northwind;

#nullable disable

/// <summary>
/// Northwind context for Turso, mirroring <c>NorthwindSqliteContext</c>.
/// The relational model (views, keyless ToSqlQuery entities) is provided by
/// <see cref="NorthwindRelationalContext"/>.
/// </summary>
public class NorthwindTursoContext(DbContextOptions options) : NorthwindRelationalContext(options);
