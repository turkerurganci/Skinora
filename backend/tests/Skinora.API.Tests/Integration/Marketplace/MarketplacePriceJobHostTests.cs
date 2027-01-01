using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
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
using Xunit.Abstractions;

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

    /// <summary>
    /// 08 §11.9 — Steam answers 429 to this request without a language header
    /// (measured 2026-12-30). P2P's request stays as it was before T188 (O1).
    /// </summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task On_The_Wire_Only_The_Marketplaces_Request_Names_A_Language()
    {
        using var steam = new RecordingServer();
        using var scope = Host("steam-market", steam.Address).CreateScope();
        const string requestLine =
            "GET /market/priceoverview/?appid=730&currency=1&market_hash_name=AK-47%20%7C%20Redline HTTP/1.1";

        async Task<string[]> SentByAsync(ISteamMarketPriceClient client)
        {
            var received = steam.ReceiveAsync("""{"success":true,"median_price":"$13.10"}""");
            Assert.Equal(13.10m, (await client.GetPriceAsync("AK-47 | Redline")).EffectivePrice);
            return await received;
        }

        Assert.Equal(
            [requestLine, "Accept-Language: en-US", $"Host: {steam.Host}"],
            Sorted(await SentByAsync(scope.ServiceProvider
                .GetRequiredKeyedService<ISteamMarketPriceClient>(PricingRegistration.SteamClientName))));
        Assert.Equal(
            [requestLine, $"Host: {steam.Host}"],
            Sorted(await SentByAsync(scope.ServiceProvider.GetRequiredService<ISteamMarketPriceClient>())));

        static string[] Sorted(string[] lines) =>
            [lines[0], .. lines.Skip(1).Order(StringComparer.Ordinal)];
    }

    /// <summary>A local server that keeps the exact lines of the request it is sent.</summary>
    private sealed class RecordingServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public RecordingServer() => _listener.Start();

        public string Host => _listener.LocalEndpoint.ToString()!;

        public string Address => $"http://{Host}";

        public async Task<string[]> ReceiveAsync(string body)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var connection = await _listener.AcceptTcpClientAsync(limit.Token);
            await using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            var lines = new List<string>();
            while (await reader.ReadLineAsync(limit.Token) is { Length: > 0 } line) lines.Add(line);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"), limit.Token);
            return [.. lines];
        }

        public void Dispose() => _listener.Dispose();
    }

    private IServiceProvider Host(string provider, string? steamAddress = null) => _factory.WithWebHostBuilder(builder =>
    {
        builder.UseSetting("SteamMarket:Provider", provider);
        if (steamAddress is not null) builder.UseSetting("SteamMarket:BaseUrl", steamAddress);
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
public class MarketplacePriceJobInstancesTests(ITestOutputHelper output) : IntegrationTestBase
{
    private readonly ScriptedSteam _steam = new();
    private readonly ITestOutputHelper _output = output;

    protected override async Task SeedAsync(AppDbContext context)
    {
        await MarketplaceSeed.OpenAsync(context);
        await MarketplaceSeed.SetAsync(context, "marketplace.steam_price_enabled", "true");
        for (var i = 0; i < 40; i++) context.Add(MarketplaceSeed.Product($"P{i:D2}", p => p.SteamPrice = null));
        await context.SaveChangesAsync();
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Two_Instances_Together_Send_7_Requests_A_Minute_When_Nobody_Looks()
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
        Assert.Equal(7, _steam.Asked.Count);
        Assert.Equal(7, _steam.Asked.Distinct().Count());
        await using var db = CreateContext();
        Assert.Equal(7, await db.Set<MarketplaceProduct>().CountAsync(p => p.SteamPrice == 13.10m));
    }

    /// <summary>
    /// 08 §11.9 — with the live queue setting (a worker looks into the queue every 15 s):
    /// the run a look starts is signalled to the workers, it does not wait for that.
    /// </summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task A_Looked_At_Price_Comes_Within_Seconds_Although_The_Backlog_Is_Full()
    {
        Guid product;
        await using (var db = CreateContext())
        {
            var viewed = MarketplaceSeed.Product("viewed");
            viewed.SteamPriceFetchedAt = viewed.SteamPriceAttemptedAt = DateTime.UtcNow.AddHours(-25);
            db.Add(viewed);
            await db.SaveChangesAsync();
            product = viewed.Id;
        }
        await using var host = Instance(queuePollInterval: TimeSpan.FromSeconds(15));
        await host.StartAsync(withKeeper: false, withHooks: false);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IBackgroundJobScheduler>()
            .Enqueue<MarketplacePriceCheckJob>(job => job.Execute());
        await JobChainHost.WaitUntilAsync(
            () => Task.FromResult(_steam.Asked.Count == 7), TimeSpan.FromSeconds(50), "the backlog run did not start");
        // Its last request is not its end: a look before that starts a run that finds the lock
        // taken and is cancelled. Live, the recurring run asks 10 s later; here there is none.
        await JobChainHost.WaitUntilAsync(
            async () => await host.FinishedRunsAsync(typeof(MarketplacePriceCheckJob)) == 1,
            TimeSpan.FromSeconds(50), "the backlog run did not end");

        var looked = Stopwatch.StartNew();
        scope.ServiceProvider.GetRequiredService<ISteamPriceRequests>().Request([product]);
        await JobChainHost.WaitUntilAsync(
            () => Task.FromResult(_steam.Asked.Contains("viewed")), TimeSpan.FromSeconds(50), "nobody asked");

        _output.WriteLine($"asked {looked.Elapsed.TotalSeconds:F1} s after the look");
        Assert.InRange(looked.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    /// <summary>The delayed job of a 429 goes through Hangfire's storage and back with its exact stamps.</summary>
    [Theory]
    [Trait("Category", "Integration")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Returned_Turn_Survives_The_Job_Storage(bool triedBefore)
    {
        var stamp = new DateTime(2026, 12, 31, 1, 2, 3, DateTimeKind.Utc).AddTicks(1234567);
        DateTime? turn = triedBefore ? stamp.AddDays(-1).AddTicks(1) : null;
        await using var db = CreateContext();
        var product = await db.Set<MarketplaceProduct>().FirstAsync();
        await db.Set<MarketplaceProduct>().Where(p => p.Id == product.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.SteamPriceAttemptedAt, stamp));
        await using var host = Instance();
        await host.StartAsync(withKeeper: false, withHooks: false);

        using var scope = host.Services.CreateScope();
        var (id, stampTicks, turnTicks) = (product.Id, stamp.Ticks, turn?.Ticks);
        scope.ServiceProvider.GetRequiredService<IBackgroundJobScheduler>().Schedule<SteamPriceTurns>(
            turns => turns.Return(id, stampTicks, turnTicks), TimeSpan.FromMilliseconds(100));

        await JobChainHost.WaitUntilAsync(
            async () => await db.Set<MarketplaceProduct>().AsNoTracking()
                .AnyAsync(p => p.Id == id && p.SteamPriceAttemptedAt == turn),
            TimeSpan.FromSeconds(50), "the turn did not come back");
    }

    private JobChainHost Instance(TimeSpan? queuePollInterval = null) => new(ConnectionString, configure: services =>
    {
        services.AddSingleton<ISteamMarketSpareCapacity>(new SteamMarketRateLimiter(20, TimeProvider.System));
        services.AddMarketplaceModule();
        services.AddHttpClient(PricingRegistration.SteamClientName).ConfigurePrimaryHttpMessageHandler(() => _steam);
    }, queuePollInterval: queuePollInterval);
}
