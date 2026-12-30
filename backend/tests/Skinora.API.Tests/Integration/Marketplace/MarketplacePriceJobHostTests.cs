using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Skinora.API.Tests.Common;
using Skinora.API.Tests.Integration.JobChains;
using Skinora.Marketplace;
using Skinora.Marketplace.Application.Pricing;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Persistence;
using Skinora.Shared.SteamMarket;
using Skinora.Shared.Tests.Integration;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>T188 (08 §11.9) — the marketplace's client and P2P's, as the real host registers them.</summary>
public class MarketplacePriceClientCompositionTests : IClassFixture<HangfireBypassFactory>
{
    private readonly HangfireBypassFactory _factory;

    public MarketplacePriceClientCompositionTests(HangfireBypassFactory factory) => _factory = factory;

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("logging", typeof(LoggingSteamMarketPriceClient))]
    [InlineData("steam-market", typeof(SteamMarketPriceClient))]
    public void P2Ps_Client_Follows_Its_Own_Setting_And_The_Marketplace_Has_Another(string provider, Type p2pClient)
    {
        using var scope = Host(provider).CreateScope();

        // The default resolves P2P's; the marketplace's is reached only by name.
        Assert.IsType(p2pClient, scope.ServiceProvider.GetRequiredService<ISteamMarketPriceClient>());
        Assert.IsType<SteamMarketPriceClient>(
            scope.ServiceProvider.GetRequiredKeyedService<ISteamMarketPriceClient>(PricingRegistration.SteamClientName));
        // One window for both clients.
        Assert.Same(
            scope.ServiceProvider.GetRequiredService<ISteamMarketRateLimiter>(),
            scope.ServiceProvider.GetRequiredService<ISteamMarketSpareCapacity>());
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void The_Host_Builds_The_Job_And_Registers_It()
    {
        using var scope = Host("logging").CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<MarketplacePriceCheckJob>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ISteamPriceRequests>());
        Assert.Contains(scope.ServiceProvider.GetServices<IHostedService>(), s => s is MarketplacePriceCheckJobRegistrar);
    }

    private IServiceProvider Host(string provider) => _factory.WithWebHostBuilder(builder =>
    {
        builder.UseSetting("SteamMarket:Provider", provider);
        builder.ConfigureServices(services =>
        {
            services.Remove(services.Single(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>)));
            services.AddDbContext<AppDbContext>(o => o.UseSqlite("DataSource=:memory:"));
        });
    }).Services;
}

/// <summary>
/// T188 — two backend instances on one database, each with a real Hangfire server and
/// its own memory: together they stay within the rate of one.
/// </summary>
public class MarketplacePriceJobInstancesTests : IntegrationTestBase
{
    private readonly ScriptedSteam _steam = new();

    protected override async Task SeedAsync(AppDbContext context)
    {
        await MarketplaceSeed.OpenAsync(context);
        await MarketplaceSeed.SetAsync(context, "marketplace.steam_price_enabled", "true");
        for (var i = 0; i < 40; i++) context.Add(MarketplaceSeed.Product($"P{i:D2}", p => p.SteamPrice = null));
        await context.SaveChangesAsync();
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Two_Instances_Together_Send_10_Requests_A_Minute()
    {
        // Slow answers keep a run open while the other instance's runs come and go.
        _steam.Answer = _ =>
        {
            Thread.Sleep(100);
            return ScriptedSteam.Price("$13.10");
        };
        await using var first = Instance();
        await using var second = Instance();
        await first.StartAsync(withKeeper: false, withHooks: false);
        await second.StartAsync(withKeeper: false, withHooks: false);

        for (var i = 0; i < 6; i++)
        {
            foreach (var instance in new[] { first, second })
            {
                using var scope = instance.Services.CreateScope();
                scope.ServiceProvider.GetRequiredService<IBackgroundJobScheduler>()
                    .Enqueue<MarketplacePriceCheckJob>(job => job.Execute());
            }
        }

        await JobChainHost.WaitUntilAsync(
            async () => await first.LiveLinksAsync(typeof(MarketplacePriceCheckJob)) == 0,
            TimeSpan.FromSeconds(50), "the runs did not end");
        Assert.Equal(10, _steam.Asked.Count);
        Assert.Equal(10, _steam.Asked.Distinct().Count());
        await using var db = CreateContext();
        Assert.Equal(10, await db.Set<MarketplaceProduct>().CountAsync(p => p.SteamPrice == 13.10m));
    }

    private JobChainHost Instance() => new(ConnectionString, configure: services =>
    {
        services.AddSingleton<ISteamMarketSpareCapacity>(new SteamMarketRateLimiter(20, TimeProvider.System));
        services.AddMarketplaceModule();
        services.AddHttpClient(PricingRegistration.SteamClientName).ConfigurePrimaryHttpMessageHandler(() => _steam);
    });
}
