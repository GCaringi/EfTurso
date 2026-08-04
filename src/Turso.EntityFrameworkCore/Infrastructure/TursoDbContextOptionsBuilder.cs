using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Turso.EntityFrameworkCore.Infrastructure;

/// <summary>
/// Allows Turso/libSQL specific configuration to be performed on <see cref="DbContextOptionsBuilder"/>.
/// </summary>
public class TursoDbContextOptionsBuilder : RelationalDbContextOptionsBuilder<TursoDbContextOptionsBuilder, TursoOptionsExtension>
{
    /// <summary>
    /// Creates a new builder with the given options builder.
    /// </summary>
    /// <param name="optionsBuilder">The options builder.</param>
    public TursoDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder)
        : base(optionsBuilder)
    {
    }
}
