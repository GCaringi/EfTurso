using System.Data.Common;
using EfTurso.Database.Infrastructure;

namespace Microsoft.EntityFrameworkCore
{
    /// <summary>
    /// The methods of EfTurso for the tests that are written once and compiled for both libraries: here they configure
    /// EfTurso.Database. Internal, only for the test projects.
    /// </summary>
    internal static class TursoDatabaseNames
    {
        public static DbContextOptionsBuilder UseTurso(this DbContextOptionsBuilder builder, Action<TursoDbContextOptionsBuilder>? options = null)
            => builder.UseTursoDatabase(options);

        public static DbContextOptionsBuilder UseTurso(this DbContextOptionsBuilder builder, string? connectionString, Action<TursoDbContextOptionsBuilder>? options = null)
            => builder.UseTursoDatabase(connectionString, options);

        public static DbContextOptionsBuilder UseTurso(this DbContextOptionsBuilder builder, DbConnection connection, Action<TursoDbContextOptionsBuilder>? options = null)
            => builder.UseTursoDatabase(connection, false, options);

        public static DbContextOptionsBuilder UseTurso(this DbContextOptionsBuilder builder, DbConnection connection, bool contextOwnsConnection, Action<TursoDbContextOptionsBuilder>? options = null)
            => builder.UseTursoDatabase(connection, contextOwnsConnection, options);

        public static DbContextOptionsBuilder<T> UseTurso<T>(this DbContextOptionsBuilder<T> builder, Action<TursoDbContextOptionsBuilder>? options = null)
            where T : DbContext
            => (DbContextOptionsBuilder<T>)UseTurso((DbContextOptionsBuilder)builder, options);

        public static DbContextOptionsBuilder<T> UseTurso<T>(this DbContextOptionsBuilder<T> builder, string? connectionString, Action<TursoDbContextOptionsBuilder>? options = null)
            where T : DbContext
            => builder.UseTursoDatabase(connectionString, options);

        public static DbContextOptionsBuilder<T> UseTurso<T>(this DbContextOptionsBuilder<T> builder, DbConnection connection, Action<TursoDbContextOptionsBuilder>? options = null)
            where T : DbContext
            => builder.UseTursoDatabase(connection, false, options);

        public static DbContextOptionsBuilder<T> UseTurso<T>(this DbContextOptionsBuilder<T> builder, DbConnection connection, bool contextOwnsConnection, Action<TursoDbContextOptionsBuilder>? options = null)
            where T : DbContext
            => builder.UseTursoDatabase(connection, contextOwnsConnection, options);
    }
}

namespace Microsoft.Extensions.DependencyInjection
{
    internal static class TursoDatabaseServiceNames
    {
        public static IServiceCollection AddEntityFrameworkTurso(this IServiceCollection services)
            => services.AddEntityFrameworkTursoDatabase();
    }
}
