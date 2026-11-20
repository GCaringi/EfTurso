using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace EfTurso.Infrastructure;

/// <summary>
/// Options extension for Turso/libSQL, registered by <c>UseTurso()</c> on
/// <c>DbContextOptionsBuilder</c>.
///
/// Inherits all relational option plumbing (connection string, command timeout, batch sizes,
/// migrations history table, ...) from <see cref="RelationalOptionsExtension"/>, exactly like
/// the Sqlite provider does; the only Turso-specific surface is the service registration in
/// <see cref="ApplyServices"/>.
/// </summary>
public class TursoOptionsExtension : RelationalOptionsExtension
{
    /// <summary>The default value of <see cref="MigrationsLockTimeout" />.</summary>
    public static readonly TimeSpan DefaultMigrationsLockTimeout = TimeSpan.FromMinutes(5);

    /// <summary>The default value of <see cref="MigrationsLockWaitTimeout" />.</summary>
    public static readonly TimeSpan DefaultMigrationsLockWaitTimeout = TimeSpan.FromMinutes(15);

    private DbContextOptionsExtensionInfo? _info;
    private TimeSpan _migrationsLockTimeout = DefaultMigrationsLockTimeout;
    private TimeSpan _migrationsLockWaitTimeout = DefaultMigrationsLockWaitTimeout;

    /// <summary>
    /// Creates a new set of Turso options with default values.
    /// </summary>
    public TursoOptionsExtension()
    {
    }

    /// <summary>
    /// Creates a copy of an existing set of Turso options. Used by <see cref="Clone"/>.
    /// </summary>
    protected TursoOptionsExtension(TursoOptionsExtension copyFrom)
        : base(copyFrom)
    {
        _migrationsLockTimeout = copyFrom._migrationsLockTimeout;
        _migrationsLockWaitTimeout = copyFrom._migrationsLockWaitTimeout;
    }

    /// <summary>
    /// How long the migration lock may go without being renewed before another migrator treats it as
    /// abandoned and takes it over. Defaults to 5 minutes.
    /// </summary>
    public virtual TimeSpan MigrationsLockTimeout
        => _migrationsLockTimeout;

    /// <summary>
    /// The longest a migrator waits to get the migration lock before giving up with a
    /// <see cref="TimeoutException" />. Defaults to 15 minutes; <see cref="Timeout.InfiniteTimeSpan" />
    /// waits for ever.
    /// </summary>
    public virtual TimeSpan MigrationsLockWaitTimeout
        => _migrationsLockWaitTimeout;

    /// <summary>
    /// Returns a copy of these options with the given migration lock timeout.
    /// </summary>
    /// <param name="timeout">A positive time span.</param>
    public virtual TursoOptionsExtension WithMigrationsLockTimeout(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "The migration lock timeout must be positive.");
        }

        var clone = (TursoOptionsExtension)Clone();
        clone._migrationsLockTimeout = timeout;
        return clone;
    }

    /// <inheritdoc />
    public override DbContextOptionsExtensionInfo Info
        => _info ??= new ExtensionInfo(this);

    /// <inheritdoc />
    protected override RelationalOptionsExtension Clone()
        => new TursoOptionsExtension(this);

    /// <inheritdoc />
    public override void ApplyServices(IServiceCollection services)
        => services.AddEntityFrameworkTurso();

    /// <summary>
    /// Returns a copy of these options with the given maximum wait for the migration lock.
    /// </summary>
    /// <param name="timeout">A positive time span, or <see cref="Timeout.InfiniteTimeSpan" />.</param>
    public virtual TursoOptionsExtension WithMigrationsLockWaitTimeout(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout), timeout, "The migration lock wait timeout must be positive or Timeout.InfiniteTimeSpan.");
        }

        var clone = (TursoOptionsExtension)Clone();
        clone._migrationsLockWaitTimeout = timeout;
        return clone;
    }

    private sealed class ExtensionInfo(IDbContextOptionsExtension extension) : RelationalExtensionInfo(extension)
    {
        private new TursoOptionsExtension Extension
            => (TursoOptionsExtension)base.Extension;

        public override bool IsDatabaseProvider
            => true;

        public override string LogFragment
        {
            get
            {
                var fragment = base.LogFragment;
                if (Extension.MigrationsLockTimeout != DefaultMigrationsLockTimeout)
                {
                    fragment += $"MigrationsLockTimeout={Extension.MigrationsLockTimeout} ";
                }

                if (Extension.MigrationsLockWaitTimeout != DefaultMigrationsLockWaitTimeout)
                {
                    fragment += $"MigrationsLockWaitTimeout={Extension.MigrationsLockWaitTimeout} ";
                }

                return fragment;
            }
        }

        // The lock timeouts are read by services (TursoHistoryRepository) that live in the cached EF
        // service provider, so two option sets that differ in either of them must not share one.
        public override int GetServiceProviderHashCode()
            => HashCode.Combine(
                base.GetServiceProviderHashCode(),
                Extension.MigrationsLockTimeout,
                Extension.MigrationsLockWaitTimeout);

        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other)
            => other is ExtensionInfo otherInfo
                && base.ShouldUseSameServiceProvider(other)
                && Extension.MigrationsLockTimeout == otherInfo.Extension.MigrationsLockTimeout
                && Extension.MigrationsLockWaitTimeout == otherInfo.Extension.MigrationsLockWaitTimeout;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
            => debugInfo["Turso"] = "1";
    }
}
