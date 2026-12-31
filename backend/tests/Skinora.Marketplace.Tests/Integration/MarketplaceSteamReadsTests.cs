using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Infrastructure.SteamReads;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Steam;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Steam;
using StackExchange.Redis;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T186 — the marketplace's Steam reads (05 §12.9), with the real client, Redis
/// protocol and SQL Server; only the Steam service is a stand-in.
/// </summary>
public class MarketplaceSteamReadsTests(RedisServer redis) : TwoChannelTestBase, IClassFixture<RedisServer>
{
    public enum Use
    {
        Selling,
        Purchase,
        Approval,
        Scan,
    }

    private readonly FakeSteamService _steam = new();
    private readonly RecordingObserver _observer = new();

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        await MarketplaceSeed.OpenAsync(context);
    }

    private ServiceProvider Wire(
        IConnectionMultiplexer? connection = null, params IInterceptor[] interceptors) => Services(s =>
    {
        s.AddSingleton<IConnectionMultiplexer>(connection ?? redis.Connection);
        s.AddSingleton<IMarketplaceReadMemory>(sp => new RedisMarketplaceReadMemory(
            sp.GetRequiredService<IConnectionMultiplexer>(), Clock, NullLogger<RedisMarketplaceReadMemory>.Instance)
        {
            Patience = RedisServer.Patience,
        });
        s.AddScoped<IReservedSteamReads>(_ => _steam.Client());
        s.AddSingleton<IMarketplaceSteamReadObserver>(_observer);
    }, interceptors);

    // ---------------- no place, no request (criterion 1) ----------------

    [Theory]
    [InlineData(Use.Selling, "publish")]
    [InlineData(Use.Purchase, "buy")]
    [InlineData(Use.Approval, "approve")]
    [InlineData(Use.Scan, "scan")]
    public async Task Without_A_Place_The_Answer_Is_Busy_And_Steam_Is_Not_Asked(Use use, string operation)
    {
        await using var services = Wire();
        _steam.Refusal = FakeSteamService.Busy(17);

        // More tries than one person may read: a refused one does not count.
        for (var i = 0; i < 8; i++)
            Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.Busy, 17), (await RunAsync(services, use)).Refusal);

        Assert.Equal((8, 0, 0), (_steam.Reservations.Count, _steam.InventoryReads, _steam.SamplesRead));
        Assert.Equal(Enumerable.Repeat((operation, "busy"), 8), _observer.Seen);

        _steam.Refusal = null;
        Assert.Null((await RunAsync(services, use)).Refusal);
    }

    [Theory]
    [InlineData(Use.Selling, "MARKET_PUBLISH", 0, null)]
    [InlineData(Use.Purchase, "MARKET_BUY", 3, 4)]
    [InlineData(Use.Approval, "MARKET_APPROVE", 3, null)]
    [InlineData(Use.Scan, "MARKET_BACKGROUND", 0, null)]
    public async Task The_Reservation_Names_Its_Class_And_The_Limits(
        Use use, string queueClass, int samples, int? maxReads)
    {
        await using (var db = CreateContext())
            await MarketplaceSeed.SetAsync(db, "marketplace.steam_inventory_reads_per_minute", "6");
        await using var services = Wire();

        await RunAsync(services, use);

        var asked = Assert.Single(_steam.Reservations);
        Assert.Equal(queueClass, asked["queueClass"]!.GetValue<string>());
        Assert.Equal(Seller.SteamId, asked["inventory"]!.GetValue<string>());
        Assert.Equal(samples > 0 ? Buyer.SteamId : null, asked["tradeCheck"]?.GetValue<string>());
        Assert.Equal((samples, 6),
            (asked["tradeSamples"]!.GetValue<int>(), asked["marketLimitPerMinute"]!.GetValue<int>()));
        Assert.Equal((samples > 0, maxReads),
            (asked["acceptKnownClean"]!.GetValue<bool>(), asked["maxReads"]?.GetValue<int>()));
    }

    // ---------------- closed marketplace (O5), no lock while reading ----------------

    [Theory]
    [InlineData(Use.Selling)]
    [InlineData(Use.Purchase)]
    [InlineData(Use.Approval)]
    [InlineData(Use.Scan)]
    public async Task A_Closed_Marketplace_Reads_Nothing(Use use)
    {
        await using var services = Wire();
        await RunAsync(services, Use.Selling); // leaves a stored read
        await using (var db = CreateContext()) await MarketplaceSeed.OpenAsync(db, open: false);
        _steam.Reservations.Clear();

        var read = await RunAsync(services, use);

        Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.Closed, 0), read.Refusal);
        Assert.Empty(_steam.Reservations);
    }

    [Fact]
    public async Task Reading_Inside_A_Database_Transaction_Is_Refused()
    {
        await using var services = Wire();
        await using var scope = services.CreateAsyncScope();
        await using var transaction = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .Database.BeginTransactionAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IMarketplaceSteamReads>()
                .ReadForPurchaseAsync(Buyer.Id, Seller.Id, default));
        Assert.Empty(_steam.Reservations);
    }

    // ---------------- the stored read (criterion 4) ----------------

    [Fact]
    public async Task Publishing_Uses_The_Last_Read_For_Five_Minutes_Every_Other_Use_Asks_Steam()
    {
        await using var services = Wire();
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items(Asset));

        var first = await SellAsync(services);
        Clock.Advance(TimeSpan.FromMinutes(5));
        var second = await SellAsync(services);

        Assert.Equal(1, _steam.InventoryReads);
        Assert.Equal(first.Value.ReadAt, second.Value.ReadAt);
        Assert.Equal(Asset, second.Value.Find(Asset).Item?.AssetId);

        await RunAsync(services, Use.Purchase);
        Assert.Equal(2, _steam.InventoryReads);
        await RunAsync(services, Use.Approval);
        Assert.Equal(3, _steam.InventoryReads);
        await RunAsync(services, Use.Scan);
        Assert.Equal(4, _steam.InventoryReads);
        await SellAsync(services, fresh: true);
        Assert.Equal(5, _steam.InventoryReads);

        Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await SellAsync(services);
        Assert.Equal(6, _steam.InventoryReads);
    }

    // ---------------- the personal limit (criterion 2) ----------------

    [Fact]
    public async Task A_Seller_Starts_Three_Reads_In_Ten_Minutes_And_Approvals_Do_Not_Count()
    {
        await using var services = Wire();
        for (var i = 0; i < 8; i++) Assert.Null((await RunAsync(services, Use.Approval)).Refusal);
        for (var i = 0; i < 3; i++) Assert.Null((await SellAsync(services, fresh: true)).Refusal);
        var reads = _steam.InventoryReads;

        var fourth = await SellAsync(services, fresh: true);

        Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.LimitReached, 600), fourth.Refusal);
        Assert.Equal(reads, _steam.InventoryReads);
        // The stored read costs nothing, and approval stays open.
        Assert.Null((await SellAsync(services)).Refusal);
        Assert.Null((await RunAsync(services, Use.Approval)).Refusal);
        Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Null((await SellAsync(services, fresh: true)).Refusal);
    }

    [Fact]
    public async Task Purchases_At_The_Same_Moment_Cannot_Pass_The_Personal_Limit()
    {
        await using var services = Wire();
        await RunAsync(services, Use.Approval); // the buyer is known to be clear
        var before = _steam.InventoryReads;

        var tries = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => BuyReadAsync(services)));

        Assert.Equal(6, tries.Count(t => t.Refusal is null));
        Assert.All(tries.Where(t => t.Refusal is not null),
            t => Assert.Equal(MarketReadRefusalReason.LimitReached, t.Refusal!.Reason));
        Assert.Equal(6, _steam.InventoryReads - before);
    }

    [Fact]
    public async Task A_Purchase_Counts_Each_Sample_And_Only_What_Was_Granted()
    {
        await using var services = Wire();
        _steam.Grant = (_, _) => (false, 2);
        await BuyReadAsync(services); // 2 samples: 2 of 6
        _steam.Grant = (inventory, samples) => (inventory, samples);
        await BuyReadAsync(services); // 1 sample and the inventory: 4 of 6
        await BuyReadAsync(services); // the inventory: 5
        await BuyReadAsync(services); // 6

        Assert.Equal(MarketReadRefusalReason.LimitReached, (await BuyReadAsync(services)).Refusal!.Reason);
        Assert.Equal((3, 3), (_steam.SamplesRead, _steam.InventoryReads));
    }

    /// <summary>07 §13.1: six reads, whichever they are; the seventh is refused.</summary>
    [Fact]
    public async Task A_Buyer_The_Steam_Service_Knows_Makes_Six_Purchase_Reads()
    {
        await using var services = Wire();
        _steam.CleanForSeconds = 50_000;

        for (var i = 0; i < 6; i++)
        {
            var read = await BuyReadAsync(services);
            Assert.Null(read.Refusal);
            Assert.Equal(SellerInventoryStatus.Read, read.Value.Inventory.Status);
        }

        Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.LimitReached, 600), (await BuyReadAsync(services)).Refusal);
        Assert.Equal((6, 0), (_steam.InventoryReads, _steam.SamplesRead));
    }

    [Fact]
    public async Task After_Three_Refreshes_A_New_Buyer_Still_Has_Three_Reads()
    {
        await using var services = Wire();
        for (var i = 0; i < 3; i++) Assert.Null((await SellAsync(services, fresh: true, Buyer.Id)).Refusal);

        // The fourth to sixth read are the samples; none is left for the inventory.
        var first = await BuyReadAsync(services);

        Assert.Equal(SteamAccountLimitedProbeResult.Clear, first.Value.BuyerTrade);
        Assert.Equal(SellerInventoryStatus.Unavailable, first.Value.Inventory.Status);
        Assert.Equal((3, 3), (_steam.InventoryReads, _steam.SamplesRead));
        Assert.Equal(MarketReadRefusalReason.LimitReached, (await BuyReadAsync(services)).Refusal!.Reason);
        Assert.Equal((3, 3), (_steam.InventoryReads, _steam.SamplesRead));
    }

    [Fact]
    public async Task Fewer_Reads_Left_Than_Samples_Missing_Uses_Them_And_Names_The_Personal_Limit()
    {
        await using var services = Wire();
        for (var i = 0; i < 3; i++) await SellAsync(services, fresh: true, Buyer.Id);
        _steam.Grant = (_, samples) => (false, Math.Min(samples, 1));
        await BuyReadAsync(services); // the fourth read: one sample
        await BuyReadAsync(services); // the fifth
        Clock.Advance(TimeSpan.FromMinutes(1));
        _steam.CleanForSeconds = 50_000;
        _steam.Grant = (inventory, samples) => (inventory, samples);
        Assert.Null((await BuyReadAsync(services)).Refusal); // the sixth: the inventory
        _steam.CleanForSeconds = null;

        // Nine minutes until the first five are ten minutes old.
        Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.LimitReached, 540), (await BuyReadAsync(services)).Refusal);
        Assert.Equal((4, 2), (_steam.InventoryReads, _steam.SamplesRead));
    }

    [Fact]
    public async Task When_The_Personal_Limit_Cuts_A_Check_Short_The_Answer_Says_So()
    {
        await using var services = Wire();
        _steam.CleanForSeconds = 50_000;
        for (var i = 0; i < 5; i++) await BuyReadAsync(services);
        _steam.CleanForSeconds = null;

        // One read is left: one sample, which is kept.
        Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.LimitReached, 600), (await BuyReadAsync(services)).Refusal);
        Assert.Equal((5, 1), (_steam.InventoryReads, _steam.SamplesRead));
        Assert.Null((await RunAsync(services, Use.Approval)).Refusal);
        Assert.Equal(2, SamplesAsked()[^1]);
    }

    /// <summary>The buyer's profile cannot be read: the check stops at its first sample, the other two never go out.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Check_That_Stops_At_Its_First_Sample_Counts_Only_That_One(bool blocked)
    {
        await using var services = Wire();
        var asked = 0;
        _steam.Grant = (_, samples) => (false, samples);
        _steam.TradeCheck = _ =>
        {
            asked++;
            return Task.FromResult(blocked ? FakeSteamService.Blocked(240) : FakeSteamService.Unreadable(0));
        };

        for (var i = 0; i < 6; i++)
            Assert.Equal(SteamAccountLimitedProbeResult.Unavailable, (await BuyReadAsync(services)).Value.BuyerTrade);

        Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.LimitReached, 600), (await BuyReadAsync(services)).Refusal);
        Assert.Equal(6, asked);
    }

    /// <summary>The samples before the failure and the failed one stay counted; an answer that does not say how many, counts all.</summary>
    [Theory]
    [InlineData(0, false, 5)]
    [InlineData(1, false, 4)]
    [InlineData(2, false, 3)]
    [InlineData(0, true, 4)]
    [InlineData(null, false, 3)]
    public async Task After_A_Failed_Check_The_Buyer_Has_The_Reads_That_Never_Went_Out(
        int? samplesBefore, bool inventory, int left)
    {
        await using var services = Wire();
        _steam.Grant = (_, samples) => (inventory, samples);
        _steam.TradeCheck = _ =>
        {
            var answer = FakeSteamService.Unreadable(samplesBefore ?? 0);
            if (samplesBefore is null) answer.Body.Remove("samples");
            return Task.FromResult(answer);
        };
        await BuyReadAsync(services);

        // From here on every purchase is one read.
        _steam.Grant = (place, samples) => (place, samples);
        _steam.CleanForSeconds = 50_000;
        for (var i = 0; i < left; i++) Assert.Null((await BuyReadAsync(services)).Refusal);
        Assert.Equal(MarketReadRefusalReason.LimitReached, (await BuyReadAsync(services)).Refusal?.Reason);
    }

    // ---------------- a request that is cancelled ----------------

    [Theory]
    [InlineData(Use.Purchase, 6)]
    [InlineData(Use.Selling, 3)]
    public async Task Cancelled_Before_A_Read_Starts_Nothing_Is_Counted(Use use, int allowed)
    {
        await using var services = Wire();
        _steam.CleanForSeconds = 50_000;
        for (var i = 0; i < 4; i++)
        {
            using var gone = new CancellationTokenSource();
            _steam.Reserving = () =>
            {
                gone.Cancel();
                return Task.Delay(Timeout.Infinite);
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadAsync(services, use, gone.Token));
        }
        _steam.Reserving = null;

        for (var i = 0; i < allowed; i++) Assert.Null(await ReadAsync(services, use, default));
        Assert.Equal(MarketReadRefusalReason.LimitReached, (await ReadAsync(services, use, default))!.Reason);
    }

    /// <summary>The read has gone out: Steam may have been asked, so it stays counted.</summary>
    [Theory]
    [InlineData(Use.Purchase, 6)]
    [InlineData(Use.Selling, 3)]
    public async Task Cancelled_After_A_Read_Has_Started_It_Stays_Counted(Use use, int allowed)
    {
        await using var services = Wire();
        _steam.CleanForSeconds = 50_000;
        for (var i = 0; i < allowed; i++)
        {
            using var gone = new CancellationTokenSource();
            _steam.Inventory = () =>
            {
                gone.Cancel();
                return new TaskCompletionSource<HttpResponseMessage>().Task;
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadAsync(services, use, gone.Token));
        }

        Assert.Equal(MarketReadRefusalReason.LimitReached, (await ReadAsync(services, use, default))!.Reason);
        Assert.Equal(allowed, _steam.InventoryReads);
    }

    private async Task<MarketReadRefusal?> ReadAsync(ServiceProvider services, Use use, CancellationToken token)
    {
        await using var scope = services.CreateAsyncScope();
        var reads = scope.ServiceProvider.GetRequiredService<IMarketplaceSteamReads>();
        return use == Use.Purchase
            ? (await reads.ReadForPurchaseAsync(Buyer.Id, Seller.Id, token)).Refusal
            : (await reads.ReadForSellingAsync(Seller.Id, fresh: true, token)).Refusal;
    }

    // ---------------- trade samples (criterion 3) ----------------

    [Fact]
    public async Task A_Half_Finished_Check_Asks_Only_For_The_Missing_Samples()
    {
        await using var services = Wire();
        _steam.Grant = (_, _) => (false, 2);

        var first = await BuyReadAsync(services);
        Assert.Equal(MarketReadRefusalReason.Busy, first.Refusal!.Reason);
        Assert.InRange(first.Refusal.RetryAfterSeconds, 1, 60);

        _steam.Grant = (inventory, samples) => (inventory, samples);
        var second = await BuyReadAsync(services);

        Assert.Equal(SteamAccountLimitedProbeResult.Clear, second.Value.BuyerTrade);
        Assert.Equal([3, 1], SamplesAsked());
        // Known for a day now: neither purchase nor approval samples again.
        await BuyReadAsync(services);
        await RunAsync(services, Use.Approval);
        Assert.Equal([3, 1, 0, 0], SamplesAsked());
        Assert.Equal(3, _steam.SamplesRead);
    }

    [Fact]
    public async Task Samples_Older_Than_Ten_Minutes_Are_Asked_Again()
    {
        await using var services = Wire();
        _steam.Grant = (_, _) => (false, 2);
        await BuyReadAsync(services);

        Clock.Advance(TimeSpan.FromMinutes(10));
        await BuyReadAsync(services);

        Assert.Equal([3, 3], SamplesAsked());
    }

    [Fact]
    public async Task Two_Checks_Of_One_Buyer_At_The_Same_Moment_Count_Each_Sample_Once()
    {
        await using var services = Wire();
        var arrived = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _steam.Grant = (_, _) => (false, 2);
        _steam.TradeCheck = async samples =>
        {
            arrived.TrySetResult();
            await release.Task;
            return FakeSteamService.Clean(samples);
        };

        var first = BuyReadAsync(services);
        await arrived.Task;
        var second = BuyReadAsync(services);
        await WaitForAsync(() => _steam.Reservations.Count == 2);
        await Task.Delay(200); // the second is waiting for the first's answer
        release.SetResult();
        var both = await Task.WhenAll(first, second);

        // Two samples were read. Counted twice they would be four, and "clear".
        Assert.All(both, r => Assert.Equal(MarketReadRefusalReason.Busy, r.Refusal!.Reason));
        Assert.Equal(2, _steam.SamplesRead);
        _steam.Grant = (inventory, samples) => (inventory, samples);
        _steam.TradeCheck = samples => Task.FromResult(FakeSteamService.Clean(samples));
        Assert.Equal(SteamAccountLimitedProbeResult.Clear, (await BuyReadAsync(services)).Value.BuyerTrade);
        Assert.Equal([3, 3, 1], SamplesAsked());
    }

    [Fact]
    public async Task A_Joined_Check_Of_Three_Samples_Is_Settled_By_The_Request_That_Read_Them()
    {
        await using var services = Wire();
        var arrived = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _steam.TradeCheck = async samples =>
        {
            arrived.TrySetResult();
            await release.Task;
            return FakeSteamService.Clean(samples);
        };

        var first = BuyReadAsync(services);
        await arrived.Task;
        var second = RunAsync(services, Use.Approval);
        await WaitForAsync(() => _steam.Reservations.Count == 2);
        await Task.Delay(200);
        release.SetResult();

        Assert.Equal(SteamAccountLimitedProbeResult.Clear, (await first).Value.BuyerTrade);
        // The joined one may see the stored samples already or be told to come back at once.
        if ((await second).Refusal is { } refusal)
            Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.Busy, 5), refusal);
        Assert.Equal(3, _steam.SamplesRead);
        Assert.Null((await RunAsync(services, Use.Approval)).Refusal);
        Assert.Equal(3, _steam.SamplesRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Samples_Read_Before_A_Failure_Are_Kept_And_The_Buyer_Is_Not_Clear(bool blocked)
    {
        await using var services = Wire();
        _steam.TradeCheck = _ =>
        {
            var answer = blocked ? FakeSteamService.Blocked(240) : FakeSteamService.Unreadable(0);
            answer.Body["samples"] = 2;
            return Task.FromResult(answer);
        };

        Assert.Equal(SteamAccountLimitedProbeResult.Unavailable, (await BuyReadAsync(services)).Value.BuyerTrade);

        _steam.TradeCheck = samples => Task.FromResult(FakeSteamService.Clean(samples));
        Assert.Equal(SteamAccountLimitedProbeResult.Clear, (await BuyReadAsync(services)).Value.BuyerTrade);
        Assert.Equal([3, 1], SamplesAsked());
    }

    [Fact]
    public async Task A_Restricted_Buyer_Is_Remembered_For_Ten_Minutes()
    {
        await using var services = Wire();
        _steam.TradeCheck = _ => Task.FromResult(FakeSteamService.Restricted());
        Assert.Equal(SteamAccountLimitedProbeResult.Limited, (await BuyReadAsync(services)).Value.BuyerTrade);

        Assert.Equal(SteamAccountLimitedProbeResult.Limited, (await BuyReadAsync(services)).Value.BuyerTrade);
        Assert.Equal(SteamAccountLimitedProbeResult.Limited,
            (await OrderReadAsync(services, Use.Approval)).Value.BuyerTrade);
        Assert.Single(_steam.Reservations);
    }

    /// <summary>The record was written after the places were taken: the samples come back unread.</summary>
    [Fact]
    public async Task What_The_Steam_Service_Learns_Meanwhile_Is_Enough_But_Not_Stored_Again()
    {
        await using var services = Wire();
        _steam.TradeCheck = _ => Task.FromResult(FakeSteamService.KnownClean());

        // Had the samples counted, the second purchase would be over the limit.
        for (var i = 0; i < 6; i++)
            Assert.Equal(SteamAccountLimitedProbeResult.Clear, (await BuyReadAsync(services)).Value.BuyerTrade);

        // Storing it would start its 24 hours again; so it is asked each time.
        Assert.Equal([3, 3, 3, 3, 3, 3], SamplesAsked());
    }

    // ---------------- a buyer the Steam service knows (its 24-hour record) ----------------

    /// <summary>⚠ PARA — an approval that is always "busy" loses the order.</summary>
    [Theory]
    [InlineData(Use.Purchase)]
    [InlineData(Use.Approval)]
    public async Task A_Buyer_The_Steam_Service_Knows_Needs_One_Place_And_The_Inventory_Is_Read(Use use)
    {
        await using var services = Wire();
        _steam.CleanForSeconds = 50_000;
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items(Asset));
        _steam.Grant = (inventory, samples) => (inventory && samples == 0, samples); // one place is free

        var read = await OrderReadAsync(services, use);

        Assert.Null(read.Refusal);
        Assert.Equal(SteamAccountLimitedProbeResult.Clear, read.Value.BuyerTrade);
        Assert.Equal(Asset, read.Value.Inventory.Find(Asset).Item?.AssetId);
        Assert.Equal((1, 0), (_steam.InventoryReads, _steam.SamplesRead));

        // Not stored here: that would start its 24 hours again.
        _steam.CleanForSeconds = null;
        _steam.Reservations.Clear();
        await OrderReadAsync(services, use);
        Assert.Equal([3], SamplesAsked());
    }

    [Fact]
    public async Task Known_To_The_Steam_Service_Without_A_Place_A_Purchase_Goes_On_And_An_Approval_Does_Not()
    {
        await using var services = Wire();
        _steam.CleanForSeconds = 50_000;
        _steam.Refusal = FakeSteamService.Busy(9);

        var purchase = await BuyReadAsync(services);

        Assert.Null(purchase.Refusal);
        Assert.Equal(SteamAccountLimitedProbeResult.Clear, purchase.Value.BuyerTrade);
        Assert.Equal(SellerInventoryStatus.Unavailable, purchase.Value.Inventory.Status);
        Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.Busy, 9),
            (await OrderReadAsync(services, Use.Approval)).Refusal);

        _steam.Refusal = FakeSteamService.Blocked(180);
        Assert.Equal((SteamAccountLimitedProbeResult.Clear, 180),
            ((await BuyReadAsync(services)).Value.BuyerTrade, (await BuyReadAsync(services)).Value.Inventory.BlockedForSeconds));
    }

    /// <summary>⚠ PARA — "clean" holds only as long as the record does.</summary>
    [Theory]
    [InlineData(Use.Purchase)]
    [InlineData(Use.Approval)]
    public async Task A_Record_That_Ends_Before_It_Is_Used_Does_Not_Count(Use use)
    {
        await using var services = Wire();
        _steam.CleanForSeconds = 3;
        _steam.Inventory = () =>
        {
            Clock.Advance(TimeSpan.FromSeconds(3));
            return Task.FromResult(FakeSteamService.Items(Asset));
        };

        Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.Busy, 5), (await OrderReadAsync(services, use)).Refusal);

        // The next try reads the samples.
        _steam.CleanForSeconds = null;
        Assert.Equal(SteamAccountLimitedProbeResult.Clear, (await OrderReadAsync(services, use)).Value.BuyerTrade);
        Assert.Equal(3, _steam.SamplesRead);
    }

    /// <summary>⚠ PARA — places without samples and without a record prove nothing.</summary>
    [Theory]
    [InlineData(Use.Purchase)]
    [InlineData(Use.Approval)]
    public async Task An_Inventory_Place_Alone_Does_Not_Make_The_Buyer_Clear(Use use)
    {
        await using var services = Wire();
        _steam.Grant = (_, _) => (true, 0);

        Assert.Equal(MarketReadRefusalReason.Busy, (await OrderReadAsync(services, use)).Refusal?.Reason);
    }

    [Fact]
    public async Task Places_Held_For_Samples_Nobody_Reads_Are_Back_In_Twenty_Seconds()
    {
        await using var services = Wire();
        _steam.Grant = (_, samples) => (false, samples);
        _steam.TradeCheck = _ => Task.FromResult(FakeSteamService.KnownClean());
        Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.Busy, 20),
            (await OrderReadAsync(services, Use.Approval)).Refusal);

        // Samples that were read stay in the queue's window for a minute.
        _steam.TradeCheck = samples => Task.FromResult(FakeSteamService.Clean(samples));
        Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.Busy, 60),
            (await OrderReadAsync(services, Use.Approval)).Refusal);
    }

    // ---------------- a part of the places ----------------

    [Fact]
    public async Task Without_A_Place_For_The_Inventory_A_Purchase_Goes_On_And_An_Approval_Does_Not()
    {
        await using var services = Wire();
        _steam.Grant = (_, samples) => (false, samples);

        var approval = await OrderReadAsync(services, Use.Approval);
        Assert.Equal(MarketReadRefusalReason.Busy, approval.Refusal!.Reason);

        // The approval's samples are kept, so now only the inventory is missing.
        _steam.Refusal = FakeSteamService.Busy(9);
        var purchase = await BuyReadAsync(services);
        Assert.Equal(SteamAccountLimitedProbeResult.Clear, purchase.Value.BuyerTrade);
        Assert.Equal(SellerInventoryStatus.Unavailable, purchase.Value.Inventory.Status);
        Assert.Equal(InventoryLookupResult.Unavailable, purchase.Value.Inventory.Find(Asset));
        Assert.Equal(new MarketReadRefusal(MarketReadRefusalReason.Busy, 9),
            (await OrderReadAsync(services, Use.Approval)).Refusal);
        Assert.Equal(0, _steam.InventoryReads);
    }

    [Theory]
    [InlineData(Use.Selling)]
    [InlineData(Use.Purchase)]
    [InlineData(Use.Approval)]
    [InlineData(Use.Scan)]
    public async Task While_Steam_Blocks_Nothing_Is_Known_And_The_Wait_Is_Reported(Use use)
    {
        await using var services = Wire();
        _steam.Refusal = FakeSteamService.Blocked(180);

        var read = await RunAsync(services, use);

        Assert.Null(read.Refusal);
        Assert.Equal((SellerInventoryStatus.Unavailable, 180), (read.Inventory!.Status, read.Inventory.BlockedForSeconds));
        if (read.BuyerTrade is not null) Assert.Equal(SteamAccountLimitedProbeResult.Unavailable, read.BuyerTrade);
    }

    // ---------------- one read refreshes all listings (criterion 5) ----------------

    [Theory]
    [InlineData(Use.Selling)]
    [InlineData(Use.Purchase)]
    [InlineData(Use.Approval)]
    [InlineData(Use.Scan)]
    public async Task A_Missing_Item_Closes_Its_Listing_Whoever_Reads(Use use)
    {
        await using var services = Wire();
        var present = await SaveAsync(Listing("100"));
        var sold = await SaveAsync(Listing("200"));
        var inReview = await SaveAsync(Listing("300", MarketplaceListingStatus.IN_REVIEW));
        var review = await SaveAsync(Review(inReview.Id));
        var presentInReview = await SaveAsync(Listing("400", MarketplaceListingStatus.IN_REVIEW));
        var presentReview = await SaveAsync(Review(presentInReview.Id));
        var (reserved, _) = await SaveReservedAsync(asset: "500");
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items("100", "400"));

        await RunAsync(services, use);

        foreach (var id in new[] { sold.Id, inReview.Id })
        {
            var closed = await ReadListingAsync(id);
            Assert.Equal((MarketplaceListingStatus.CLOSED, MarketplaceListingCloseReason.ITEM_NOT_FOUND),
                (closed.Status, closed.CloseReason));
        }
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(present.Id)).Status);
        Assert.Equal(MarketplaceListingStatus.IN_REVIEW, (await ReadListingAsync(presentInReview.Id)).Status);
        // Its item may already be with the buyer.
        Assert.Equal(MarketplaceListingStatus.RESERVED, (await ReadListingAsync(reserved.Id)).Status);
        Assert.NotEqual(MarketplaceReviewStatus.PENDING,
            (await ReadAsync<MarketplaceReview>(r => r.Id == review.Id)).Status);
        Assert.Equal(MarketplaceReviewStatus.PENDING,
            (await ReadAsync<MarketplaceReview>(r => r.Id == presentReview.Id)).Status);
        var account = await AccountAsync();
        Assert.Equal(Now, account.InventoryReadAt);
        Assert.Null(account.InventoryPrivateSince);
    }

    /// <summary>
    /// ⚠ PARA — Steam states more items than it sends (measured: 267 of 269). An item
    /// in the list is there; about one that is not in it nothing is known.
    /// </summary>
    [Theory]
    [InlineData(Use.Selling)]
    [InlineData(Use.Purchase)]
    [InlineData(Use.Approval)]
    [InlineData(Use.Scan)]
    public async Task A_List_That_Is_Not_Complete_Shows_What_Is_There_And_Closes_Nothing(Use use)
    {
        await using var services = Wire();
        var seen = await SaveAsync(Listing("100"));
        var unseen = await SaveAsync(Listing("200"));
        var inReview = await SaveAsync(Listing("300", MarketplaceListingStatus.IN_REVIEW));
        var review = await SaveAsync(Review(inReview.Id));
        _steam.Inventory = () => Task.FromResult(FakeSteamService.NotComplete("100"));

        var read = await RunAsync(services, use);

        Assert.Null(read.Refusal);
        Assert.Equal(SellerInventoryStatus.Read, read.Inventory!.Status);
        Assert.Equal("100", read.Inventory.Find("100").Item?.AssetId);
        Assert.Equal(InventoryLookupResult.Unavailable, read.Inventory.Find("200"));
        foreach (var id in new[] { seen.Id, unseen.Id })
            Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(id)).Status);
        Assert.Equal(MarketplaceListingStatus.IN_REVIEW, (await ReadListingAsync(inReview.Id)).Status);
        Assert.Equal(MarketplaceReviewStatus.PENDING,
            (await ReadAsync<MarketplaceReview>(r => r.Id == review.Id)).Status);
        // The scan goes on to the next seller.
        var account = await AccountAsync();
        Assert.Equal((Now, null), (account.InventoryReadAt, account.InventoryPrivateSince));

        // A complete list settles it.
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items("100"));
        Clock.Advance(TimeSpan.FromSeconds(1));
        await RunAsync(services, Use.Scan);
        Assert.Equal(MarketplaceListingStatus.CLOSED, (await ReadListingAsync(unseen.Id)).Status);
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(seen.Id)).Status);
    }

    [Fact]
    public async Task The_Stored_Read_Remembers_That_The_List_Was_Not_Complete()
    {
        await using var services = Wire();
        _steam.Inventory = () => Task.FromResult(FakeSteamService.NotComplete(Asset));
        await SellAsync(services);

        var stored = await SellAsync(services);

        Assert.Equal(1, _steam.InventoryReads);
        Assert.Equal(Asset, stored.Value.Find(Asset).Item?.AssetId);
        Assert.Equal(InventoryLookupResult.Unavailable, stored.Value.Find("gone"));
        Assert.Equal(Enumerable.Repeat(("publish", "read_not_complete"), 2), _observer.Seen);
    }

    /// <summary>A service that does not say whether the list is complete closes no listing.</summary>
    [Fact]
    public async Task A_Service_Without_The_Field_Is_Not_Taken_For_A_Complete_List()
    {
        await using var services = Wire();
        var listing = await SaveAsync(Listing("200"));

        _steam.Inventory = () => Task.FromResult(FakeSteamService.ItemsFromOldService("100"));
        var some = await RunAsync(services, Use.Purchase);
        _steam.Inventory = () => Task.FromResult(FakeSteamService.ItemsFromOldService());
        var none = await RunAsync(services, Use.Scan);

        Assert.Equal("100", some.Inventory!.Find("100").Item?.AssetId);
        Assert.Equal(InventoryLookupResult.Unavailable, some.Inventory.Find("200"));
        Assert.Equal(SellerInventoryStatus.Unavailable, none.Inventory!.Status);
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(listing.Id)).Status);
    }

    [Fact]
    public async Task A_Private_Inventory_Hides_The_Listings_Closes_None_And_Starts_One_Period()
    {
        await using var services = Wire();
        var listing = await SaveAsync(Listing());
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items(Asset));
        await SellAsync(services); // leaves a stored read
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Private());

        var read = await RunAsync(services, Use.Purchase);
        var first = await AccountAsync();
        Clock.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(services, Use.Scan);
        var second = await AccountAsync();

        Assert.Equal(InventoryLookupResult.Private, read.Inventory!.Find(Asset));
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(listing.Id)).Status);
        Assert.Equal(Now, first.InventoryPrivateSince);
        Assert.NotNull(first.InventoryPrivatePeriodId);
        Assert.Equal((first.InventoryPrivateSince, first.InventoryPrivatePeriodId),
            (second.InventoryPrivateSince, second.InventoryPrivatePeriodId));

        // The earlier stored read no longer holds, and a good read does not lift the stamp.
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items(Asset));
        var reads = _steam.InventoryReads;
        Assert.Equal(SellerInventoryStatus.Read, (await SellAsync(services)).Value.Status);
        Assert.Equal(reads + 1, _steam.InventoryReads);
        Assert.Equal(first.InventoryPrivatePeriodId, (await AccountAsync()).InventoryPrivatePeriodId);
    }

    [Fact]
    public async Task A_Private_Inventory_Without_Listings_Leaves_No_Stamp()
    {
        await using var services = Wire();
        await SaveAsync(Closed());
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Private());

        await RunAsync(services, Use.Selling);

        Assert.Null((await AccountAsync()).InventoryPrivateSince);
    }

    [Fact]
    public async Task An_Account_Without_An_Inventory_Closes_And_Hides_Nothing()
    {
        await using var services = Wire();
        var listing = await SaveAsync(Listing());
        _steam.Inventory = () => Task.FromResult(FakeSteamService.NoInventory());

        var read = await RunAsync(services, Use.Purchase);

        Assert.Equal(InventoryLookupResult.NoInventory, read.Inventory!.Find(Asset));
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(listing.Id)).Status);
        Assert.Null((await AccountAsync()).InventoryPrivateSince);
    }

    public static TheoryData<string> PassingFaults =>
        ["429", "500", "502 html", "empty 200", "broken 200", "short list", "bare 404", "timeout", "no connection"];

    /// <summary>⚠ PARA — a passing fault says nothing: no listing closes or hides, whoever reads.</summary>
    [Theory]
    [MemberData(nameof(PassingFaults))]
    public async Task A_Passing_Fault_Changes_Nothing(string fault)
    {
        _steam.Inventory = fault switch
        {
            "429" => () => Task.FromResult(FakeSteamService.Response(503, FakeSteamService.Blocked(240).Body.ToJsonString())),
            "500" => () => Task.FromResult(FakeSteamService.Response(503,
                "{\"visibility\":\"UNAVAILABLE\",\"code\":\"STEAM_UNAVAILABLE\",\"error\":\"HTTP error 500\"}")),
            "502 html" => () => Task.FromResult(FakeSteamService.Response(502, "<html></html>")),
            "empty 200" => () => Task.FromResult(FakeSteamService.Response(200, "")),
            "broken 200" => () => Task.FromResult(FakeSteamService.Response(200, "{\"visibility\":\"PUBLIC\",\"items\":[")),
            "short list" => () => Task.FromResult(FakeSteamService.Response(200,
                "{\"visibility\":\"PUBLIC\",\"items\":[],\"totalCount\":3}")),
            "bare 404" => () => Task.FromResult(FakeSteamService.Response(404, "{\"error\":\"Not Found\"}")),
            "timeout" => () => Task.FromException<HttpResponseMessage>(new TaskCanceledException()),
            _ => () => Task.FromException<HttpResponseMessage>(new HttpRequestException("refused")),
        };
        await using var services = Wire();
        var listing = await SaveAsync(Listing());

        foreach (var use in Enum.GetValues<Use>())
        {
            var read = await RunAsync(services, use);
            Assert.Null(read.Refusal);
            Assert.Equal(SellerInventoryStatus.Unavailable, read.Inventory!.Status);
            Assert.Equal(InventoryLookupResult.Unavailable, read.Inventory.Find(Asset));
            Assert.Equal(InventoryLookupResult.Unavailable, read.Inventory.Find("gone"));
        }

        Assert.Equal(4, _steam.InventoryReads);
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(listing.Id)).Status);
        var account = await AccountAsync();
        Assert.Equal((null, null), (account.InventoryReadAt, account.InventoryPrivateSince));
        // Nor is it remembered: the next publish asks Steam.
        await SellAsync(services);
        Assert.Equal(5, _steam.InventoryReads);
    }

    [Fact]
    public async Task An_Older_Read_That_Arrives_Later_Changes_Nothing()
    {
        await using var services = Wire();
        var listing = await SaveAsync(Listing());
        var arrived = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _steam.Inventory = async () =>
        {
            arrived.TrySetResult();
            await release.Task;
            return FakeSteamService.Items(); // from before the item came back
        };
        var older = SellAsync(services, fresh: true);
        await arrived.Task;

        Clock.Advance(TimeSpan.FromSeconds(1));
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items(Asset));
        await RunAsync(services, Use.Scan);
        release.SetResult();
        await older;

        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(listing.Id)).Status);
        Assert.Equal(Now.AddSeconds(1), (await AccountAsync()).InventoryReadAt);
        Assert.Equal(Asset, (await SellAsync(services)).Value.Find(Asset).Item?.AssetId);
    }

    [Fact]
    public async Task Reads_Of_One_Seller_At_The_Same_Moment_All_Succeed()
    {
        await using var services = Wire();
        var listing = await SaveAsync(Listing());

        var reads = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => RunAsync(services, Use.Scan))));

        Assert.All(reads, r => Assert.Equal(SellerInventoryStatus.Read, r.Inventory!.Status));
        Assert.Equal(MarketplaceListingCloseReason.ITEM_NOT_FOUND, (await ReadListingAsync(listing.Id)).CloseReason);
    }

    /// <summary>
    /// The refresh holds the seller's lock: a purchase that starts just before it
    /// closes the listing waits, and then finds the listing closed.
    /// </summary>
    [Fact]
    public async Task A_Purchase_Waits_For_A_Running_Refresh()
    {
        var listing = await SaveAsync(Listing());
        Task<Guid?>? purchase = null;
        ServiceProvider? services = null;
        var beforeClosing = new BeforeFirstListingUpdate(() =>
        {
            purchase = Task.Run(() => BuyAsync(services!, listing.Id));
            return GiveWayToAsync(purchase);
        });
        await using var wired = services = Wire(interceptors: beforeClosing);

        await RunAsync(services, Use.Scan); // the item is not in it

        Assert.Null(await purchase!);
        Assert.Equal(MarketplaceListingCloseReason.ITEM_NOT_FOUND, (await ReadListingAsync(listing.Id)).CloseReason);
        Assert.Equal(0, await CountAsync<MarketplaceOrder>());
    }

    /// <summary>A job that closes listings by time takes no account lock; its reason must stay.</summary>
    [Fact]
    public async Task A_Listing_That_Expires_During_The_Refresh_Keeps_Its_Reason()
    {
        var listing = await SaveAsync(Listing());
        var expiredAt = Now.AddMinutes(-1);
        var beforeClosing = new BeforeFirstListingUpdate(async () =>
        {
            await using var db = CreateContext();
            await db.Set<MarketplaceListing>().Where(l => l.Id == listing.Id).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Status, MarketplaceListingStatus.CLOSED)
                .SetProperty(l => l.CloseReason, MarketplaceListingCloseReason.EXPIRED)
                .SetProperty(l => l.ClosedAt, expiredAt));
        });
        await using var services = Wire(interceptors: beforeClosing);

        await RunAsync(services, Use.Scan); // the item is not in it

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((MarketplaceListingCloseReason.EXPIRED, expiredAt), (after.CloseReason, after.ClosedAt));
    }

    [Fact]
    public async Task A_Refresh_That_Meets_A_Running_Purchase_Leaves_The_Listing_Reserved()
    {
        await using var services = Wire();
        var listing = await SaveAsync(Listing());
        Task<ReadResult>? refresh = null;

        var order = await BuyAsync(services, listing.Id, () =>
        {
            refresh = Task.Run(() => RunAsync(services, Use.Scan)); // the item is not in it
            return GiveWayToAsync(refresh);
        });
        await refresh!;

        Assert.NotNull(order);
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((MarketplaceListingStatus.RESERVED, order), (after.Status, after.ActiveOrderId));
    }

    // ---------------- without Redis (criterion 6) ----------------

    [Fact]
    public async Task Without_Redis_Every_Use_Works_Live_And_The_Order_Rules_Hold()
    {
        await using var nothing = RedisServer.ConnectToNothing();
        await using var services = Wire(nothing);
        _steam.Inventory = () => Task.FromResult(FakeSteamService.Items(Asset));
        var sold = await SaveAsync(Listing("999"));

        foreach (var use in Enum.GetValues<Use>())
        {
            var read = await RunAsync(services, use);
            Assert.Equal(Asset, read.Inventory!.Find(Asset).Item?.AssetId);
            if (read.BuyerTrade is not null) Assert.Equal(SteamAccountLimitedProbeResult.Clear, read.BuyerTrade);
        }
        Assert.Equal(MarketplaceListingCloseReason.ITEM_NOT_FOUND, (await ReadListingAsync(sold.Id)).CloseReason);

        // Two samples are still not three, however often.
        _steam.Grant = (inventory, _) => (inventory, 2);
        for (var i = 0; i < 3; i++)
            Assert.Equal(MarketReadRefusalReason.Busy, (await BuyReadAsync(services)).Refusal!.Reason);
        _steam.TradeCheck = _ => Task.FromResult(FakeSteamService.Restricted());
        Assert.Equal(SteamAccountLimitedProbeResult.Limited, (await BuyReadAsync(services)).Value.BuyerTrade);
        // And no place is still no request.
        var reads = _steam.InventoryReads;
        _steam.Refusal = FakeSteamService.Busy(5);
        Assert.Equal(MarketReadRefusalReason.Busy, (await SellAsync(services)).Refusal!.Reason);
        Assert.Equal(reads, _steam.InventoryReads);
    }

    // ---------------- P2P (O1) ----------------

    /// <summary>The marketplace has just read this seller and this item; P2P asks Steam as if it had not.</summary>
    [Fact]
    public async Task P2P_Reads_Steam_Itself_Whatever_The_Marketplace_Remembers()
    {
        await using var services = Wire();
        // The marketplace's records say "not there" and "restricted".
        await SellAsync(services);
        _steam.TradeCheck = _ => Task.FromResult(FakeSteamService.Restricted());
        await BuyReadAsync(services);
        var asked = _steam.Reservations.Count;

        var outcome = await OpenP2PAsync(services);

        Assert.Equal(CreateTransactionStatus.Created, outcome.Status);
        Assert.Equal(1, Inventory.Reads);
        Assert.Equal(asked, _steam.Reservations.Count);
    }

    // ---------------- helpers ----------------

    private sealed record ReadResult(
        MarketReadRefusal? Refusal, SellerInventory? Inventory, SteamAccountLimitedProbeResult? BuyerTrade);

    private async Task<ReadResult> RunAsync(ServiceProvider services, Use use)
    {
        if (use is Use.Purchase or Use.Approval)
        {
            var order = await OrderReadAsync(services, use);
            return order.Refusal is null
                ? new ReadResult(null, order.Value.Inventory, order.Value.BuyerTrade)
                : new ReadResult(order.Refusal, null, null);
        }
        await using var scope = services.CreateAsyncScope();
        var reads = scope.ServiceProvider.GetRequiredService<IMarketplaceSteamReads>();
        var read = use == Use.Selling
            ? await reads.ReadForSellingAsync(Seller.Id, fresh: false, default)
            : await reads.ReadForScanAsync(Seller.Id, default);
        return new ReadResult(read.Refusal, read.Refusal is null ? read.Value : null, null);
    }

    private async Task<MarketRead<SellerInventory>> SellAsync(
        ServiceProvider services, bool fresh = false, Guid? sellerId = null)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMarketplaceSteamReads>()
            .ReadForSellingAsync(sellerId ?? Seller.Id, fresh, default);
    }

    private Task<MarketRead<OrderReads>> BuyReadAsync(ServiceProvider services) =>
        OrderReadAsync(services, Use.Purchase);

    private async Task<MarketRead<OrderReads>> OrderReadAsync(ServiceProvider services, Use use)
    {
        await using var scope = services.CreateAsyncScope();
        var reads = scope.ServiceProvider.GetRequiredService<IMarketplaceSteamReads>();
        return use == Use.Approval
            ? await reads.ReadForApprovalAsync(Seller.Id, Buyer.Id, default)
            : await reads.ReadForPurchaseAsync(Buyer.Id, Seller.Id, default);
    }

    private int[] SamplesAsked() => [.. _steam.Reservations.Select(r => r["tradeSamples"]!.GetValue<int>())];

    private Task<MarketplaceAccount> AccountAsync() => ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id);

    private MarketplaceListing Closed()
    {
        var listing = Listing(status: MarketplaceListingStatus.CLOSED);
        listing.CloseReason = MarketplaceListingCloseReason.ITEM_NOT_FOUND;
        listing.ClosedAt = Now;
        return listing;
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(25);
        Assert.True(condition());
    }

    private sealed class BeforeFirstListingUpdate(Func<Task> act) : DbCommandInterceptor
    {
        private int _seen;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("[MarketplaceListings]", StringComparison.Ordinal)
                && Interlocked.Increment(ref _seen) == 1)
                await act();
            return result;
        }
    }

    private sealed class RecordingObserver : IMarketplaceSteamReadObserver
    {
        private readonly Lock _gate = new();

        public List<(string Operation, string Result)> Seen { get; } = [];

        public void Observed(string operation, string result)
        {
            lock (_gate) Seen.Add((operation, result));
        }
    }
}
