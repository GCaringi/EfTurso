using EfTurso.Infrastructure;

namespace EfTurso.Tests;

/// <summary>
/// The lock timeouts are read by services in the cached EF service provider, so options that differ in
/// them must not share a provider (#102).
/// </summary>
public class TursoOptionsExtensionTests
{
    private static TursoOptionsExtension Extension() => new();

    [Fact]
    public void Equal_options_share_a_service_provider()
    {
        var a = Extension().WithMigrationsLockWaitTimeout(TimeSpan.FromSeconds(2)).Info;
        var b = Extension().WithMigrationsLockWaitTimeout(TimeSpan.FromSeconds(2)).Info;

        Assert.True(a.ShouldUseSameServiceProvider(b));
        Assert.Equal(a.GetServiceProviderHashCode(), b.GetServiceProviderHashCode());
    }

    [Fact]
    public void Different_wait_timeouts_do_not_share_a_service_provider()
    {
        var a = Extension().WithMigrationsLockWaitTimeout(TimeSpan.FromSeconds(2)).Info;
        var b = Extension().Info;

        Assert.False(a.ShouldUseSameServiceProvider(b));
        Assert.False(b.ShouldUseSameServiceProvider(a));
    }

    [Fact]
    public void Different_lock_timeouts_do_not_share_a_service_provider()
    {
        var a = Extension().WithMigrationsLockTimeout(TimeSpan.FromMinutes(30)).Info;
        var b = Extension().Info;

        Assert.False(a.ShouldUseSameServiceProvider(b));
    }
}
