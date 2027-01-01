using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Infrastructure.Orders;
using Skinora.Marketplace.Infrastructure.SteamReads;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Steam;
using StackExchange.Redis;
using Xunit.Abstractions;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T193 — "Buy" with the real Steam reads and the real memory over a Redis protocol; only the
/// Steam service is a stand-in. What it costs, what the read itself changes, and what stays
/// true without Redis.
/// </summary>
public class BuyingCostTests(RedisServer redis, ITestOutputHelper output) : BuyingTestBase, IClassFixture<RedisServer>
{
    private readonly FakeSteamService _steam = new() { Inventory = () => Task.FromResult(FakeSteamService.Items(Asset)) };

    private ServiceProvider Wire(IConnectionMultiplexer? connection = null, params IInterceptor[] interceptors) => Buying(s =>
    {
        s.AddSingleton<IConnectionMultiplexer>(connection ?? redis.Connection);
        s.Replace(ServiceDescriptor.Singleton<IMarketplaceReadMemory>(sp => new RedisMarketplaceReadMemory(
            sp.GetRequiredService<IConnectionMultiplexer>(), Clock, NullLogger<RedisMarketplaceReadMemory>.Instance)
        {
            Patience = RedisServer.Patience,
        }));
        s.Replace(ServiceDescriptor.Singleton<IBuyMemory>(sp => new RedisBuyMemory(
            sp.GetRequiredService<IConnectionMultiplexer>(), Clock, NullLogger<RedisBuyMemory>.Instance)
        {
            Patience = RedisServer.Patience,
        }));
        s.AddScoped<IReservedSteamReads>(_ => _steam.Client());
        s.Replace(ServiceDescriptor.Scoped<IMarketplaceSteamReads, MarketplaceSteamReads>());
    }, interceptors);

    // ---------------- what it costs ----------------

    [Fact]
    public async Task The_Page_Costs_No_Steam_Read_And_An_Order_One_Inventory_And_Three_Samples_A_Day()
    {
        var second = await SaveAsync(OfferOf((await SaveSellerAsync(1)).Id, "555"));
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items(Asset, "555"));
        await using var services = Wire();

        Assert.NotNull((await CheckoutAsync(services)).Value);
        Assert.Equal((0, 0, 0, 0), (_steam.Reservations.Count, _steam.InventoryReads, _steam.SamplesRead, TradeHold.Asked));

        Placed(await BuyAsync(services));
        Assert.Equal((1, 1, 3, 1), (_steam.Reservations.Count, _steam.InventoryReads, _steam.SamplesRead, TradeHold.Asked));

