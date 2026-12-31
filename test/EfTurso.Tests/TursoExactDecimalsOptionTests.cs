using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace EfTurso.Tests;

/// <summary><c>UseExactDecimals</c> (#280) without a database. What the queries give is in <c>DecimalChecks</c>.</summary>
public class TursoExactDecimalsOptionTests
{
    // Nothing listens there: the tests must fail before a request.
    private const string Server = "Server=http://localhost:1";

    private sealed class Price
    {
        public int Id { get; set; }
        public decimal Value { get; set; }
    }

    private sealed class Prices(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Price> Items => Set<Price>();
    }

    [Fact]
    public async Task A_server_is_refused()
    {
        await using var context = new Prices(new DbContextOptionsBuilder().UseTurso(Server, o => o.UseExactDecimals()).Options);
        Assert.Contains("UseExactDecimals", Assert.Throws<NotSupportedException>(() => context.Items.ToList()).Message, StringComparison.Ordinal);
        var error = await Assert.ThrowsAsync<NotSupportedException>(() => context.Database.OpenConnectionAsync());
        Assert.Contains("local file", error.Message, StringComparison.Ordinal);

        await using var connection = new TursoConnection(Server);
        await using var given = new Prices(new DbContextOptionsBuilder().UseTurso(connection, o => o.UseExactDecimals()).Options);
        Assert.Throws<NotSupportedException>(() => given.Database.OpenConnection());
    }

    [Fact]
    public void The_SQL_changes_only_with_the_option()
    {
        static string Sql(Action<TursoDbContextOptionsBuilder>? options)
        {
            using var context = new Prices(new DbContextOptionsBuilder().UseTurso(Server, options).Options);
            return context.Items.Where(p => p.Value * 2 > 1).OrderBy(p => p.Value).ToQueryString()
                + context.Items.GroupBy(p => p.Id).Select(g => g.Sum(p => p.Value)).ToQueryString();
        }

        var normal = Sql(null);
        Assert.DoesNotContain("ef_", normal, StringComparison.Ordinal);
        Assert.Equal(normal, Sql(o => o.UseExactDecimals(false)));

        var exact = Sql(o => o.UseExactDecimals());
        Assert.DoesNotContain("REAL", exact, StringComparison.Ordinal);
        Assert.Contains("ef_compare(ef_multiply(", exact, StringComparison.Ordinal);
        Assert.Contains("EF_DECIMAL", exact, StringComparison.Ordinal); // in quotes from EF Core 11
        Assert.Contains("ef_sum(", exact, StringComparison.Ordinal);
    }

    [Fact]
    public void The_option_is_part_of_the_options()
    {
        var off = new TursoOptionsExtension();
        var on = off.WithExactDecimals(true);

        Assert.False(off.ExactDecimals);
        Assert.True(on.ExactDecimals);
        Assert.True(on.WithMigrationsLockTimeout(TimeSpan.FromMinutes(1)).ExactDecimals); // kept in a copy
        Assert.False(on.Info.ShouldUseSameServiceProvider(off.Info));
        Assert.NotEqual(off.Info.GetServiceProviderHashCode(), on.Info.GetServiceProviderHashCode());
        Assert.Contains("ExactDecimals", on.Info.LogFragment, StringComparison.Ordinal);
        Assert.DoesNotContain("ExactDecimals", off.Info.LogFragment, StringComparison.Ordinal);
    }

    [Fact]
    public void One_service_provider_needs_one_value()
    {
        using var services = new ServiceCollection().AddEntityFrameworkTurso().BuildServiceProvider();
        DbContextOptions Options(bool exact)
            => new DbContextOptionsBuilder().UseTurso(Server, o => o.UseExactDecimals(exact)).UseInternalServiceProvider(services).Options;

        using var first = new Prices(Options(true));
        Assert.Contains("ef_compare", first.Items.Where(p => p.Value > 1).ToQueryString(), StringComparison.Ordinal);

        using var second = new Prices(Options(false));
        var error = Assert.Throws<InvalidOperationException>(() => second.Items.ToQueryString());
        Assert.Contains("UseInternalServiceProvider", error.Message, StringComparison.Ordinal);
    }
}
