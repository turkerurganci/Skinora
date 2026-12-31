using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.API.RateLimiting;
using Skinora.API.Tests.Common;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Shared.Persistence;
using StackExchange.Redis;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T186 — the server opens although no Redis connection is registered: whoever
/// needs the connection resolves it on first use, not while the host is built.
/// The host checks every registration when it opens, so one that breaks this is
/// named in the error.
/// </summary>
public class HostWithoutRedisTests
{
    [Fact]
    public async Task The_Server_Opens_Without_A_Redis_Registration()
    {
        await using var factory = new HangfireBypassFactory();
        await using var host = WithoutRedis(factory);

        using var client = host.CreateClient();

        var registered = host.Services.GetRequiredService<IServiceProviderIsService>();
        Assert.False(registered.IsService(typeof(IConnectionMultiplexer)));
        Assert.True(registered.IsService(typeof(IMarketplaceReadMemory)));
    }

    /// <summary>Without the check the test above would prove nothing.</summary>
    [Fact]
    public async Task A_Registration_That_Takes_The_Connection_At_Once_Is_Found()
    {
        await using var factory = new HangfireBypassFactory();
        await using var host = WithoutRedis(factory, services => services.AddSingleton<NeedsRedisAtOnce>());

        var error = Assert.ThrowsAny<Exception>(() => host.CreateClient());

        Assert.Contains(nameof(NeedsRedisAtOnce), error.ToString(), StringComparison.Ordinal);
    }

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> WithoutRedis(
        HangfireBypassFactory factory, Action<IServiceCollection>? add = null) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Redis:ConnectionString", "localhost:6379,abortConnect=false");
            builder.ConfigureServices(services =>
            {
                services.Remove(services.Single(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>)));
                services.AddDbContext<AppDbContext>(o => o.UseSqlite("DataSource=:memory:"));
                // The rate limiter is built with the pipeline, so it alone needs a
                // stand-in (as in RateLimitTests).
                services.Remove(services.Single(d => d.ServiceType == typeof(IRateLimiterStore)));
                services.AddSingleton<IRateLimiterStore, InMemoryRateLimiterStore>();
                services.Remove(services.Single(d => d.ServiceType == typeof(IConnectionMultiplexer)));
                add?.Invoke(services);
            });
        });

    private sealed class NeedsRedisAtOnce(IConnectionMultiplexer redis)
    {
        public IConnectionMultiplexer Redis { get; } = redis;
    }
}
