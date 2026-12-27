using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.API.Retention;
using Skinora.API.Services.Telemetry;
using Skinora.Platform.Application.Visits;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Monitoring;

/// <summary>T172s — how reported signs become visits (06 §3.28–§3.29, design additions 1 and 2).</summary>
[Trait("Category", "Integration")]
public class VisitRecorderTests : MonitoringTestBase
{
    private const string Chrome =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private const string Ip = "203.0.113.77";

    private readonly FakeStore _store = new();
    private readonly CountingLogger _log = new();
    private readonly Guid _browser = Guid.NewGuid();

    private static VisitSign Sign(
        VisitEventKind? kind = VisitEventKind.PAGE_VIEW, string routeKey = "/", string? detail = null, int ageMs = 0) =>
        new(kind, kind is null ? string.Empty : routeKey, null, null, detail, ageMs);

    private Task SendAsync(User? user, params VisitSign[] signs) => SendAsync(user, _browser, Chrome, signs);

    private Task SendAsync(User? user, Guid browser, string userAgent, params VisitSign[] signs) =>
        SendFromAsync(Ip, user, browser, userAgent, signs);

    private async Task SendFromAsync(
        string ip, User? user, Guid browser, string userAgent, params VisitSign[] signs)
    {
        await using var db = CreateContext();
        await new VisitRecorder(db, _store, Clock, _log).RecordAsync(
            new VisitEventBatch(browser, "tr", "google.com", signs),
            new VisitCaller(user?.Id, ip, userAgent, "TR", "skinora.test"),
            default);
    }

    private async Task<List<Visit>> VisitsAsync()
    {
        await using var db = CreateContext();
        return await db.Set<Visit>().AsNoTracking().Include(v => v.Events).OrderBy(v => v.StartedAt).ToListAsync();
    }

    // ---------- who ----------

    [Fact]
    public async Task AnonymousVisit_IsBound_OnTheFirstSignedInEvent()
    {
        var ali = await UserAsync("Ali");
        await SendAsync(null, Sign());
        Assert.Null(Assert.Single(await VisitsAsync()).UserId);

        Clock.Advance(TimeSpan.FromSeconds(30));
        await SendAsync(ali, Sign(routeKey: "/dashboard"));

        var visit = Assert.Single(await VisitsAsync());
        Assert.Equal(ali.Id, visit.UserId);
        Assert.Equal((2, "/", 30), (visit.PageViewCount, visit.EntryRouteKey, visit.ActiveSeconds));
        Assert.Equal(2, visit.Events.Count);

        // An expired token makes a request anonymous; the visit stays Ali's.
        await SendAsync(null, Sign(routeKey: "/support"));
        visit = Assert.Single(await VisitsAsync());
        Assert.Equal((ali.Id, 3), (visit.UserId, visit.PageViewCount));
    }

