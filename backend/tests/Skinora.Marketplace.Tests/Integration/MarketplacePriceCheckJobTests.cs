using System.Linq.Expressions;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Skinora.Fraud.Application.Pricing;
using Skinora.Fraud.Domain.Entities;
using Skinora.Marketplace.Application.Pricing;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Platform.Infrastructure.Reputation;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.SteamMarket;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Settlement;
using Skinora.Users.Application.Reputation;
using Xunit.Abstractions;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T188 (08 §11.9) — the price run with the module's own registrations, the real
/// client and SQL Server; only Steam's answers and the clock are scripted.
/// </summary>
public class MarketplacePriceCheckJobTests : MarketplaceBrowseTestBase, IAsyncLifetime
{
    private static readonly DateTime Start = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(Start));
    private readonly ScriptedSteam _steam = new();
    private readonly SteamMarketRateLimiter _shared;
    private readonly CapturingLog _log = new();
    private readonly FakeScheduler _jobs;
    private readonly Mock<IOutboxService> _outbox = new();
    private readonly List<ServiceProvider> _instances = [];
    private readonly ITestOutputHelper _output;

    public MarketplacePriceCheckJobTests(ITestOutputHelper output)
    {
        _output = output;
        _shared = new(limit: 20, _clock);
        _jobs = new(_clock);
    }

    protected override async Task SeedAsync(AppDbContext context)
    {
        await MarketplaceSeed.OpenAsync(context);
        await MarketplaceSeed.SetAsync(context, "marketplace.steam_price_enabled", "true");
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        foreach (var instance in _instances) await instance.DisposeAsync();
        await base.DisposeAsync();
    }

    // ---------------- a normal read ----------------

    [Fact]
    public async Task A_Price_Is_Written_To_The_Product()
    {
        var product = await ProductAsync("AK-47 | Redline (Field-Tested)");

        await RunAsync();

        Assert.Equal((13.10m, Start, Start), await StateAsync(product));
        Assert.Equal(
            "https://steamcommunity.com/market/priceoverview/?appid=730&currency=1"
            + "&market_hash_name=AK-47%20%7C%20Redline%20%28Field-Tested%29",
            _steam.LastAddress!.AbsoluteUri);
    }

    [Fact]
    public async Task A_Price_Is_Read_Again_Only_After_24_Hours()
    {
        var product = await ProductAsync("A");
        await RunAsync();
        _steam.Forget();
        _steam.Answer = _ => ScriptedSteam.Price("$1,234.56");

        _clock.Advance(TimeSpan.FromHours(24));
        await RunAsync();
        Assert.Empty(_steam.Asked);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await RunAsync();
        Assert.Equal((1234.56m, Now, Now), await StateAsync(product));
    }

    // ---------------- the switches ----------------

    [Theory]
    [InlineData("marketplace.steam_price_enabled", "false")]
    [InlineData("marketplace.steam_price_enabled", null)]
    [InlineData("marketplace.enabled", "false")]
    public async Task While_A_Switch_Is_Off_Nothing_Is_Sent(string key, string? value)
    {
        var product = await ProductAsync("A");
        await ChangeAsync(db => MarketplaceSeed.SetAsync(db, key, value));
        var instance = Instance();
        View(instance, product);

        await RunAsync(instance);

        Assert.Empty(_steam.Asked);
        Assert.Equal((null, null, null), await StateAsync(product));
    }

    [Fact]
    public async Task Switching_Off_Stops_A_Run_In_Progress()
    {
        for (var i = 0; i < 5; i++) await ProductAsync($"P{i}");
        _steam.Answer = _ =>
        {
            using var db = CreateContext();
            if (_steam.Asked.Count == 2)
                MarketplaceSeed.SetAsync(db, "marketplace.steam_price_enabled", "false").GetAwaiter().GetResult();
            return ScriptedSteam.Price("$1");
        };

        await RunAsync();

        Assert.Equal(2, _steam.Asked.Count);
    }

    // ---------------- answers that are not a price ----------------

    public static TheoryData<string, Func<HttpResponseMessage>> Failures() => new()
    {
        { "429", () => ScriptedSteam.Blocked() },
        { "500", () => ScriptedSteam.Body("null", HttpStatusCode.InternalServerError) },
        { "500 with a price", () => ScriptedSteam.Body(Json("$99.00"), HttpStatusCode.InternalServerError) },
        { "403", () => ScriptedSteam.Body("<html></html>", HttpStatusCode.Forbidden) },
        { "timeout", () => throw new TaskCanceledException("timed out", new TimeoutException()) },
        { "no connection", () => throw new HttpRequestException("refused") },
        { "success false", () => ScriptedSteam.Body("""{"success":false}""") },
        { "success false with a price", () => ScriptedSteam.Body("""{"success":false,"median_price":"$99.00"}""") },
        { "success missing", () => ScriptedSteam.Body("""{"median_price":"$99.00"}""") },
        { "no price field", () => ScriptedSteam.Body("""{"success":true}""") },
        { "empty price", () => ScriptedSteam.Body("""{"success":true,"median_price":"","lowest_price":null}""") },
        { "zero", () => ScriptedSteam.Body("""{"success":true,"median_price":"$0.00"}""") },
        { "euro", () => ScriptedSteam.Body(Json("12,50€")) },
        { "pound", () => ScriptedSteam.Body(Json("£12.50")) },
        { "lira", () => ScriptedSteam.Body(Json("412,50 TL")) },
        { "decimal comma", () => ScriptedSteam.Body(Json("$12,50")) },
        { "point as thousands", () => ScriptedSteam.Body(Json("$1.234,56")) },
        { "a number, not text", () => ScriptedSteam.Body("""{"success":true,"median_price":1310}""") },
        { "half a character", () => ScriptedSteam.Body("""{"success":true,"median_price":"\ud800"}""") },
        { "html", () => ScriptedSteam.Body("<html>Sorry!</html>") },
        { "cut off", () => ScriptedSteam.Body("""{"success":true,"median_pri""") },
        { "null", () => ScriptedSteam.Body("null") },
        { "list", () => ScriptedSteam.Body("[]") },
        { "empty body", () => ScriptedSteam.Body("") },
    };

    /// <summary>02 §24.2 — no wrong price, no zero; the old one keeps its own date and ages out.</summary>
    [Theory]
    [MemberData(nameof(Failures))]
    public async Task An_Answer_That_Is_Not_A_Price_Changes_Neither_The_Price_Nor_Its_Date(
        string shape, Func<HttpResponseMessage> answer)
    {
        var priced = await ProductAsync("Priced", 50m, fetchedHoursAgo: 30);
        var unpriced = await ProductAsync("Unpriced");
        _steam.Answer = _ => answer();

        await RunAsync();

        Assert.True(_steam.Asked.Count > 0, shape);
        var state = await StateAsync(priced);
        Assert.Equal((50m, Start.AddHours(-30)), (state.Price, state.FetchedAt));
        var empty = await StateAsync(unpriced);
        Assert.Equal((null, null), (empty.Price, empty.FetchedAt));
    }

    [Fact]
    public async Task The_Lowest_Price_Is_Used_When_The_Median_Cannot_Be_Read()
    {
        var product = await ProductAsync("A");
        _steam.Answer = _ => ScriptedSteam.Body("""{"success":true,"lowest_price":"$12.50"}""");

        await RunAsync();

        Assert.Equal(12.50m, (await StateAsync(product)).Price);
    }

    [Fact]
    public async Task Without_A_Price_The_Product_Is_Still_On_Sale()
    {
        var product = MarketplaceSeed.Product("A", p => p.SteamPrice = null);
        await ChangeAsync(async db =>
            db.AddRange(product, MarketplaceSeed.Listing(await MarketplaceSeed.SellerAsync(db), product)));
        _steam.Answer = _ => ScriptedSteam.Body("null", HttpStatusCode.InternalServerError);

        await RunAsync();

        Assert.Single(_steam.Asked);
        Assert.Single(await PublishedAsync());
    }

    // ---------------- a product without a price steps aside ----------------

    [Fact]
    public async Task A_Failed_Read_Is_Repeated_After_6_Hours_Or_1_While_A_Seller_Looks()
    {
        var product = await ProductAsync("A");
        _steam.Answer = _ => ScriptedSteam.Body("""{"success":false}""");
        var instance = Instance();
        await RunAsync(instance);

        async Task<int> AskedAfterAsync(TimeSpan time, bool viewed)
        {
            _steam.Forget();
            _clock.Advance(time);
            if (viewed) View(instance, product);
            await RunAsync(instance);
            return _steam.Asked.Count;
        }

        Assert.Equal(0, await AskedAfterAsync(TimeSpan.FromHours(1), viewed: true));
        Assert.Equal(1, await AskedAfterAsync(TimeSpan.FromSeconds(1), viewed: true));
        Assert.Equal(0, await AskedAfterAsync(TimeSpan.FromHours(6), viewed: false));
        Assert.Equal(1, await AskedAfterAsync(TimeSpan.FromSeconds(1), viewed: false));
    }

    [Fact]
    public async Task Three_Failures_End_The_Run_And_The_Next_Run_Goes_On_With_The_Others()
    {
        for (var i = 0; i < 5; i++) await ProductAsync($"P{i}");
        _steam.Answer = _ => ScriptedSteam.Body("null", HttpStatusCode.BadGateway);

        await RunAsync();
        Assert.Equal(3, _steam.Asked.Count);

        await RunAsync();
        Assert.Equal(5, _steam.Asked.Distinct().Count());
        Assert.Equal(5, _steam.Asked.Count);
    }

    // ---------------- order ----------------

    [Fact]
    public async Task Viewed_Products_Come_First_Then_Listings_Waiting_For_The_Check_Then_The_Oldest()
    {
        await ProductAsync("oldest", 1m, fetchedHoursAgo: 90);
        await ProductAsync("older", 1m, fetchedHoursAgo: 60);
        await ProductAsync("closed", 1m, fetchedHoursAgo: 50);
        await ProductAsync("checked", 1m, fetchedHoursAgo: 40);
        await ProductAsync("price changed", 1m, fetchedHoursAgo: 35);
        await ProductAsync("never checked", 1m, fetchedHoursAgo: 30);
        var viewed = await ProductAsync("viewed", 1m, fetchedHoursAgo: 25);
        var fresh = await ProductAsync("fresh", 1m, fetchedHoursAgo: 1);
        await ChangeAsync(async db =>
        {
            var seller = await MarketplaceSeed.SellerAsync(db);
            async Task ListAsync(string name, decimal? checkedPrice, MarketplaceListingStatus status)
            {
                var product = await db.Set<MarketplaceProduct>().SingleAsync(p => p.MarketHashName == name);
                db.Add(MarketplaceSeed.Listing(seller, product, 50m, l =>
                {
                    (l.PriceCheckedPrice, l.Status) = (checkedPrice, status);
                    if (status == MarketplaceListingStatus.CLOSED)
                        (l.CloseReason, l.ClosedAt) = (MarketplaceListingCloseReason.SELLER_REMOVED, Start);
                }));
            }
            await ListAsync("closed", null, MarketplaceListingStatus.CLOSED);
            await ListAsync("checked", 50m, MarketplaceListingStatus.ACTIVE);
            await ListAsync("price changed", 40m, MarketplaceListingStatus.ACTIVE);
            await ListAsync("never checked", null, MarketplaceListingStatus.ACTIVE);
        });
        var instance = Instance();
        View(instance, viewed, fresh);

        await RunAsync(instance);

        Assert.Equal(
            ["viewed", "price changed", "never checked", "oldest", "older", "closed", "checked"], _steam.Asked);
    }

    [Fact]
    public async Task A_Product_Viewed_During_A_Run_Is_Read_Next()
    {
        for (var i = 0; i < 4; i++) await ProductAsync($"P{i}", 1m, fetchedHoursAgo: 90 - i);
        var viewed = await ProductAsync("viewed", 1m, fetchedHoursAgo: 25);
        var instance = Instance();
        _steam.Answer = _ =>
        {
            if (_steam.Asked.Count == 1) View(instance, viewed);
            return ScriptedSteam.Price("$1");
        };

        await RunAsync(instance);

        Assert.Equal(["P0", "viewed", "P1", "P2", "P3"], _steam.Asked);
    }

    [Fact]
    public async Task The_Product_Not_Tried_For_Longest_Comes_First_Not_The_One_With_The_Oldest_Price()
    {
        // Fiyatı en eski olan ürünün okuması 7 saat önce başarısız oldu.
        var failed = await ProductAsync("failed lately", 1m, fetchedHoursAgo: 90);
        await ProductAsync("not tried for longer", 1m, fetchedHoursAgo: 40);
        await ChangeAsync(db => db.Set<MarketplaceProduct>()
            .Where(p => p.Id == failed.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.SteamPriceAttemptedAt, Start.AddHours(-7))));

        await RunAsync();

        Assert.Equal(["not tried for longer", "failed lately"], _steam.Asked);
    }

    // ---------------- rate ----------------

    [Fact]
    public async Task Without_Viewed_Products_No_Minute_Has_More_Than_7_Requests_Even_After_A_Restart()
    {
        for (var i = 0; i < 25; i++) await ProductAsync($"P{i:D2}");

        await RunAsync();
        Assert.Equal(7, _steam.Asked.Count);

        // Another process: only the database remembers.
        _clock.Advance(TimeSpan.FromSeconds(59));
        await RunAsync(Instance(new SteamMarketRateLimiter(20, _clock)));
        Assert.Equal(7, _steam.Asked.Count);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await RunAsync();
        Assert.Equal(14, _steam.Asked.Count);
        Assert.Equal(14, _steam.Asked.Distinct().Count());
    }

    /// <summary>The backlog never takes the last three places; a seller's product finds them free.</summary>
    [Fact]
    public async Task Three_Of_The_Ten_Requests_Are_Kept_For_Products_A_Seller_Looks_At()
    {
        for (var i = 0; i < 20; i++) await ProductAsync($"P{i:D2}");
        var looked = new List<MarketplaceProduct>();
        for (var i = 0; i < 4; i++) looked.Add(await ProductAsync($"V{i}", 1m, fetchedHoursAgo: 25 + i));
        var instance = Instance();

        await RunAsync(instance);
        Assert.Equal(7, _steam.Asked.Count);
        Assert.DoesNotContain(_steam.Asked, name => name[0] == 'V');
        await RunAsync(instance);
        Assert.Equal(7, _steam.Asked.Count);

        View(instance, [.. looked]);
        await RunAsync(instance);
        Assert.Equal(["V3", "V2", "V1"], _steam.Asked.Skip(7));
        // Also in another process: the rate is in the database.
        var other = Instance(new SteamMarketRateLimiter(20, _clock));
        View(other, looked[0]);
        await RunAsync(other);
        Assert.Equal(10, _steam.Asked.Count);
    }

    /// <summary>
    /// 08 §11.9 — half an hour as Hangfire runs it: every tick comes 0–5 s late, one that
    /// finds a run in progress is skipped, a look starts a run at once. Most answers take
    /// half a second, some nine.
    /// </summary>
    [Fact]
    public async Task Under_A_Backlog_No_Minute_Stays_Empty_And_A_Looked_At_Price_Comes_Within_15_Seconds()
    {
        var period = TimeSpan.FromSeconds(MarketplacePriceCheckJob.Cron.Split(' ').Length == 6 ? 10 : 60);
        var end = Start.AddMinutes(30);
        await ChangeAsync(db =>
        {
            for (var i = 0; i < 330; i++) db.Add(MarketplaceSeed.Product($"P{i:D3}", p => p.SteamPrice = null));
            return Task.CompletedTask;
        });
        var random = new Random(188);
        var looks = new Queue<(DateTime At, MarketplaceProduct Product)>();
        for (var at = Start.AddSeconds(20); at < end; at = at.AddSeconds(30 + random.Next(30)))
        {
            var product = MarketplaceSeed.Product($"V{looks.Count:D2}", p =>
                (p.SteamPrice, p.SteamPriceFetchedAt, p.SteamPriceAttemptedAt) = (1m, Start.AddHours(-25), Start.AddHours(-25)));
            looks.Enqueue((at, product));
        }
        var lookedAt = looks.ToDictionary(l => l.Product.MarketHashName, l => l.At);
        await ChangeAsync(db =>
        {
            db.AddRange(looks.Select(l => l.Product));
            return Task.CompletedTask;
        });
        var instance = Instance();
        var sent = new List<(DateTime At, string Name)>();
        var waited = new List<TimeSpan>();
        void GoTo(DateTime time)
        {
            if (time > Now) _clock.SetUtcNow(time);
        }
        bool LookUntil(DateTime time)
        {
            if (!looks.TryPeek(out var look) || look.At > time) return false;
            looks.Dequeue();
            GoTo(look.At);
            using var scope = instance.CreateScope();
            scope.ServiceProvider.GetRequiredService<ISteamPriceRequests>().Request([look.Product.Id]);
            return true;
        }
        _steam.Answer = name =>
        {
            sent.Add((Now, name));
            var answered = Now.AddSeconds(sent.Count % 15 == 0 ? 9 : 0.5);
            while (LookUntil(answered)) { }
            GoTo(answered);
            if (lookedAt.TryGetValue(name, out var at) && at <= sent[^1].At) waited.Add(Now - at);
            return ScriptedSteam.Price("$1");
        };

        for (var tick = Start; tick < end; tick += period)
        {
            var runs = tick.AddSeconds(random.NextDouble() * 5);
            _jobs.Queued.Clear(); // found the last run still going
            while (LookUntil(runs))
            {
                if (_jobs.Queued.TryDequeue(out var queued)) await RunAsync(instance, queued);
                _jobs.Queued.Clear();
            }
            if (Now > runs) continue;
            GoTo(runs);
            await RunAsync(instance);
        }

        int InMinuteUntil(DateTime at) => sent.Count(s => s.At > at.AddMinutes(-1) && s.At <= at);
        var backlog = sent.Where(s => s.Name[0] == 'P').ToList();
        var longestGap = backlog.Zip(backlog.Skip(1), (a, b) => b.At - a.At).Max();
        var perMinute = sent.Count / 30.0; // a look takes its place from the same seven
        _output.WriteLine(
            $"backlog: {backlog.Count / 30.0:F1} a minute, longest gap {longestGap.TotalSeconds:F0} s; "
            + $"all: {perMinute:F1} a minute; "
            + $"looks: {waited.Count}, longest wait {waited.Max().TotalSeconds:F1} s; "
            + $"most in 60 s: {sent.Max(s => InMinuteUntil(s.At))}");
        Assert.All(sent, s => Assert.InRange(InMinuteUntil(s.At), 1, s.Name[0] == 'P' ? 7 : 10));
        Assert.InRange(longestGap, TimeSpan.Zero, TimeSpan.FromSeconds(75));
        Assert.InRange(perMinute, 6.3, 10);
        Assert.Equal(lookedAt.Count, waited.Count);
        Assert.All(waited, w => Assert.InRange(w, TimeSpan.Zero, TimeSpan.FromSeconds(15)));
    }

    /// <summary>Steam is down: the backlog loses three products a minute, not seven; a seller's product is still tried.</summary>
    [Fact]
    public async Task After_Three_Failures_Only_Viewed_Products_Are_Asked_For_A_Minute()
    {
        for (var i = 0; i < 20; i++) await ProductAsync($"P{i:D2}");
        var viewed = await ProductAsync("viewed", 1m, fetchedHoursAgo: 25);
        var instance = Instance();
        _steam.Answer = _ => ScriptedSteam.Body("null", HttpStatusCode.BadGateway);
        await RunAsync(instance);
        Assert.Equal(3, _steam.Asked.Count);

        await AdvanceAsync(TimeSpan.FromSeconds(10));
        await RunAsync(instance);
        Assert.Equal(3, _steam.Asked.Count);
        View(instance, viewed);
        await RunAsync(instance);
        Assert.Equal("viewed", _steam.Asked.Skip(3).Single());

        // The viewed product's failure was the first of the next three.
        await AdvanceAsync(TimeSpan.FromSeconds(50));
        await RunAsync(instance);
        await RunAsync(instance);
        Assert.Equal(6, _steam.Asked.Count);

        // Steam is back.
        _steam.Answer = _ => ScriptedSteam.Price("$1");
        await AdvanceAsync(TimeSpan.FromMinutes(1));
        await RunAsync(instance);
        Assert.Equal(13, _steam.Asked.Count);
    }

    [Fact]
    public async Task P2P_Uses_The_Shared_Limit_First()
    {
        for (var i = 0; i < 12; i++) await ProductAsync($"P{i:D2}");
        for (var i = 0; i < 17; i++) await _shared.AcquireAsync();

        await RunAsync();
        Assert.Equal(3, _steam.Asked.Count);

        // The window is full: a P2P request waits, and the marketplace does not take its place.
        var p2p = _shared.AcquireAsync();
        Assert.False(p2p.IsCompleted);
        await RunAsync();
        Assert.Equal(3, _steam.Asked.Count);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await p2p.WaitAsync(TimeSpan.FromSeconds(10));
        await RunAsync();
        Assert.Equal(10, _steam.Asked.Count);
    }

    /// <summary>A turn that was not taken is not lost: the product was not stamped.</summary>
    [Fact]
    public async Task A_Product_Is_Not_Stamped_When_No_Request_May_Leave()
    {
        var product = await ProductAsync("A");
        for (var i = 0; i < 20; i++) await _shared.AcquireAsync();

        await RunAsync();

        Assert.Equal((null, null, null), await StateAsync(product));
    }

    // ---------------- 429 ----------------

    [Fact]
    public async Task A_429_Stops_The_Reads_For_5_Minutes_Doubling_To_60_Until_Steam_Answers()
    {
        for (var i = 0; i < 40; i++) await ProductAsync($"P{i:D2}");
        var instance = Instance();
        _steam.Answer = _ => ScriptedSteam.Blocked();
        await RunAsync(instance);
        Assert.Single(_steam.Asked);

        foreach (var minutes in new[] { 5, 10, 20, 40, 60, 60 })
        {
            _steam.Forget();
            _clock.Advance(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(1));
            await RunAsync(instance);
            Assert.Empty(_steam.Asked);
            _clock.Advance(TimeSpan.FromSeconds(1));
            await RunAsync(instance);
            Assert.Single(_steam.Asked);
        }

        // Open again: the run goes on with the rest, and the next block is 5 minutes.
        _clock.Advance(TimeSpan.FromMinutes(60));
        _steam.Forget();
        _steam.Answer = _ => _steam.Asked.Count == 2 ? ScriptedSteam.Blocked() : ScriptedSteam.Price("$1");
        await RunAsync(instance);
        Assert.Equal(2, _steam.Asked.Count);
        _steam.Answer = _ => ScriptedSteam.Price("$1");
        _clock.Advance(TimeSpan.FromMinutes(5));
        await RunAsync(instance);
        Assert.Equal(9, _steam.Asked.Count);
    }

    [Fact]
    public async Task A_Marketplace_Block_Does_Not_Hold_P2P()
    {
        await ProductAsync("A");
        _steam.Answer = _ => ScriptedSteam.Blocked(retryAfterSeconds: 600);

        await RunAsync();

        Assert.Single(_steam.Asked);
        Assert.True(_shared.AcquireAsync().IsCompletedSuccessfully);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Blocked_Product_A_Seller_Looks_At_Is_The_First_One_Asked_After_The_Block(bool triedBefore)
    {
        for (var i = 0; i < 20; i++) await ProductAsync($"P{i:D2}");
        var viewed = await ProductAsync("viewed", triedBefore ? 1m : null, triedBefore ? 25 : null);
        var before = await StateAsync(viewed);
        var instance = Instance();
        View(instance, viewed);
        _steam.Answer = _ => ScriptedSteam.Blocked();
        await RunAsync(instance);
        Assert.Equal(["viewed"], _steam.Asked);
        Assert.Equal(Start, (await StateAsync(viewed)).AttemptedAt);

        _steam.Answer = _ => ScriptedSteam.Price("$1");
        await AdvanceAsync(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        await RunAsync(instance);
        Assert.Single(_steam.Asked);
        Assert.Equal(before, await StateAsync(viewed));

        await AdvanceAsync(TimeSpan.FromSeconds(11));
        await RunAsync(instance);
        Assert.Equal(["viewed", "viewed"], _steam.Asked.Take(2));
        Assert.Equal(1m, (await StateAsync(viewed)).Price);
    }

    /// <summary>The backend restarts right after the 429: only the database and the job storage remember.</summary>
    [Fact]
    public async Task A_Blocked_Request_Stays_Counted_And_The_Product_Keeps_Its_Turn_Over_A_Restart()
    {
        for (var i = 0; i < 20; i++) await ProductAsync($"P{i:D2}");
        _steam.Answer = _ => ScriptedSteam.Blocked();
        await RunAsync();
        var blocked = Assert.Single(_steam.Asked);
        _steam.Forget();
        _steam.Answer = _ => ScriptedSteam.Price("$1");

        await AdvanceAsync(TimeSpan.FromSeconds(59));
        await RunAsync(Instance());
        Assert.Equal(6, _steam.Asked.Count);
        Assert.DoesNotContain(blocked, _steam.Asked);

        await AdvanceAsync(TimeSpan.FromMinutes(2));
        await RunAsync(Instance());
        Assert.Contains(blocked, _steam.Asked);
    }

    /// <summary>The second 429 at a product costs it its turn: it waits like any product without a price.</summary>
    [Theory]
    [InlineData(false, 6)]
    [InlineData(true, 1)]
    public async Task A_Product_Blocked_Twice_In_A_Row_Lets_The_Others_Go_First(bool stillLookedAt, int asideHours)
    {
        for (var i = 0; i < 5; i++) await ProductAsync($"P{i}");
        var refused = await ProductAsync("refused");
        var instance = Instance();
        View(instance, refused);
        _steam.Answer = name => name == "refused" ? ScriptedSteam.Blocked() : ScriptedSteam.Price("$1");

        await RunAsync(instance);
        await AdvanceAsync(TimeSpan.FromMinutes(5));
        await RunAsync(instance);
        Assert.Equal(["refused", "refused"], _steam.Asked);

        await AdvanceAsync(TimeSpan.FromMinutes(10));
        await RunAsync(instance);
        Assert.Equal(["P0", "P1", "P2", "P3", "P4"], _steam.Asked.Skip(2).Order());

        // Not dropped either. The second request left 10 minutes ago.
        await AdvanceAsync(TimeSpan.FromHours(asideHours) - TimeSpan.FromMinutes(10));
        if (stillLookedAt) View(instance, refused);
        await RunAsync(instance);
        Assert.Equal(7, _steam.Asked.Count);
        await AdvanceAsync(TimeSpan.FromSeconds(1));
        await RunAsync(instance);
        Assert.Equal("refused", _steam.Asked.Skip(7).Single());
    }

    /// <summary>
    /// After the second block one product goes first that is neither looked at nor has
    /// just met a 429; then the seller's product comes as usual.
    /// </summary>
    [Fact]
    public async Task After_The_Second_Block_The_Product_Tried_Longest_Ago_Goes_First()
    {
        await ProductAsync("refused", 1m, fetchedHoursAgo: 90);
        await ProductAsync("oldest", 1m, fetchedHoursAgo: 80);
        await ProductAsync("older", 1m, fetchedHoursAgo: 70);
        var viewed = await ProductAsync("viewed", 1m, fetchedHoursAgo: 25);
        var instance = Instance();
        _steam.Answer = _ => ScriptedSteam.Blocked();
        await RunAsync(instance);
        await AdvanceAsync(TimeSpan.FromMinutes(5));
        View(instance, viewed);
        await RunAsync(instance);
        Assert.Equal(["refused", "viewed"], _steam.Asked);

        _steam.Answer = _ => ScriptedSteam.Price("$1");
        await AdvanceAsync(TimeSpan.FromMinutes(10));
        await RunAsync(instance);

        Assert.Equal(["oldest", "viewed", "refused", "older"], _steam.Asked.Skip(2));
    }

    /// <summary>A 5xx is not a block: the longest-untried request was made, the usual order goes on.</summary>
    [Fact]
    public async Task A_5xx_Ends_The_Turn_Of_The_Longest_Untried_Product()
    {
        var (instance, viewed) = await BlockedTwiceAsync();
        _steam.Answer = name => name == "oldest"
            ? ScriptedSteam.Body("null", HttpStatusCode.InternalServerError)
            : ScriptedSteam.Price("$1");
        View(instance, viewed);

        await RunAsync(instance);
        // The third failure in a row: for a minute only the seller's product is asked.
        Assert.Equal(["oldest", "viewed"], _steam.Asked);
        await AdvanceAsync(TimeSpan.FromSeconds(61));
        await RunAsync(instance);

        Assert.Equal(["oldest", "viewed", "refused", "older"], _steam.Asked);
    }

    /// <summary>A 429 at that request leaves the turn: the next one is chosen the same way.</summary>
    [Fact]
    public async Task A_429_Does_Not_End_The_Turn_Of_The_Longest_Untried_Product()
    {
        var (instance, viewed) = await BlockedTwiceAsync();
        _steam.Answer = _ => ScriptedSteam.Blocked();
        await RunAsync(instance);
        Assert.Equal(["oldest"], _steam.Asked);

        _steam.Forget();
        _steam.Answer = _ => ScriptedSteam.Price("$1");
        await AdvanceAsync(TimeSpan.FromMinutes(20));
        View(instance, viewed);
        await RunAsync(instance);

        Assert.Equal(["older", "viewed", "refused", "oldest"], _steam.Asked);
    }

    /// <summary>
    /// With the minute's unviewed room used up only the seller's product is asked: its
    /// answer is not the longest-untried request, which still comes next.
    /// </summary>
    [Fact]
    public async Task An_Ordinary_Answer_Does_Not_End_The_Turn_Of_The_Longest_Untried_Product()
    {
        var browsed = await ProductAsync("browsed", 1m, fetchedHoursAgo: 25);
        var (instance, viewed) = await BlockedTwiceAsync();
        for (var i = 0; i < SteamPriceRules.UnviewedRequestsPerMinute; i++) await ProductAsync($"sent {i}");
        await ChangeAsync(db => db.Set<MarketplaceProduct>().Where(p => p.MarketHashName.StartsWith("sent"))
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.SteamPriceAttemptedAt, Now)));
        _steam.Answer = _ => ScriptedSteam.Price("$1");
        View(instance, viewed);
        await RunAsync(instance);
        Assert.Equal(["viewed"], _steam.Asked);

        _steam.Forget();
        await AdvanceAsync(TimeSpan.FromSeconds(61));
        View(instance, browsed);
        await RunAsync(instance);

        Assert.Equal(["oldest", "browsed", "refused", "older"], _steam.Asked);
    }

    /// <summary>
    /// 08 §11.9 — Steam refuses some names every time, and the queue puts them first (a
    /// listing waits for the price check, a seller keeps looking): the 20 others are read.
    /// </summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    [InlineData(2, 0)]
    [InlineData(3, 0)]
    [InlineData(6, 0)]
    [InlineData(12, 0)]
    [InlineData(0, 6)]
    public async Task Names_Steam_Always_Refuses_Do_Not_Stop_The_Others(int withListing, int lookedAt)
    {
        for (var i = 0; i < 20; i++) await ProductAsync($"P{i:D2}", 1m, fetchedHoursAgo: 30);
        for (var i = 0; i < withListing; i++) await WaitingForCheckAsync($"refused {i}");
        var looked = new List<MarketplaceProduct>();
        for (var i = 0; i < lookedAt; i++) looked.Add(await ProductAsync($"refused {i}"));
        _steam.Answer = name => name[0] == 'r' ? ScriptedSteam.Blocked() : ScriptedSteam.Price("$1");
        var instance = Instance();

        var minutes = await MinutesUntilAsync(
            instance, TimeSpan.FromHours(24), () => ReadOf('P') == 20,
            minute => { if (minute % 4 == 0) View(instance, [.. looked]); });

        _output.WriteLine(
            $"{withListing} + {lookedAt} refused: {ReadOf('P')} of 20 others read in {minutes} minutes, "
            + $"{_steam.Asked.Count(name => name[0] == 'r')} requests refused");
        Assert.Equal(20, ReadOf('P'));
    }

    /// <summary>The answers for other products a seller looks at do not make each refusal count as the first.</summary>
    [Fact]
    public async Task A_Refused_Name_Does_Not_Stop_The_Others_While_A_Seller_Browses()
    {
        for (var i = 0; i < 20; i++) await ProductAsync($"P{i:D2}", 1m, fetchedHoursAgo: 30);
        await WaitingForCheckAsync("refused");
        var browsed = new List<MarketplaceProduct>();
        for (var i = 0; i < 70; i++) browsed.Add(await ProductAsync($"V{i:D2}", 1m, fetchedHoursAgo: 30));
        // Tried 70 minutes ago: read again only while a seller looks.
        await ChangeAsync(db => db.Set<MarketplaceProduct>().Where(p => p.MarketHashName.StartsWith("V"))
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.SteamPriceAttemptedAt, Start.AddMinutes(-70))));
        _steam.Answer = name => name[0] == 'r' ? ScriptedSteam.Blocked() : ScriptedSteam.Price("$1");
        var instance = Instance();

        var minutes = await MinutesUntilAsync(
            instance, TimeSpan.FromMinutes(70 * 4), () => ReadOf('P') == 20,
            minute => { if (minute % 4 == 0) View(instance, browsed[minute / 4]); });

        _output.WriteLine($"{ReadOf('P')} of 20 others read in {minutes} minutes");
        Assert.Equal(20, ReadOf('P'));
    }

    /// <summary>
    /// Steam refuses everything for a day: one request a block, as before. When it is
    /// back, only the few refused twice in the last six hours wait for their next turn.
    /// </summary>
    [Fact]
    public async Task After_A_Day_Of_429_For_Everything_The_Prices_Come_Back()
    {
        for (var i = 0; i < 30; i++) await ProductAsync($"P{i:D2}", 1m, fetchedHoursAgo: 30);
        _steam.Answer = _ => ScriptedSteam.Blocked();
        var instance = Instance();
        await MinutesUntilAsync(instance, TimeSpan.FromHours(24), () => false);
        var (sent, names) = (_steam.Asked.Count, _steam.Asked.Distinct().Count());

        _steam.Forget();
        _steam.Answer = _ => ScriptedSteam.Price("$1");
        var most = await MinutesUntilAsync(instance, TimeSpan.FromHours(7), () => ReadOf('P') >= 27);
        var rest = await MinutesUntilAsync(instance, TimeSpan.FromHours(7), () => ReadOf('P') == 30);

        _output.WriteLine(
            $"{sent} requests for {names} products in the day; then 27 of 30 after {most} minutes, all after {most + rest}");
        Assert.Equal(27, sent); // 0, 5, 15, 35, 75 minutes, then once an hour
        // The last block may still have an hour to go; then seven a minute.
        Assert.InRange(most, 0, 65);
        Assert.InRange(most + rest, 0, 6 * 60);
    }

    /// <summary>A price read meanwhile is not undone by the delayed job.</summary>
    [Fact]
    public async Task A_Turn_That_Comes_Back_Late_Changes_Nothing()
    {
        var product = await ProductAsync("A");
        var instance = Instance();
        _steam.Answer = _ => ScriptedSteam.Blocked();
        await RunAsync(instance);
        await ChangeAsync(db => db.Set<MarketplaceProduct>().Where(p => p.Id == product.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.SteamPriceAttemptedAt, Start.AddMinutes(1))));

        await AdvanceAsync(TimeSpan.FromHours(1));

        Assert.Equal(Start.AddMinutes(1), (await StateAsync(product)).AttemptedAt);
    }

    // ---------------- two instances, a run cut short ----------------

    [Fact]
    public async Task Two_Runs_At_Once_Never_Ask_For_The_Same_Product()
    {
        for (var i = 0; i < 7; i++) await ProductAsync($"P{i}");
        using var bothInside = new Barrier(2);
        _steam.Answer = _ =>
        {
            // The first request of each run waits for the other's: they do overlap.
            if (_steam.Asked.Count <= 2) bothInside.SignalAndWait(TimeSpan.FromSeconds(30));
            return ScriptedSteam.Price("$1");
        };

        await Task.WhenAll(
            Task.Run(() => RunAsync(Instance())),
            Task.Run(() => RunAsync(Instance(new SteamMarketRateLimiter(20, _clock)))));

        Assert.Equal(7, _steam.Asked.Count);
        Assert.Equal(7, _steam.Asked.Distinct().Count());
    }

    /// <summary>
    /// The lock between runs is lost (its database connection broke) and two runs
    /// overlap at every request: together they still stay within the rate, and a
    /// product stamped for a request that was not sent keeps its turn.
    /// </summary>
    [Fact]
    public async Task Two_Runs_At_Once_Stay_Within_The_Rate_Of_One()
    {
        await ChangeAsync(db =>
        {
            for (var i = 0; i < 60; i++) db.Add(MarketplaceSeed.Product($"P{i:D2}", p => p.SteamPrice = null));
            return Task.CompletedTask;
        });
        var asked = 0;
        for (var round = 0; round < 4; round++)
        {
            _steam.Forget();
            using var together = new Barrier(3);
            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
            {
                var instance = Instance(new SteamMarketRateLimiter(20, _clock));
                together.SignalAndWait(TimeSpan.FromSeconds(30));
                await RunAsync(instance);
            })));
            Assert.InRange(_steam.Asked.Count, 1, 7);
            asked += _steam.Asked.Count;
            await using var db = CreateContext();
            Assert.Equal(asked, await db.Set<MarketplaceProduct>().CountAsync(p => p.SteamPriceAttemptedAt != null));
            _clock.Advance(TimeSpan.FromMinutes(1));
        }
    }

    /// <summary>The process dies while Steam is being asked: the rest are read next, the lost one later.</summary>
    [Fact]
    public async Task A_Run_Cut_Short_Leaves_The_Rest_For_The_Next_And_Loses_Nothing()
    {
        for (var i = 0; i < 4; i++) await ProductAsync($"P{i}", 7m, fetchedHoursAgo: 90 - i);
        _steam.Answer = _ => _steam.Asked.Count == 2
            ? throw new InvalidOperationException("the process died")
            : ScriptedSteam.Price("$1");
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync());
        Assert.Equal(["P0", "P1"], _steam.Asked);

        _steam.Forget();
        _steam.Answer = _ => ScriptedSteam.Price("$1");
        await RunAsync();
        Assert.Equal(["P2", "P3"], _steam.Asked);

        await using (var db = CreateContext())
        {
            var lost = await db.Set<MarketplaceProduct>().SingleAsync(p => p.MarketHashName == "P1");
            Assert.Equal((7m, Start.AddHours(-89)), (lost.SteamPrice, lost.SteamPriceFetchedAt));
        }
        _clock.Advance(SteamPriceRules.RetryAfter + TimeSpan.FromSeconds(1));
        _steam.Forget();
        await RunAsync();
        Assert.Equal(["P1"], _steam.Asked);
    }

    // ---------------- P2P ----------------

    /// <summary>02 §24.2 — the P2P price check stays off however full the marketplace's prices are.</summary>
    [Fact]
    public async Task P2P_Has_No_Price_Check_After_The_Marketplace_Prices_Arrive()
    {
        const string name = "AK-47 | Redline (Field-Tested)";
        var product = await ProductAsync(name);
        await ChangeAsync(db => MarketplaceSeed.SetAsync(db, FraudPreCheckService.DeviationThresholdKey, "0.10"));
        await RunAsync();
        Assert.Equal(13.10m, (await StateAsync(product)).Price);

        await using var db = CreateContext();
        Assert.Empty(await db.Set<ItemPriceCache>().ToListAsync());
        // P2P's own chain as the host builds it while STEAM_MARKET_PROVIDER is "logging".
        var p2p = new FraudPreCheckService(db, new PriceServiceMarketPriceProvider(new PriceService(
            db, new LoggingSteamMarketPriceClient(NullLogger<LoggingSteamMarketPriceClient>.Instance),
            Mock.Of<IBackgroundJobScheduler>(), Options.Create(new SteamMarketSettings()), _clock,
            NullLogger<PriceService>.Instance)));
        var outcome = await p2p.EvaluateAsync(
            Guid.NewGuid(), name, StablecoinType.USDT, 1310m, Start, CancellationToken.None);

        Assert.Equal((null, null), (outcome.MarketPrice, outcome.FlagType));
        Assert.Single(_steam.Asked);
    }

    [Fact]
    public async Task A_Price_In_The_P2P_Cache_Is_Not_Used()
    {
        var product = await ProductAsync("A");
        await ChangeAsync(db =>
        {
            db.Add(new ItemPriceCache
            {
                Id = Guid.NewGuid(),
                MarketHashName = "A",
                MedianPrice = 777m,
                FetchedAt = Start,
                Source = ItemPriceSources.SteamMarket,
            });
            return Task.CompletedTask;
        });

        await RunAsync();

        Assert.Equal(13.10m, (await StateAsync(product)).Price);
        await using var db = CreateContext();
        Assert.Equal(777m, (await db.Set<ItemPriceCache>().SingleAsync()).MedianPrice);
    }

    // ---------------- the listings (T192) ----------------

    /// <summary>The price that has just come is compared in the same run; without a price to read, a run compares too.</summary>
    [Fact]
    public async Task A_Run_Compares_The_Listings_With_The_Prices_There_Are()
    {
        var late = await ListingAsync("A", steamPrice: null);
        var known = await ListingAsync("B", steamPrice: 5m);
        _steam.Answer = _ => ScriptedSteam.Price("$1.00");

        await RunAsync();

        Assert.Equal(["A"], _steam.Asked);
        await using var db = CreateContext();
        Assert.All(
            await db.Set<MarketplaceListing>().Where(l => l.Id == late || l.Id == known).ToListAsync(),
            l => Assert.Equal(MarketplaceListingStatus.IN_REVIEW, l.Status));
    }

    [Theory]
    [InlineData("marketplace.steam_price_enabled")]
    [InlineData("marketplace.enabled")]
    public async Task While_A_Switch_Is_Off_No_Listing_Is_Compared(string key)
    {
        var id = await ListingAsync("B", steamPrice: 5m);
        await ChangeAsync(db => MarketplaceSeed.SetAsync(db, key, "false"));

        await RunAsync();

        await using var db = CreateContext();
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await db.Set<MarketplaceListing>().SingleAsync(l => l.Id == id)).Status);
    }

    private async Task<Guid> ListingAsync(string name, decimal? steamPrice)
    {
        var product = await ProductAsync(name, steamPrice, steamPrice is null ? null : 1);
        var listing = default(MarketplaceListing)!;
        await ChangeAsync(async db =>
        {
            db.Attach(product);
            db.Add(listing = MarketplaceSeed.Listing(await MarketplaceSeed.SellerAsync(db), product));
        });
        return listing.Id;
    }

    // ---------------- log ----------------

    /// <summary>O7 — neither the seller nor the listing is in the log of a run that reads and fails.</summary>
    [Fact]
    public async Task The_Log_Names_No_Seller_And_No_Listing()
    {
        var product = MarketplaceSeed.Product("A", p => p.SteamPrice = null);
        var listing = default(MarketplaceListing)!;
        var publicId = Guid.Empty;
        await ChangeAsync(async db =>
        {
            var seller = await MarketplaceSeed.SellerAsync(db);
            publicId = (await db.Set<MarketplaceAccount>().SingleAsync(a => a.UserId == seller.Id)).PublicId;
            db.AddRange(product, listing = MarketplaceSeed.Listing(seller, product));
        });
        await ProductAsync("B");
        await ProductAsync("C", 1m, fetchedHoursAgo: 30); // tried before, so it comes last
        _steam.Answer = name => name switch
        {
            "A" => ScriptedSteam.Body("null", HttpStatusCode.InternalServerError),
            "B" => ScriptedSteam.Body("""{"success":false}"""),
            _ => ScriptedSteam.Blocked(),
        };

        await RunAsync();

        Assert.Equal(3, _steam.Asked.Count);
        var log = _log.Text;
        Assert.Contains(product.Id.ToString(), log); // the log is being read
        foreach (var secret in new[]
                 {
                     MarketplaceSeed.SteamIdPrefix, listing.Id.ToString(), listing.SellerId.ToString(),
                     publicId.ToString(), listing.ItemAssetId,
                 })
            Assert.DoesNotContain(secret, log, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------- helpers ----------------

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private static string Json(string price) => $$"""{"success":true,"median_price":"{{price}}"}""";

    /// <summary>One backend process: its own memory, the shared database and Steam.</summary>
    private ServiceProvider Instance(SteamMarketRateLimiter? shared = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(l => l.SetMinimumLevel(LogLevel.Trace).AddProvider(_log));
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton<IBackgroundJobScheduler>(_jobs);
        services.AddSingleton<ISteamMarketSpareCapacity>(shared ?? _shared);
        // The check of the listings (T192) reads the terms and opens reviews.
        services.AddScoped<ITransactionLimitsProvider, TransactionLimitsProvider>();
        services.AddScoped<ISettlementSettingsProvider, SettlementSettingsProvider>();
        services.AddScoped<IReputationThresholdsProvider, ReputationThresholdsProvider>();
        services.AddSingleton(_outbox.Object);
        services.AddMarketplaceModule();
        services.AddHttpClient(PricingRegistration.SteamClientName).ConfigurePrimaryHttpMessageHandler(() => _steam);
        services.AddDbContext<AppDbContext>(o => o.UseSqlServer(ConnectionString));
        var instance = services.BuildServiceProvider(validateScopes: true);
        _instances.Add(instance);
        return instance;
    }

    private async Task RunAsync(ServiceProvider? instance = null, Action<IServiceProvider>? call = null)
    {
        await using var scope = (instance ?? Instance()).CreateAsyncScope();
        if (call is null) await scope.ServiceProvider.GetRequiredService<MarketplacePriceCheckJob>().ExecuteAsync();
        else call(scope.ServiceProvider);
    }

    /// <summary>Lets time pass; delayed jobs that fall due run in a process of their own.</summary>
    private async Task AdvanceAsync(TimeSpan time)
    {
        _clock.Advance(time);
        foreach (var call in _jobs.TakeDue()) await RunAsync(call: call);
    }

    /// <summary>One run a minute until <paramref name="done"/>, at most for <paramref name="limit"/>.</summary>
    private async Task<int> MinutesUntilAsync(
        ServiceProvider instance, TimeSpan limit, Func<bool> done, Action<int>? everyMinute = null)
    {
        var minute = 0;
        for (; minute < limit.TotalMinutes && !done(); minute++)
        {
            everyMinute?.Invoke(minute);
            await RunAsync(instance);
            await AdvanceAsync(TimeSpan.FromMinutes(1));
        }
        return minute;
    }

    /// <summary>How many products whose name starts so were asked for.</summary>
    private int ReadOf(char first) => _steam.Asked.Where(name => name[0] == first).Distinct().Count();

    /// <summary>
    /// Two blocks, both over, both turns given back: the next request goes to "oldest",
    /// although "viewed" comes first in the usual order.
    /// </summary>
    private async Task<(ServiceProvider Instance, MarketplaceProduct Viewed)> BlockedTwiceAsync()
    {
        await ProductAsync("refused", 1m, fetchedHoursAgo: 90);
        await ProductAsync("oldest", 1m, fetchedHoursAgo: 80);
        await ProductAsync("older", 1m, fetchedHoursAgo: 70);
        var viewed = await ProductAsync("viewed", 1m, fetchedHoursAgo: 25);
        var instance = Instance();
        _steam.Answer = _ => ScriptedSteam.Blocked();
        await RunAsync(instance);
        await AdvanceAsync(TimeSpan.FromMinutes(5));
        View(instance, viewed);
        await RunAsync(instance);
        Assert.Equal(["refused", "viewed"], _steam.Asked);
        await AdvanceAsync(TimeSpan.FromMinutes(10));
        _steam.Forget();
        return (instance, viewed);
    }

    private async Task WaitingForCheckAsync(string name)
    {
        var product = await ProductAsync(name);
        await ChangeAsync(async db =>
        {
            db.Attach(product);
            db.Add(MarketplaceSeed.Listing(await MarketplaceSeed.SellerAsync(db), product));
        });
    }

    private static void View(ServiceProvider instance, params MarketplaceProduct[] products) =>
        instance.GetRequiredService<ViewedProducts>().Add([.. products.Select(p => p.Id)]);

    private async Task<MarketplaceProduct> ProductAsync(string name, decimal? price = null, double? fetchedHoursAgo = null)
    {
        var product = MarketplaceSeed.Product(name, p =>
        {
            p.SteamPrice = price;
            p.SteamPriceFetchedAt = p.SteamPriceAttemptedAt =
                fetchedHoursAgo is { } hours ? Start.AddHours(-hours) : null;
        });
        await ChangeAsync(db =>
        {
            db.Add(product);
            return Task.CompletedTask;
        });
        return product;
    }

    private async Task<(decimal? Price, DateTime? FetchedAt, DateTime? AttemptedAt)> StateAsync(MarketplaceProduct product)
    {
        await using var db = CreateContext();
        var row = await db.Set<MarketplaceProduct>().SingleAsync(p => p.Id == product.Id);
        return (row.SteamPrice, row.SteamPriceFetchedAt, row.SteamPriceAttemptedAt);
    }

    /// <summary>Hangfire's storage: what the job and the price page put there, for the test to run.</summary>
    private sealed class FakeScheduler(TimeProvider clock) : IBackgroundJobScheduler
    {
        private readonly List<(DateTimeOffset Due, Action<IServiceProvider> Call)> _delayed = [];

        public Queue<Action<IServiceProvider>> Queued { get; } = [];

        public List<Action<IServiceProvider>> TakeDue()
        {
            var due = _delayed.Where(j => j.Due <= clock.GetUtcNow()).ToList();
            foreach (var job in due) _delayed.Remove(job);
            return [.. due.Select(j => j.Call)];
        }

        public string Schedule<T>(Expression<Action<T>> methodCall, TimeSpan delay)
        {
            _delayed.Add((clock.GetUtcNow() + delay, Call(methodCall)));
            return "delayed";
        }

        public string Enqueue<T>(Expression<Action<T>> methodCall)
        {
            Queued.Enqueue(Call(methodCall));
            return "queued";
        }

        public bool Delete(string jobId) => throw new NotSupportedException();

        public void AddOrUpdateRecurring<T>(string jobId, Expression<Action<T>> methodCall, string cronExpression) =>
            throw new NotSupportedException();

        private static Action<IServiceProvider> Call<T>(Expression<Action<T>> call)
        {
            var compiled = call.Compile();
            return services => compiled((T)services.GetService(typeof(T))!);
        }
    }

    private sealed class CapturingLog : ILoggerProvider, ILogger
    {
        private readonly List<string> _lines = [];

        public string Text
        {
            get { lock (_lines) return string.Join('\n', _lines); }
        }

        public ILogger CreateLogger(string categoryName) =>
            // EF's own command log (parameters are hidden there) is not this task's.
            categoryName.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                ? NullLogger.Instance
                : this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_lines) _lines.Add($"{formatter(state, exception)} {exception}");
        }

        public void Dispose() { }
    }
}
