using Microsoft.EntityFrameworkCore.Infrastructure;

#if TURSO_DATABASE
namespace EfTurso.Database.Infrastructure;
#else
namespace EfTurso.Infrastructure;
#endif

/// <summary>
/// This is an internal API that supports the EfTurso infrastructure and not
/// subject to the same compatibility standards as public APIs.
/// The options that the singleton services of EF Core need.
/// </summary>
public class TursoSingletonOptions : ISingletonOptions
{
    /// <summary>See <see cref="TursoDbContextOptionsBuilder.UseExactDecimals" />.</summary>
    public virtual bool ExactDecimals { get; private set; }

    /// <inheritdoc />
    public virtual void Initialize(IDbContextOptions options)
        => ExactDecimals = Read(options);

    /// <inheritdoc />
    public virtual void Validate(IDbContextOptions options)
    {
        // Only with UseInternalServiceProvider: EF Core makes a provider for each value by itself.
        if (Read(options) != ExactDecimals)
        {
            throw new InvalidOperationException(
                "UseExactDecimals is on for some contexts and off for others that share one service provider through "
                + "UseInternalServiceProvider. Use the same value, or a service provider for each.");
        }
    }

    private static bool Read(IDbContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.FindExtension<TursoOptionsExtension>() is { ExactDecimals: true };
    }
}