    [Fact]
    public async Task TwoAccounts_UnderOneBrowserId_NeverMix()
    {
        var ali = await UserAsync("Ali");
        var veli = await UserAsync("Veli");
        await SendAsync(ali, Sign(routeKey: "/dashboard"));
        Clock.Advance(TimeSpan.FromSeconds(5));
        await SendAsync(veli, Sign(routeKey: "/profile"));
        Clock.Advance(TimeSpan.FromSeconds(5));
        await SendAsync(ali, Sign(routeKey: "/settings"));

        var visits = await VisitsAsync();
        Assert.Equal([ali.Id, veli.Id], visits.Select(v => v.UserId!.Value));
        Assert.Equal(["/dashboard", "/settings"], visits[0].Events.OrderBy(e => e.Id).Select(e => e.RouteKey));
        Assert.Equal(["/profile"], visits[1].Events.Select(e => e.RouteKey));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentFirstRequests_MakeOneVisit(bool signedIn)
    {
        var user = signedIn ? await UserAsync("Ali") : null;

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => SendAsync(user, Sign()))));

        var visit = Assert.Single(await VisitsAsync());
        Assert.Equal((6, 6), (visit.PageViewCount, visit.Events.Count));
        Assert.Equal(0, _log.Problems);
    }

    [Fact]
    public async Task AnonymousAndSignedInTwins_AreMerged()
    {
        var ali = await UserAsync("Ali");
        var anonymous = NewVisit(Now.AddSeconds(-20));
        anonymous.ClientVisitId = _browser;
        anonymous.PageViewCount = 1;
        anonymous.EntryRouteKey = "/support";
        anonymous.ActiveSeconds = 200;
        var own = NewVisit(Now.AddSeconds(-10), ali);
        own.ClientVisitId = _browser;
        own.PageViewCount = 1;
        own.ActiveSeconds = 90;
        await AddAsync(anonymous, own);
        await AddAsync(Step(anonymous, 0, VisitEventKind.PAGE_VIEW, "/support"), Step(own, 0, VisitEventKind.PAGE_VIEW));

        await SendAsync(ali, Sign(routeKey: "/dashboard"));

        var visit = Assert.Single(await VisitsAsync());
        Assert.Equal((own.Id, 3, 3, "/support", Now.AddSeconds(-20)),
            (visit.Id, visit.PageViewCount, visit.Events.Count, visit.EntryRouteKey, visit.StartedAt));
        // The same minutes in two tabs: the longer one (plus the ten seconds since), not the sum.
        Assert.Equal(210, visit.ActiveSeconds);
    }

    [Fact]
    public async Task TokenOfADeletedAccount_CountsAsAnonymous()
    {
        var ali = await UserAsync("Ali");
        await using (var db = CreateContext())
            await db.Set<User>().Where(u => u.Id == ali.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDeleted, true));

        await SendAsync(ali, Sign());

        Assert.Null(Assert.Single(await VisitsAsync()).UserId);
    }

    // ---------- when ----------

    [Fact]
    public async Task Heartbeat_WritesNoRow_OnlyTheClocks()
    {
        await SendAsync(null, Sign(kind: null));
        Assert.Empty(await VisitsAsync()); // a sign of life alone starts nothing

        await SendAsync(null, Sign());
        Clock.Advance(TimeSpan.FromSeconds(30));
        await SendAsync(null, Sign(kind: null));

        var visit = Assert.Single(await VisitsAsync());
        Assert.Single(visit.Events);
        Assert.Equal((Now.AddSeconds(30), 30), (visit.LastSeenAt, visit.ActiveSeconds));
    }

    [Fact]
    public async Task Reload_SecondTab_AndTenMinutesAtSteam_StayInTheSameVisit()
    {
        var ali = await UserAsync("Ali");
        await SendAsync(null, Sign());
        // Reload.
        await SendAsync(null, Sign(VisitEventKind.LEFT, detail: "CLOSED"));
        Clock.Advance(TimeSpan.FromSeconds(2));
        await SendAsync(null, Sign());
        // A second tab opens, the first one closes (which the browser does not report).
        await SendAsync(null, Sign(routeKey: "/support"));
        Clock.Advance(TimeSpan.FromSeconds(30));
        await SendAsync(null, Sign(kind: null));
        // Off to Steam and back, signed in.
        await SendAsync(null, Sign(VisitEventKind.LEFT, detail: "STEAM"));
        Clock.Advance(TimeSpan.FromMinutes(10));
        await SendAsync(ali, Sign(routeKey: "/auth/callback"));

        var visit = Assert.Single(await VisitsAsync());
        Assert.Equal((ali.Id, null, null), (visit.UserId, visit.EndedAt, visit.EndReason));
        Assert.Equal(4, visit.PageViewCount);
    }

    [Fact]
    public async Task SignOut_AndThirtyOneSilentMinutes_StartANewVisit_EvenUnderTheOldId()
    {
        var ali = await UserAsync("Ali");
        await SendAsync(ali, Sign());
        Clock.Advance(TimeSpan.FromSeconds(10));
        await SendAsync(ali, Sign(VisitEventKind.LEFT, detail: "LOGGED_OUT"));
        Clock.Advance(TimeSpan.FromSeconds(10));
        await SendAsync(null, Sign(routeKey: "/support"));

        var visits = await VisitsAsync();
        Assert.Equal(2, visits.Count);
        Assert.Equal((ali.Id, VisitEndReason.LOGGED_OUT), (visits[0].UserId, visits[0].EndReason));
        // Whoever comes after the sign-out is not Ali until proven.
        Assert.Null(visits[1].UserId);

        await SendAsync(null, Sign(VisitEventKind.HIDDEN));
        Clock.Advance(TimeSpan.FromMinutes(31));
        await SendAsync(null, Sign(VisitEventKind.RETURNED), Sign());

        visits = await VisitsAsync();
        Assert.Equal(3, visits.Count);
        Assert.Equal(2, visits[2].Events.Count);
        Assert.Equal(Now.AddSeconds(20).AddMinutes(31), visits[2].StartedAt);
    }

    [Fact]
    public async Task ClosedAndReopenedLater_ComesWithANewId_AndIsANewVisit()
    {
        await SendAsync(null, Sign());
        await SendAsync(null, Sign(VisitEventKind.LEFT, detail: "CLOSED"));
        Clock.Advance(TimeSpan.FromMinutes(3));
        await SendAsync(null, Guid.NewGuid(), Chrome, Sign());

        var visits = await VisitsAsync();
        Assert.Equal([VisitEndReason.CLOSED, null], visits.Select(v => v.EndReason));
        // The same person on the same day all the same.
        Assert.Equal(visits[0].VisitorKey, visits[1].VisitorKey);
    }

    [Fact]
    public async Task SignOutInsideABatch_SplitsIt()
    {
        await SendAsync(null,
            Sign(ageMs: 3000), Sign(VisitEventKind.LEFT, detail: "LOGGED_OUT", ageMs: 2000),
            Sign(routeKey: "/auth/login", ageMs: 1000));

        var visits = await VisitsAsync();
        Assert.Equal(["/", "/auth/login"], visits.Select(v => v.EntryRouteKey));
        Assert.Equal(Now.AddSeconds(-1), visits[1].StartedAt);
    }

    // ---------- what is not kept ----------

    [Fact]
    public async Task IpAndUserAgent_AreInNoColumn()
    {
        await SendAsync(null, Sign(), Sign(VisitEventKind.ERROR, detail: "TIMEOUT"));

        var visit = Assert.Single(await VisitsAsync());
        await using var db = CreateContext();
        var texts = new object[] { visit }.Concat(visit.Events)
            .SelectMany(e => db.Entry(e).Properties.Select(p => p.CurrentValue?.ToString() ?? string.Empty))
            .ToList();
        Assert.Contains("Chrome · Windows", texts);
        Assert.All(texts, text =>
        {
            Assert.DoesNotContain(Ip, text);
            Assert.DoesNotContain("Mozilla", text);
            Assert.DoesNotContain(_store.Salts.Values.Single(), text);
        });
        Assert.Matches("^[0-9a-f]{32}$", visit.VisitorKey);
    }

    [Fact]
    public async Task VisitorKey_ChangesEveryDay()
    {
        await SendAsync(null, Sign());
        Clock.Advance(TimeSpan.FromDays(1));
        await SendAsync(null, Guid.NewGuid(), Chrome, Sign());

        var keys = (await VisitsAsync()).Select(v => v.VisitorKey).ToList();
        Assert.NotEqual(keys[0], keys[1]);
    }

    [Fact]
    public async Task RedisDown_RecordsNothing_AndDoesNotThrow()
    {
        _store.IsDown = true;

        await SendAsync(null, Sign());

        Assert.Empty(await VisitsAsync());
        Assert.Equal(1, _log.Problems);
    }

    [Fact]
    public async Task Robots_AreNotRecorded()
    {
        await SendAsync(null, _browser, "Mozilla/5.0 (compatible; Googlebot/2.1)", Sign());

        Assert.Empty(await VisitsAsync());
    }

    [Fact]
    public async Task DailyCap_StopsStepsAndWarnsOnce()
    {
        await using (var db = CreateContext())
        {
            await db.Set<SystemSetting>().Where(s => s.Key == VisitRecorder.DailyCapKey)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, "3"));
        }

        await SendAsync(null, Sign(), Sign());
        await SendAsync(null, Sign(), Sign());
        await SendAsync(null, Sign(), Sign());

        Assert.Equal(3, Assert.Single(await VisitsAsync()).Events.Count);
        Assert.Equal(1, _log.Problems);
    }

    [Fact]
    public async Task OneAddress_CannotUseUpTheDayForEverybody()
    {
        const int cap = 40_000;
        const int share = cap / VisitRecorder.SourceShareDivisor;
        await using (var db = CreateContext())
        {
            await db.Set<SystemSetting>().Where(s => s.Key == VisitRecorder.DailyCapKey)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, cap.ToString()));
        }
        _store.UseUpAllSourcesTo(share - 1);

        await SendAsync(null, Sign(), Sign(), Sign());
        await SendAsync(null, Sign());

        Assert.Single(Assert.Single(await VisitsAsync()).Events);
        Assert.Equal(1, _log.Problems);
        // What the share refused did not touch the common counter.
        Assert.Equal(1, _store.CommonEvents);
    }

    [Fact]
    public async Task OneIPv6Line_IsOneSource()
    {
        await SendFromAsync("2001:db8:1:2::1", null, _browser, Chrome, Sign());
        await SendFromAsync("2001:db8:1:2:ffff::9", null, _browser, Chrome, Sign());
        Assert.Equal(1, _store.SourceCount);

        await SendFromAsync("2001:db8:1:3::1", null, _browser, Chrome, Sign());
        Assert.Equal(2, _store.SourceCount);
    }

    [Fact]
    public async Task OneVisit_KeepsAtMostAThousandSteps_ButItsClockRuns()
    {
        var visit = NewVisit(Now.AddSeconds(-10));
        visit.ClientVisitId = _browser;
        await AddAsync(visit);
        await AddAsync([.. Enumerable.Range(0, 999).Select(_ => (object)Step(visit, 0, VisitEventKind.PAGE_VIEW))]);

        await SendAsync(null, Sign(), Sign(), Sign());

        var stored = Assert.Single(await VisitsAsync());
        Assert.Equal((1000, 1, Now), (stored.Events.Count, stored.PageViewCount, stored.LastSeenAt));
    }

    [Fact]
    public async Task OwnHost_IsNotAReferrer()
    {
        await using var db = CreateContext();
        await new VisitRecorder(db, _store, Clock, _log).RecordAsync(
            new VisitEventBatch(_browser, "tr", "skinora.test", [Sign()]),
            new VisitCaller(null, Ip, Chrome, null, "skinora.test"), default);

        Assert.Null(Assert.Single(await VisitsAsync()).ReferrerHost);
    }

    // ---------- account deletion and retention ----------

    [Fact]
    public async Task DeletedAccount_IsUnlinked_AndItsBrowserIdRetired()
    {
        var ali = await UserAsync("Ali");
        await SendAsync(ali, Sign());
        await SendAsync(await UserAsync("Veli"), Guid.NewGuid(), Chrome, Sign());

        await using (var db = CreateContext())
            Assert.Equal(1, await new VisitAccountAnonymizer(db).AnonymizeAsync(ali.Id, default));

        var visits = await VisitsAsync();
        Assert.Equal(1, visits.Count(v => v.UserId is null));
        // The next request of that browser must not land in the unlinked visit.
        await SendAsync(null, Sign());
        Assert.Equal(3, (await VisitsAsync()).Count);
    }

    [Fact]
    public async Task NightlyJob_EndsSilentVisits_AndDeletesOldOnesWithTheirSteps()
    {
        var old = NewVisit(Now.AddDays(-181));
        var kept = NewVisit(Now.AddDays(-179));
        var hidden = NewVisit(Now.AddHours(-1));
        hidden.IsForeground = false;
        var alive = NewVisit(Now.AddSeconds(-30));
        var inBackground = NewVisit(Now.AddMinutes(-29));
        inBackground.IsForeground = false;
        await AddAsync(old, kept, hidden, alive, inBackground);
        await AddAsync(Step(old, 0, VisitEventKind.PAGE_VIEW), Step(kept, 0, VisitEventKind.PAGE_VIEW));

        async Task<int> RunAsync()
        {
            await using var db = CreateContext();
            return await new VisitRetentionJob(db, Clock, NullLogger<VisitRetentionJob>.Instance).ExecuteAsync(default);
        }
        Assert.Equal(1, await RunAsync());

        var visits = (await VisitsAsync()).ToDictionary(v => v.Id);
        Assert.Equal(4, visits.Count);
        Assert.Single(visits[kept.Id].Events);
        Assert.Equal((VisitEndReason.LOST, kept.LastSeenAt), (visits[kept.Id].EndReason, visits[kept.Id].EndedAt));
        Assert.Equal(VisitEndReason.IDLE, visits[hidden.Id].EndReason);
        Assert.Null(visits[alive.Id].EndedAt);
        Assert.Null(visits[inBackground.Id].EndedAt);

        await using (var db = CreateContext())
        {
            await db.Set<SystemSetting>().Where(s => s.Key == VisitRetentionJob.RetentionDaysKey)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, "30"));
        }
        Assert.Equal(1, await RunAsync());
        await using (var db = CreateContext()) Assert.Equal(0, await db.Set<VisitEvent>().CountAsync());
    }

    private sealed class FakeStore : IVisitTelemetryStore
    {
        private readonly object _lock = new();
        private readonly Dictionary<string, long> _bySource = [];
        private long _startOfSource;

        public int SourceCount => _bySource.Count;
        public long CommonEvents { get; private set; }
        public void UseUpAllSourcesTo(long count) => _startOfSource = count;
        public bool IsDown { get; set; }
        public Dictionary<DateOnly, string> Salts { get; } = [];

        public Task<string> GetOrCreateDailySaltAsync(DateOnly day)
        {
            if (IsDown) throw new InvalidOperationException("redis is down");
            lock (_lock)
            {
                if (!Salts.TryGetValue(day, out var salt)) Salts[day] = salt = Guid.NewGuid().ToString("N");
                return Task.FromResult(salt);
            }
        }

        public Task<long> AddDailyEventsAsync(DateOnly day, int count, string? source = null)
        {
            if (IsDown) throw new InvalidOperationException("redis is down");
            lock (_lock)
            {
                if (source is null) return Task.FromResult(CommonEvents += count);
                return Task.FromResult(
                    _bySource[source] = _bySource.GetValueOrDefault(source, _startOfSource) + count);
            }
        }
    }

    private sealed class CountingLogger : ILogger<VisitRecorder>
    {
        private int _problems;

        public int Problems => _problems;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning) Interlocked.Increment(ref _problems);
        }
    }
}
