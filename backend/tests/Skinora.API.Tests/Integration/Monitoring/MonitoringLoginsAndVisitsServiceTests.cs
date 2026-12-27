using Skinora.API.Services.AdminMonitoring;

using Skinora.Platform.Application.Visits;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;

namespace Skinora.API.Tests.Integration.Monitoring;

/// <summary>T172s — <c>/admin/monitoring/logins</c> and <c>/visits*</c> (07 §9.36).</summary>
[Trait("Category", "Integration")]
public class MonitoringLoginsAndVisitsServiceTests : MonitoringTestBase
{
    // ---------- logins ----------

    private async Task<LoginsResponse> LoginsAsync(
        LoginOutcome? outcome = null, LoginRejectionReason? reason = null, string? search = null,
        string? country = null, int page = 1, int pageSize = 20) =>
        await new MonitoringLoginsService(Context).ListAsync(
            new LoginsQuery(LastDay, outcome, reason, search, country, page, pageSize), default);

    [Fact]
    public async Task Logins_Empty()
    {
        var result = await LoginsAsync();

        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalCount);
        Assert.Equal((0, 0, 0, 0, 0), (result.Summary.Success, result.Summary.Rejected,
            result.Summary.DistinctUsers, result.Summary.DistinctIps, result.Summary.Vpn));
    }

    [Fact]
    public async Task Logins_JoinBothOutcomes_FilterAndSummarise()
    {
        var ali = await UserAsync("Ali_1");
        var veli = await UserAsync("Veli%2");
        await AddAsync(
            Login(ali, Ago(1), "10.1.1.1", "TR", vpn: true), Login(ali, Ago(2), "10.1.1.2", "DE"),
            Login(veli, Ago(3), "10.1.1.1", "TR"), Login(veli, Ago(30), "10.1.1.7", "TR"),
            Rejection(Ago(1.5), LoginRejectionReason.AGE_BLOCKED, "10.9.9.9", veli.SteamId, veli.Id, "TR"),
            Rejection(Ago(2.5), LoginRejectionReason.AUTH_FAILED, "10.9.9.9"),
            Rejection(Ago(3.5), LoginRejectionReason.AUTH_FAILED, "10.9.9.8"));

        var all = await LoginsAsync();
        Assert.Equal(6, all.TotalCount);
        Assert.Equal(
            [Ago(1), Ago(1.5), Ago(2), Ago(2.5), Ago(3), Ago(3.5)], all.Items.Select(i => i.OccurredAt));
        Assert.Equal(["S", "R", "S", "R", "S", "R"], all.Items.Select(i => i.Id[..1]));

        var first = all.Items[0];
        Assert.Equal(
            (LoginOutcome.SUCCESS, null, ali.SteamId, "Chrome · Windows", true),
            (first.Outcome, first.Reason, first.SteamId, first.Device, first.IsVpn));
        var refused = all.Items[1];
        Assert.Equal(
            (LoginOutcome.REJECTED, LoginRejectionReason.AGE_BLOCKED, "Veli%2", null),
            (refused.Outcome, refused.Reason, refused.User!.DisplayName, refused.IsVpn));

        var summary = all.Summary;
        Assert.Equal((3, 3, 2, 4, 1), (summary.Success, summary.Rejected, summary.DistinctUsers, summary.DistinctIps, summary.Vpn));
        Assert.Equal(
            [new(LoginRejectionReason.AUTH_FAILED, 2), new(LoginRejectionReason.AGE_BLOCKED, 1)], summary.ByReason);
        Assert.Equal([new("TR", 3), new(null, 2), new("DE", 1)], summary.ByCountry);
        Assert.Equal([new("10.9.9.9", 2, Ago(1.5)), new("10.9.9.8", 1, Ago(3.5))], summary.TopRejectedIps);

        Assert.Equal(3, (await LoginsAsync(LoginOutcome.SUCCESS)).TotalCount);
        var rejected = await LoginsAsync(LoginOutcome.REJECTED);
        Assert.Equal((3, 3), (rejected.TotalCount, rejected.Summary.Success)); // the summary keeps the whole picture
        Assert.Equal(2, (await LoginsAsync(reason: LoginRejectionReason.AUTH_FAILED)).TotalCount);
        Assert.Equal(1, (await LoginsAsync(country: "DE")).TotalCount);

        Assert.Equal(2, (await LoginsAsync(search: ali.SteamId)).TotalCount);
        Assert.Equal(2, (await LoginsAsync(search: "10.9.9.9")).TotalCount);
        Assert.Equal(2, (await LoginsAsync(search: "veli")).TotalCount);
        // LIKE wildcards are text here.
        Assert.Equal(2, (await LoginsAsync(search: "i%2")).TotalCount);
        Assert.Equal(2, (await LoginsAsync(search: "i_1")).TotalCount);
        Assert.Equal(0, (await LoginsAsync(search: "%")).Items.Count(i => i.User?.DisplayName == "Ali_1"));
    }

    [Fact]
    public async Task Logins_PagesCoverEverythingOnce_WhenTheInstantIsTheSame()
    {
        var user = await UserAsync("User");
        await AddAsync([.. Enumerable.Range(0, 5).SelectMany(_ => new object[] { Login(user, Ago(1)), Rejection(Ago(1)) })]);

        var ids = new List<string>();
        for (var page = 1; page <= 4; page++) ids.AddRange((await LoginsAsync(page: page, pageSize: 3)).Items.Select(i => i.Id));

        Assert.Equal(10, ids.Count);
        Assert.Equal(10, ids.Distinct().Count());
        Assert.Empty((await LoginsAsync(page: 5, pageSize: 3)).Items);
    }

    // ---------- visits ----------

    private MonitoringVisitsService Visits() => new(Context, new MonitoringActivityService(Context), Clock);

    private static VisitSessionsQuery Sessions(
        string? steamId = null, VisitIdentityFilter identity = VisitIdentityFilter.ALL, Guid? transactionId = null,
        bool? hasErrors = null, int page = 1, int pageSize = 20) =>
        new(LastDay, steamId, identity, transactionId, hasErrors, page, pageSize);

    [Fact]
    public async Task Visits_Empty()
    {
        var summary = await Visits().SummaryAsync(LastDay, default);

        Assert.Equal((0, 0, 0, 0, 0), (summary.TotalViews, summary.DailyVisitors, summary.AuthenticatedViews,
            summary.TotalVisits, summary.KnownVisits));
        Assert.Null(summary.AverageDurationSeconds);
        Assert.Null(summary.AverageActiveSeconds);
        Assert.Equal(25, summary.Series.Count);
        Assert.Empty(summary.ExitPages);
        Assert.Empty((await Visits().ListSessionsAsync(Sessions(), default)).Items);
        Assert.Null(await Visits().GetSessionAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task Visits_Summary_CountsViewsPeopleAndExits()
    {
        var ali = await UserAsync("Ali");
        var known = NewVisit(Ago(3), ali, "a");
        known.LastSeenAt = Ago(3).AddSeconds(100);
        known.ActiveSeconds = 60;
        known.EndedAt = known.LastSeenAt;
        known.EndReason = VisitEndReason.CLOSED;
        known.ReferrerHost = "google.com";
        var anonymous = NewVisit(Ago(2), null, "b"); // silent since: lost
        anonymous.LastSeenAt = Ago(2).AddSeconds(50);
        anonymous.ActiveSeconds = 20;
        anonymous.DeviceType = VisitDeviceType.MOBILE;
        anonymous.CountryCode = null;
        var current = NewVisit(Now.AddMinutes(-1), null, "b"); // still here: has not left from anywhere
        await AddAsync(known, anonymous, current);
        await AddAsync(
            Step(known, 0, VisitEventKind.PAGE_VIEW), Step(known, 10, VisitEventKind.PAGE_VIEW, "/dashboard"),
            Step(known, 20, VisitEventKind.ACTION, "/dashboard", "SIGN_OUT"),
            Step(known, 30, VisitEventKind.ERROR, "/dashboard", detail: "TIMEOUT"),
            Step(anonymous, 0, VisitEventKind.PAGE_VIEW), Step(anonymous, 5, VisitEventKind.PAGE_VIEW),
            Step(current, 0, VisitEventKind.PAGE_VIEW, "/support"));

        var s = await Visits().SummaryAsync(LastDay, default);

        Assert.Equal((5, 2, 2, 3, 1), (s.TotalViews, s.DailyVisitors, s.AuthenticatedViews, s.TotalVisits, s.KnownVisits));
        Assert.Equal((50, 27), (s.AverageDurationSeconds, s.AverageActiveSeconds));
        Assert.Equal(5, s.Series.Sum(p => p.Views));
        Assert.Equal((2, 1), s.Series.Where(p => p.BucketStart == Ago(3.5)).Select(p => (p.Views, p.Visitors)).Single());
        Assert.Equal([new("/", 3, 2), new("/dashboard", 1, 1), new("/support", 1, 1)], s.TopPages);
        Assert.Equal([new(null, 3), new("google.com", 2)], s.Referrers);
        Assert.Equal([new(VisitDeviceType.DESKTOP, 3), new(VisitDeviceType.MOBILE, 2)], s.Devices);
        Assert.Equal([new("TR", 3), new(null, 2)], s.Countries);
        Assert.Equal([new("tr", 5)], s.Locales);
        Assert.Equal([new("SIGN_OUT", 1)], s.TopActions);
        Assert.Equal([new("TIMEOUT", 1)], s.TopErrors);
        Assert.Equal([new("/", 1), new("/dashboard", 1)], s.ExitPages);
    }

    [Fact]
    public async Task Sessions_FilterPageAndNumberTheVisits()
    {
        var ali = await UserAsync("Ali");
        var transactionId = Guid.NewGuid();
        var beforeRange = NewVisit(Ago(100), ali);
        var second = NewVisit(Ago(5), ali);
        second.ErrorCount = 1;
        var third = NewVisit(Now.AddSeconds(-90), ali);
        var hidden = NewVisit(Now.AddMinutes(-20));
        hidden.IsForeground = false;
        await AddAsync(beforeRange, second, third, hidden);
        await AddAsync(
            Step(second, 0, VisitEventKind.PAGE_VIEW),
            Step(second, 5, VisitEventKind.PAGE_VIEW, "/transactions/[id]", transactionId: transactionId),
            Step(second, 9, VisitEventKind.LEFT, "/dashboard", detail: "CLOSED"));

        async Task<IEnumerable<Guid>> Ids(VisitSessionsQuery q) =>
            (await Visits().ListSessionsAsync(q, default)).Items.Select(v => v.Id);

        var all = await Visits().ListSessionsAsync(Sessions(), default);
        Assert.Equal(3, all.TotalCount);
        Assert.Equal([third.Id, hidden.Id, second.Id], all.Items.Select(v => v.Id));
        Assert.Equal([3, null, 2], all.Items.Select(v => v.VisitNumber));
        Assert.Equal(
            [VisitPresence.ACTIVE, VisitPresence.BACKGROUND, VisitPresence.ENDED], all.Items.Select(v => v.Presence));
        var ended = all.Items[2];
        // No end was ever written; the rule says so while reading.
        Assert.Equal((VisitEndReason.LOST, second.LastSeenAt), (ended.EndReason, ended.EndedAt));
        Assert.Equal("/transactions/[id]", ended.ExitRouteKey);
        Assert.Equal("Ali", ended.User!.DisplayName);

        Assert.Equal([third.Id, second.Id], await Ids(Sessions(steamId: ali.SteamId)));
        Assert.Empty(await Ids(Sessions(steamId: "76561198999999998")));
        Assert.Equal([third.Id, second.Id], await Ids(Sessions(identity: VisitIdentityFilter.KNOWN)));
        Assert.Equal([hidden.Id], await Ids(Sessions(identity: VisitIdentityFilter.ANONYMOUS)));
        Assert.Equal([second.Id], await Ids(Sessions(transactionId: transactionId)));
        Assert.Equal([second.Id], await Ids(Sessions(hasErrors: true)));
        Assert.Equal([third.Id, hidden.Id], await Ids(Sessions(hasErrors: false)));
        Assert.Equal([second.Id], await Ids(Sessions(page: 2, pageSize: 2)));
    }

    [Fact]
    public async Task Session_Timeline_MixesStepsWithWhatTheAccountDid()
    {
        var ali = await UserAsync("Ali");
        var other = await UserAsync("Other");
        var transaction = await TransactionAsync(ali, Ago(3).AddSeconds(40));
        var visit = NewVisit(Ago(3), ali);
        visit.LastSeenAt = Ago(3).AddSeconds(100);
        visit.EndedAt = visit.LastSeenAt;
        visit.EndReason = VisitEndReason.CLOSED;
        await AddAsync(visit);
        await AddAsync(
            Step(visit, 0, VisitEventKind.PAGE_VIEW),
            Step(visit, 10, VisitEventKind.ACTION, "/", "SIGN_IN_STEAM"),
            Step(visit, 30, VisitEventKind.PAGE_VIEW, "/transactions/[id]", transactionId: transaction.Id),
            Login(ali, visit.StartedAt.AddSeconds(20)),
            Login(ali, visit.LastSeenAt.AddMinutes(1)),   // written a moment after the last sign
            Login(ali, visit.LastSeenAt.AddMinutes(3)),   // another visit's
            Login(ali, visit.StartedAt.AddSeconds(-1)),
            Login(other, visit.StartedAt.AddSeconds(20)));
        await HistoryAsync(transaction, null, TransactionStatus.CREATED, visit.StartedAt.AddSeconds(40), ActorType.USER, ali.Id);
        await HistoryAsync(transaction, TransactionStatus.CREATED, TransactionStatus.ACCEPTED,
            visit.StartedAt.AddSeconds(50), ActorType.USER, other.Id);

        var session = await Visits().GetSessionAsync(visit.Id, default);

        Assert.NotNull(session);
        Assert.Equal((visit.Id, 100, VisitPresence.ENDED), (session.Id, session.DurationSeconds, session.Presence));
        Assert.Equal(
            [
                (TimelineSource.SITE, VisitEventKind.PAGE_VIEW, null),
                (TimelineSource.SITE, VisitEventKind.ACTION, null),
                (TimelineSource.SYSTEM, null, ActivityType.LOGIN),
                (TimelineSource.SITE, VisitEventKind.PAGE_VIEW, null),
                (TimelineSource.SYSTEM, null, ActivityType.TRANSACTION_STATUS),
                (TimelineSource.SYSTEM, (VisitEventKind?)null, (ActivityType?)ActivityType.LOGIN),
            ],
            session.Timeline.Select(t => (t.Source, t.Kind, t.Activity?.Type)));
        // Time on a page runs to the next page, not to the next click; unknown for the last.
        Assert.Equal([30, null, null, null, null, null], session.Timeline.Select(t => t.DurationSeconds));
        Assert.Equal(("AK-47 | Redline", transaction.Id),
            (session.Timeline[3].TransactionItemName, session.Timeline[3].TransactionId));
    }

    [Fact]
    public async Task Session_OfAnUnknownVisitor_HasNoSystemRows()
    {
        var ali = await UserAsync("Ali");
        var visit = NewVisit(Ago(3));
        await AddAsync(visit, Login(ali, Ago(3)));
        // The id a browser reported need not exist.
        await AddAsync(Step(visit, 1, VisitEventKind.PAGE_VIEW, "/transactions/[id]", transactionId: Guid.NewGuid()));

        var session = await Visits().GetSessionAsync(visit.Id, default);

        var step = Assert.Single(session!.Timeline);
        Assert.NotNull(step.TransactionId);
        Assert.Null(step.TransactionItemName);
        Assert.Null(session.VisitNumber);
    }
}