        // A clean buyer is remembered for a day; the seller's inventory is always read.
        Placed(await BuyAsync(services, Purchase(listingId: second.Id)));
        Assert.Equal((2, 2, 3, 2), (_steam.Reservations.Count, _steam.InventoryReads, _steam.SamplesRead, TradeHold.Asked));
    }

    /// <summary>The numbers of the report: a change that adds a query to the lock is seen here.</summary>
    [Fact]
    public async Task The_Queries_And_The_Time_Under_The_Lock()
    {
        var log = new QueryLog();
        await using var services = Wire(interceptors: log);
        // Compiled queries and open connections, as on a server that has been running.
        var other = await SaveAsync(OfferOf((await SaveSellerAsync(1)).Id, "555"));
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items(Asset, "555"));
        await CheckoutAsync(services);
        Placed(await BuyAsync(services, Purchase(listingId: other.Id), (await SaveBuyerAsync(1)).Id));

        log.Clear();
        Assert.NotNull((await CheckoutAsync(services)).Value);
        var page = log.Total;
        log.Clear();
        Placed(await BuyAsync(services));

        output.WriteLine($"MK5: {page} queries. MK19: {log.Total} queries, {log.UnderLock} under the lock, held {log.Held.TotalMilliseconds:0} ms");
        Assert.InRange(page, 1, 16);
        Assert.InRange(log.Total, 1, 75);
        Assert.InRange(log.UnderLock, 1, 32);
        // No network call is among them; the bound only says "not seconds" on a loaded machine.
        Assert.InRange(log.Held, TimeSpan.Zero, TimeSpan.FromSeconds(3));
    }

    /// <summary>Counts the commands, and measures from the first account lock to the commit.</summary>
    private sealed class QueryLog : DbCommandInterceptor, IDbTransactionInterceptor
    {
        private int _total, _underLock;
        private long _lockedAt;
        private bool _locked;

        public int Total => _total;
        public int UnderLock => _underLock;
        public TimeSpan Held { get; private set; }

        public void Clear() => (_total, _underLock, _locked, Held) = (0, 0, false, TimeSpan.Zero);

        private void Count(DbCommand command)
        {
            Interlocked.Increment(ref _total);
            if (!_locked && command.CommandText.Contains(ShortWait.AccountLock, StringComparison.Ordinal))
                (_locked, _lockedAt) = (true, Stopwatch.GetTimestamp());
            if (_locked) Interlocked.Increment(ref _underLock);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }

        public Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (_locked) (_locked, Held) = (false, Stopwatch.GetElapsedTime(_lockedAt));
            return Task.CompletedTask;
        }
    }

    // ---------------- what the read says ----------------

    [Fact]
    public async Task The_Read_Itself_Closes_The_Listing_And_The_Order_Sees_It()
    {
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items("999"));
        await using var services = Wire();

        Assert.Equal("LISTING_NOT_AVAILABLE", (await BuyAsync(services)).Refusal?.Code);

        Assert.Equal(MarketplaceListingCloseReason.ITEM_NOT_FOUND, (await ReadListingAsync(Offer.Id)).CloseReason);
        Assert.Equal(0, await CountAsync<MarketplaceOrder>());
    }

    [Fact]
    public async Task A_Private_Inventory_Hides_The_Seller_And_Opens_No_Order()
    {
        var next = await SaveAsync(OfferOf(Seller.Id, "555", 60m));
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Private());
        await using var services = Wire();

        var answer = await BuyAsync(services);

        // The next offer is asked after the read: this seller's other listing is hidden too.
        Assert.Equal("""{"nextOffer":null}""", Details(answer)!.ToJsonString());
        Assert.Equal("LISTING_NOT_AVAILABLE", answer.Refusal?.Code);
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(next.Id)).Status);
        Assert.NotNull((await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id)).InventoryPrivateSince);
    }

    /// <summary>Criterion 4 at the source: Steam does not answer for the seller, but does for the buyer.</summary>
    [Fact]
    public async Task Steam_Failing_For_The_Seller_Only_Does_Not_Stop_The_Order()
    {
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Response(503, "{\"visibility\":\"UNAVAILABLE\"}"));
        await using var services = Wire();
        Placed(await BuyAsync(services));
    }

    [Fact]
    public async Task Steam_Failing_For_The_Buyer_Opens_No_Order()
    {
        _steam.TradeCheck = _ => Task.FromResult(FakeSteamService.Unreadable(1));
        await using var services = Wire();
        Assert.Equal("STEAM_UNAVAILABLE", (await BuyAsync(services)).Refusal?.Code);
        Assert.Equal(0, await CountAsync<MarketplaceOrder>());
    }

    // ---------------- failed attempts, counted for real (criterion 5) ----------------

    [Fact]
    public async Task Ten_Failed_Attempts_Close_The_Door_For_An_Hour_And_Busy_Ones_Do_Not_Count()
    {
        await using var services = Wire();
        await ChangeBuyerAsync(u => u.SteamTradeUrl = null);
        for (var i = 0; i < 9; i++) Assert.Equal("BUYER_TRADE_URL_MISSING", (await BuyAsync(services)).Refusal?.Code);
        await ChangeBuyerAsync(u => u.SteamTradeUrl = BuyerTradeUrl);
        _steam.Refusal = FakeSteamService.Busy(17);
        for (var i = 0; i < 3; i++)
        {
            var busy = await BuyAsync(services);
            Assert.Equal(("MARKET_BUSY", 17), (busy.Refusal?.Code, busy.Refusal?.RetryAfterSeconds));
        }
        _steam.Refusal = null;
        Assert.Equal("ORDER_TOTAL_CHANGED", (await BuyAsync(services, Purchase(total: "1.00"))).Refusal?.Code);

        // The tenth fails under the lock: the database rolls back, the count does not.
        _steam.Inventory = async () =>
        {
            await ChangeBuyerAsync(u => u.SteamTradeUrl = null);
            return FakeSteamService.Items(Asset);
        };
        Assert.Equal("BUYER_TRADE_URL_MISSING", (await BuyAsync(services)).Refusal?.Code);
        await ChangeBuyerAsync(u => u.SteamTradeUrl = BuyerTradeUrl);
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items(Asset));

        var blocked = await BuyAsync(services);
        Assert.Equal(("BUY_ATTEMPT_LIMIT_REACHED", 3600), (blocked.Refusal?.Code, blocked.Refusal?.RetryAfterSeconds));
        Clock.Advance(TimeSpan.FromHours(1));
        Placed(await BuyAsync(services));
    }

    /// <summary>07 §13.1: six reads in ten minutes for one person, and that is no failed attempt.</summary>
    [Fact]
    public async Task Too_Many_Reads_Are_Told_As_Such()
    {
        // Not clean and not restricted: every try reads again.
        _steam.TradeCheck = _ => Task.FromResult(FakeSteamService.Unreadable(0));
        await using var services = Wire();
        OrderAnswer<MarketOrderDto> answer;
        var tries = 0;
        do answer = await BuyAsync(services);
        while (++tries < 12 && answer.Refusal!.Code == "STEAM_UNAVAILABLE");

        Assert.Equal("RATE_LIMIT_EXCEEDED", answer.Refusal!.Code);
        Assert.InRange(answer.Refusal.RetryAfterSeconds, 1, 600);
        Assert.Equal(0, await redis.Connection.GetDatabase().SortedSetLengthAsync($"skinora:market:failed-buy:{Buyer.Id}"));
    }

    // ---------------- without Redis ----------------

    [Fact]
    public async Task Without_Redis_An_Order_Is_Placed_Once_All_The_Same()
    {
        await using var nothing = RedisServer.ConnectToNothing();
        await using var services = Wire(nothing);
        var request = Purchase();

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => BuyAsync(services, request)));

        var order = await AssertOneOrderAsync();
        Assert.Single(answers, a => a.IsNew);
        // Nothing keeps the copies from Steam now. One that joins a running trade check has no
        // sample of its own (05 §12.9): "busy", and sent again it finds the order.
        Assert.All(answers, a => Assert.True(
            a.Value?.OrderId == order.Id || a.Refusal is { Code: "MARKET_BUSY", RetryAfterSeconds: > 0 }, $"{a}"));
        Assert.Equal(order.Id, (await BuyAsync(services, request)).Value?.OrderId);
        Assert.NotNull((await CheckoutAsync(services, (await SaveAsync(
            OfferOf((await SaveSellerAsync(1)).Id, "555"))).Id)).Value);
    }

    // ---------------- the scan's refresh against "Buy" (T186) ----------------

    /// <summary>
    /// The refresh holds the seller's lock: a purchase that passed its first look waits,
    /// and then finds the listing closed.
    /// </summary>
    [Fact]
    public async Task A_Purchase_Waits_For_A_Running_Refresh()
    {
        await using var buying = Buying();
        var (buy, letGo) = await StartBuyingAsync(buying);
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items("999"));
        await using var services = Wire(interceptors: new BeforeSql("[Status] = N'CLOSED'", () =>
        {
            letGo.TrySetResult();
            return GiveWayToAsync(buy);
        }, times: 1));

        await ScanAsync(services);

        Assert.Equal("LISTING_NOT_AVAILABLE", (await buy).Refusal?.Code);
        Assert.Equal(MarketplaceListingCloseReason.ITEM_NOT_FOUND, (await ReadListingAsync(Offer.Id)).CloseReason);
        Assert.Equal(0, await CountAsync<MarketplaceOrder>());
    }

    [Fact]
    public async Task A_Refresh_That_Meets_A_Running_Purchase_Leaves_The_Listing_Reserved()
    {
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items("999"));
        await using var services = Wire();
        Task? refresh = null;

        Placed(await BuyWithTheLockHeldAsync(() =>
        {
            refresh = Task.Run(() => ScanAsync(services));
            return GiveWayToAsync(refresh);
        }));
        await refresh!;

        await AssertOneOrderAsync();
    }

    private async Task ScanAsync(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var read = await scope.ServiceProvider.GetRequiredService<IMarketplaceSteamReads>().ReadForScanAsync(Seller.Id, default);
        Assert.Equal(SellerInventoryStatus.Read, read.Value.Status);
    }
}
