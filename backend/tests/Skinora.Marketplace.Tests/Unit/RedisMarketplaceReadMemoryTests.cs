using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Infrastructure.SteamReads;
using Skinora.Marketplace.Tests.Common;
using Skinora.Transactions.Application.Steam;
using StackExchange.Redis;

namespace Skinora.Marketplace.Tests.Unit;

/// <summary>T186 — the read memory over a real Redis protocol: limits, samples, the seller's last read.</summary>
[Trait("Category", "Unit")]
public class RedisMarketplaceReadMemoryTests(RedisServer redis) : IClassFixture<RedisServer>
{
    private static readonly DateTime Now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(Now));
    private readonly Guid _user = Guid.NewGuid();

    private RedisMarketplaceReadMemory Memory(IConnectionMultiplexer? connection = null) =>
        new(connection ?? redis.Connection, _clock, NullLogger<RedisMarketplaceReadMemory>.Instance)
        {
            Patience = RedisServer.Patience,
        };

    /// <summary>As the server has it.</summary>
    private RedisMarketplaceReadMemory ImpatientMemory(IConnectionMultiplexer connection) =>
        new(connection, _clock, NullLogger<RedisMarketplaceReadMemory>.Instance);

    private IDatabase Db => redis.Connection.GetDatabase();

    // ---------------- the personal limit (07 §13.1) ----------------

    [Fact]
    public async Task Six_Reads_In_Ten_Minutes_Three_Of_Them_For_Selling()
    {
        var memory = Memory();
        for (var i = 0; i < 3; i++) Assert.True((await memory.TryStartReadsAsync(_user, 1, selling: true)).Allowed);

        Assert.False((await memory.TryStartReadsAsync(_user, 1, selling: true)).Allowed);
        // Four are asked for, three are left.
        var rest = await memory.TryStartReadsAsync(_user, 4, selling: false);
        Assert.Equal((true, 3, 600), (rest.Allowed, rest.Entries.Count, rest.RetryAfterSeconds));
        Assert.False((await memory.TryStartReadsAsync(_user, 1, selling: false)).Allowed);
        Assert.True((await memory.TryStartReadsAsync(Guid.NewGuid(), 1, selling: true)).Allowed);
    }

    [Fact]
    public async Task Buying_Does_Not_Use_Up_The_Selling_Share_But_The_Total_Holds()
    {
        var memory = Memory();
        Assert.True((await memory.TryStartReadsAsync(_user, 4, selling: false)).Allowed);

        Assert.True((await memory.TryStartReadsAsync(_user, 1, selling: true)).Allowed);
        Assert.True((await memory.TryStartReadsAsync(_user, 1, selling: true)).Allowed);
        Assert.False((await memory.TryStartReadsAsync(_user, 1, selling: true)).Allowed);
    }

    [Fact]
    public async Task The_Wait_Ends_When_Enough_Reads_Have_Aged()
    {
        var memory = Memory();
        await memory.TryStartReadsAsync(_user, 2, selling: false);
        _clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(0, (await memory.TryStartReadsAsync(_user, 4, selling: false)).RetryAfterSeconds);

        // Two places come free after 6 more minutes, the other four after 10.
        Assert.Equal(360, (await memory.TryStartReadsAsync(_user, 1, selling: false)).RetryAfterSeconds);

        _clock.Advance(TimeSpan.FromSeconds(359));
        Assert.False((await memory.TryStartReadsAsync(_user, 1, selling: false)).Allowed);
        _clock.Advance(TimeSpan.FromSeconds(1));
        var next = await memory.TryStartReadsAsync(_user, 3, selling: false);
        Assert.Equal((2, 240), (next.Entries.Count, next.RetryAfterSeconds));
    }

    [Fact]
    public async Task Requests_At_The_Same_Moment_Cannot_Pass_The_Limit_Together()
    {
        var memory = Memory();

        var selling = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => memory.TryStartReadsAsync(_user, 1, selling: true))));
        var buying = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => memory.TryStartReadsAsync(_user, 1, selling: false))));

        Assert.Equal((3, 3), (selling.Count(a => a.Allowed), buying.Count(a => a.Allowed)));
    }

    [Fact]
    public async Task Returned_Reads_Are_Free_Again_Each_Only_Once()
    {
        var memory = Memory();
        var allowance = await memory.TryStartReadsAsync(_user, 4, selling: false);

        await memory.ReturnReadsAsync(allowance, ^1..);
        await memory.ReturnReadsAsync(allowance, ^1..);
        var second = await memory.TryStartReadsAsync(_user, 4, selling: false);
        Assert.Equal(3, second.Entries.Count);
        await memory.ReturnReadsAsync(second, ..);
        await memory.ReturnReadsAsync(allowance, ..3);
        Assert.Equal(6, (await memory.TryStartReadsAsync(_user, 6, selling: false)).Entries.Count);
    }

    // ---------------- trade samples ----------------

    [Fact]
    public async Task Samples_Add_Up_And_Each_Lives_Ten_Minutes()
    {
        var memory = Memory();
        Assert.Equal(1, await memory.AddCleanSamplesAsync(_user, 1));
        _clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(2, await memory.AddCleanSamplesAsync(_user, 1));

        _clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(new BuyerTradeMemory(false, false, 1), await memory.GetBuyerTradeAsync(_user));
        Assert.Equal(1, await memory.AddCleanSamplesAsync(_user, 0));
        _clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(BuyerTradeMemory.Nothing, await memory.GetBuyerTradeAsync(_user));
    }

    /// <summary>⚠ PARA — nobody looked in between: adding itself must not count a sample that is too old.</summary>
    [Fact]
    public async Task A_Sample_That_Ages_While_The_Next_Ones_Are_Read_Is_Not_Added_Up()
    {
        var memory = Memory();
        await memory.AddCleanSamplesAsync(_user, 1);
        _clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(2, await memory.AddCleanSamplesAsync(_user, 2));
    }

    /// <summary>Both are written over and over; without a lifetime a key would stay for ever.</summary>
    [Fact]
    public async Task Counted_Reads_And_Samples_Leave_Redis_After_Ten_Minutes()
    {
        await Memory().TryStartReadsAsync(_user, 1, selling: false);
        await Memory().AddCleanSamplesAsync(_user, 1);

        await AssertLifetimeAsync("steam-reads", TimeSpan.FromMinutes(10));
        await AssertLifetimeAsync("trade-samples", TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task Samples_Added_At_The_Same_Moment_Are_All_Kept()
    {
        var memory = Memory();

        var totals = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => memory.AddCleanSamplesAsync(_user, 1))));

        Assert.Equal(Enumerable.Range(1, 20), totals.Select(t => t!.Value).Order());
    }

    [Fact]
    public async Task Clear_Lasts_A_Day_And_Restricted_Ten_Minutes()
    {
        var memory = Memory();
        await memory.AddCleanSamplesAsync(_user, 3);
        await memory.RememberClearAsync(_user);
        Assert.Equal(new BuyerTradeMemory(false, true, 0), await memory.GetBuyerTradeAsync(_user));
        await AssertLifetimeAsync("trade-result", TimeSpan.FromHours(24));

        await memory.AddCleanSamplesAsync(_user, 2);
        await memory.RememberRestrictedAsync(_user);
        Assert.Equal(new BuyerTradeMemory(true, false, 0), await memory.GetBuyerTradeAsync(_user));
        await AssertLifetimeAsync("trade-result", TimeSpan.FromMinutes(10));

        // Samples read before the restriction arrive late.
        await memory.RememberClearAsync(_user);
        Assert.True((await memory.GetBuyerTradeAsync(_user)).IsRestricted);
    }

    // ---------------- the seller's last read ----------------

    [Fact]
    public async Task The_Last_Read_Is_Kept_Whole_For_Five_Minutes()
    {
        var memory = Memory();
        var item = new InventoryItemSnapshot("1", "2", null, "n", "m", null, "FN", "Rifle", null, true)
        {
            AssetProperties = [new InventoryAssetProperty(6, "Item Certificate", null, null, "C0DE")],
        };
        await memory.StoreInventoryAsync(_user, new StoredInventory(Now, [item], true));

        var stored = await memory.GetInventoryAsync(_user);
        Assert.Equal(Now, stored!.ReadAt);
        Assert.Equal(JsonSerializer.Serialize(item), JsonSerializer.Serialize(Assert.Single(stored.Items)));
        await AssertLifetimeAsync("seller-inventory:v2", TimeSpan.FromMinutes(5));

        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.NotNull(await memory.GetInventoryAsync(_user));
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await memory.GetInventoryAsync(_user));
    }

    [Fact]
    public async Task The_Lifetime_Runs_From_The_Read_Not_From_Storing_It()
    {
        await Memory().StoreInventoryAsync(_user, new StoredInventory(Now.AddMinutes(-4), [], true));
        await AssertLifetimeAsync("seller-inventory:v2", TimeSpan.FromMinutes(1));

        await Memory().StoreInventoryAsync(_user, new StoredInventory(Now.AddMinutes(-6), [], true));
        Assert.Equal(Now.AddMinutes(-4), (await Memory().GetInventoryAsync(_user))!.ReadAt);
    }

    [Fact]
    public async Task A_Forgotten_Read_Is_Gone()
    {
        await Memory().StoreInventoryAsync(_user, new StoredInventory(Now, [], true));
        await Memory().ForgetInventoryAsync(_user, Now);
        Assert.Null(await Memory().GetInventoryAsync(_user));
    }

    /// <summary>The inventory became private; the list read before that must not come back.</summary>
    [Fact]
    public async Task A_Read_From_Before_The_Forgetting_Is_Not_Stored_After_It()
    {
        await Memory().ForgetInventoryAsync(_user, Now);
        await Memory().StoreInventoryAsync(_user, new StoredInventory(Now.AddMilliseconds(-1), [], true));
        Assert.Null(await Memory().GetInventoryAsync(_user));

        // Nor does an older "private" remove a newer list.
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Memory().StoreInventoryAsync(_user, new StoredInventory(Now.AddSeconds(1), [], true));
        await Memory().ForgetInventoryAsync(_user, Now);
        Assert.NotNull(await Memory().GetInventoryAsync(_user));
    }

    [Fact]
    public async Task An_Older_Read_Stored_Later_Does_Not_Replace_The_Newer_One()
    {
        await Memory().StoreInventoryAsync(_user, new StoredInventory(Now, [], true));
        await Memory().StoreInventoryAsync(_user, new StoredInventory(Now.AddMilliseconds(-1), [], true));
        Assert.Equal(Now, (await Memory().GetInventoryAsync(_user))!.ReadAt);

        _clock.Advance(TimeSpan.FromMilliseconds(1));
        await Memory().StoreInventoryAsync(_user, new StoredInventory(Now.AddMilliseconds(1), [], true));
        Assert.Equal(Now.AddMilliseconds(1), (await Memory().GetInventoryAsync(_user))!.ReadAt);
    }

    // ---------------- Redis off, slow, corrupted ----------------

    [Fact]
    public async Task With_Redis_Off_Nothing_Is_Known_And_Nothing_Is_Refused()
    {
        await using var nothing = RedisServer.ConnectToNothing();
        await AssertNothingKnownAsync(ImpatientMemory(nothing), TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task With_A_Redis_That_Does_Not_Answer_Nothing_Is_Known_And_No_Call_Waits_Long()
    {
        using var proxy = new StallingProxy(redis.Port);
        await using var connection = await ConnectionMultiplexer.ConnectAsync($"127.0.0.1:{proxy.Port}");
        var memory = Memory(connection);
        await memory.RememberClearAsync(_user);
        Assert.True((await memory.GetBuyerTradeAsync(_user)).IsClear);

        proxy.Stall();
        // The client's own patience is 5 seconds per command; there are eight here.
        Assert.Equal(TimeSpan.FromMilliseconds(250), ImpatientMemory(connection).Patience);
        await AssertNothingKnownAsync(ImpatientMemory(connection), TimeSpan.FromSeconds(4));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"readAt\":\"2026-12-30T12:00:00Z\"}")]
    [InlineData("{\"readAt\":\"2026-12-30T12:00:00Z\",\"items\":null,\"isComplete\":true}")]
    [InlineData("{\"readAt\":\"2026-12-30T12:00:00Z\",\"items\":[null],\"isComplete\":true}")]
    [InlineData("{\"readAt\":\"2026-12-30T12:00:00Z\",\"items\":[{\"assetId\":\"1\"}],\"isComplete\":true}")]
    // Older than five minutes, or from the future.
    [InlineData("{\"readAt\":\"2026-12-30T11:54:59Z\",\"items\":[],\"isComplete\":true}")]
    [InlineData("{\"readAt\":\"2026-12-30T12:00:01Z\",\"items\":[],\"isComplete\":true}")]
    // Written without saying whether the list is complete.
    [InlineData("{\"readAt\":\"2026-12-30T12:00:00Z\",\"items\":[]}")]
    public async Task A_Corrupted_Inventory_Is_No_Inventory(string value)
    {
        await Db.HashSetAsync(Key("seller-inventory:v2"), "read", value);
        Assert.Null(await Memory().GetInventoryAsync(_user));
    }

    [Fact]
    public async Task An_Intact_Value_In_The_Same_Form_Is_Read()
    {
        await Db.HashSetAsync(Key("seller-inventory:v2"), "read", "{\"readAt\":\"2026-12-30T12:00:00Z\",\"items\":[],\"isComplete\":true}");
        Assert.NotNull(await Memory().GetInventoryAsync(_user));
    }

    [Fact]
    public async Task Keys_Of_Another_Type_Or_With_Unknown_Words_Mean_Nothing_And_Are_Written_Over()
    {
        await Db.StringSetAsync(Key("steam-reads"), "junk");
        await Db.StringSetAsync(Key("trade-samples"), "junk");
        await Db.HashSetAsync(Key("trade-result"), "a", "b");
        await Db.StringSetAsync(Key("seller-inventory:v2"), "junk");
        var memory = Memory();

        Assert.Equal(BuyerTradeMemory.Nothing, await memory.GetBuyerTradeAsync(_user));
        Assert.Null(await memory.GetInventoryAsync(_user));
        Assert.Equal(6, (await memory.TryStartReadsAsync(_user, 6, selling: false)).Entries.Count);
        Assert.Equal(1, await memory.AddCleanSamplesAsync(_user, 1));

        await Db.StringSetAsync(Key("trade-result"), "MAYBE");
        Assert.Equal(new BuyerTradeMemory(false, false, 1), await memory.GetBuyerTradeAsync(_user));
        await memory.RememberClearAsync(_user);
        Assert.True((await memory.GetBuyerTradeAsync(_user)).IsClear);
        await memory.StoreInventoryAsync(_user, new StoredInventory(Now, [], true));
        Assert.NotNull(await memory.GetInventoryAsync(_user));
        await Db.HashSetAsync(Key("seller-inventory:v2"), "at", "junk");
        await memory.StoreInventoryAsync(_user, new StoredInventory(Now, [], true));
        Assert.NotNull(await memory.GetInventoryAsync(_user));
    }

    private async Task AssertNothingKnownAsync(RedisMarketplaceReadMemory memory, TimeSpan atMost)
    {
        var time = Stopwatch.StartNew();
        for (var i = 0; i < 2; i++)
        {
            var allowance = await memory.TryStartReadsAsync(_user, 3, selling: true);
            Assert.Equal((true, 0), (allowance.Allowed, allowance.Entries.Count));
        }
        await memory.ReturnReadsAsync(ReadAllowance.Uncounted, ..);
        Assert.Equal(BuyerTradeMemory.Nothing, await memory.GetBuyerTradeAsync(_user));
        Assert.Null(await memory.AddCleanSamplesAsync(_user, 2));
        await memory.RememberRestrictedAsync(_user);
        await memory.StoreInventoryAsync(_user, new StoredInventory(Now, [], true));
        Assert.Null(await memory.GetInventoryAsync(_user));
        await memory.ForgetInventoryAsync(_user, Now);
        Assert.InRange(time.Elapsed, TimeSpan.Zero, atMost);
    }

    private string Key(string name) => $"skinora:market:{name}:{_user}";

    private async Task AssertLifetimeAsync(string name, TimeSpan expected)
    {
        var left = await Db.KeyTimeToLiveAsync(Key(name));
        Assert.InRange(left!.Value, expected - TimeSpan.FromSeconds(20), expected);
    }
}
