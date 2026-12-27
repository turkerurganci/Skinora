using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Application.Visits;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Models;
using Skinora.Shared.Persistence;

namespace Skinora.API.Services.AdminMonitoring;

public sealed record VisitSessionsQuery(
    MonitoringPeriod Period,
    string? SteamId,
    VisitIdentityFilter Identity,
    Guid? TransactionId,
    bool? HasErrors,
    int Page,
    int PageSize);

/// <summary><c>GET /admin/monitoring/visits*</c> — 07 §9.36 (T172s).</summary>
public interface IMonitoringVisitsService
{
    Task<VisitsResponse> SummaryAsync(MonitoringPeriod period, CancellationToken cancellationToken);

    Task<PagedResult<VisitSessionDto>> ListSessionsAsync(
        VisitSessionsQuery query, CancellationToken cancellationToken);

    /// <summary>Null when the visit does not exist.</summary>
    Task<VisitSessionDetailDto?> GetSessionAsync(Guid id, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IMonitoringVisitsService"/>
/// <remarks>
/// Page numbers count page views by the moment of the view; visit numbers count
/// visits by their start. How a silent visit ended is worked out while reading
/// (<see cref="VisitLifecycle.Evaluate"/>), so the screen does not wait for the
/// nightly job.
/// </remarks>
public sealed class MonitoringVisitsService : IMonitoringVisitsService
{
    private const int MaxListItems = 20;

    /// <summary>
    /// The visit's own system events may be written a moment after its last
    /// sign (EK 1 §C: end + 2 minutes).
    /// </summary>
    private static readonly TimeSpan TimelineTail = TimeSpan.FromMinutes(2);

    private readonly AppDbContext _db;
    private readonly IMonitoringActivityService _activity;
    private readonly TimeProvider _clock;

    public MonitoringVisitsService(AppDbContext db, IMonitoringActivityService activity, TimeProvider clock)
    {
        _db = db;
        _activity = activity;
        _clock = clock;
    }

    // ---------- summary ----------

    public async Task<VisitsResponse> SummaryAsync(MonitoringPeriod p, CancellationToken ct)
    {
        var events = _db.Set<VisitEvent>().AsNoTracking().Where(e => e.OccurredAt >= p.From && e.OccurredAt < p.To);
        var views = events.Where(e => e.Kind == VisitEventKind.PAGE_VIEW);
        var visits = _db.Set<Visit>().AsNoTracking().Where(v => v.StartedAt >= p.From && v.StartedAt < p.To);

        var totals = await visits
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Count = g.Count(),
                Known = g.Count(v => v.UserId != null),
                Duration = g.Average(v => (double)EF.Functions.DateDiffSecond(v.StartedAt, v.LastSeenAt)),
                Active = g.Average(v => (double)v.ActiveSeconds),
            })
            .FirstOrDefaultAsync(ct);

        // Distinct pairs first, then a plain count: COUNT(DISTINCT) per group
        // took half a minute at 100 000 visits.
        var bucketViews = await p.CountByBucketAsync(views.Select(e => e.OccurredAt), ct);
        var bucketVisitors = (await p.BucketRows(
                views.Select(e => new TimedKey { At = e.OccurredAt, Key = e.Visit.VisitorKey }))
            .Select(r => new { r.Bucket, r.Key })
            .Distinct()
            .GroupBy(r => r.Bucket)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct)).ToDictionary(r => r.Key, r => r.Count);

        var pages = await views
            .GroupBy(e => e.RouteKey)
            .Select(g => new { g.Key, Views = g.Count() })
            .OrderByDescending(x => x.Views).ThenBy(x => x.Key).Take(MaxListItems).ToListAsync(ct);
        var pageVisitors = (await views
            .Select(e => new { e.RouteKey, e.Visit.VisitorKey })
            .Distinct()
            .GroupBy(x => x.RouteKey)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct)).ToDictionary(r => r.Key, r => r.Count);
        var referrers = await views.GroupBy(e => e.Visit.ReferrerHost)
            .Select(g => new { g.Key, Views = g.Count() })
            .OrderByDescending(x => x.Views).ThenBy(x => x.Key).Take(MaxListItems).ToListAsync(ct);
        var devices = await views.GroupBy(e => e.Visit.DeviceType)
            .Select(g => new { g.Key, Views = g.Count() })
            .OrderByDescending(x => x.Views).ThenBy(x => x.Key).ToListAsync(ct);
        var countries = await views.GroupBy(e => e.Visit.CountryCode)
            .Select(g => new { g.Key, Views = g.Count() })
            .OrderByDescending(x => x.Views).ThenBy(x => x.Key).Take(MaxListItems).ToListAsync(ct);
        var locales = await views.GroupBy(e => e.Visit.Locale)
            .Select(g => new { g.Key, Views = g.Count() })
            .OrderByDescending(x => x.Views).ThenBy(x => x.Key).Take(MaxListItems).ToListAsync(ct);
        var actions = await events.Where(e => e.Kind == VisitEventKind.ACTION && e.ActionKey != null)
            .GroupBy(e => e.ActionKey!)
            .Select(g => new { g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count).ThenBy(x => x.Key).Take(MaxListItems).ToListAsync(ct);
        var errors = await events.Where(e => e.Kind == VisitEventKind.ERROR)
            .GroupBy(e => e.Detail)
            .Select(g => new { g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count).ThenBy(x => x.Key).Take(MaxListItems).ToListAsync(ct);

        // A visit still going on has not left from anywhere yet.
        var now = _clock.GetUtcNow().UtcDateTime;
        var lostBefore = now - VisitLifecycle.LostAfter;
        var idleBefore = now - VisitLifecycle.IdleAfter;
        var exits = await visits
            .Where(v => v.EndedAt != null
                || (v.IsForeground && v.LastSeenAt < lostBefore)
                || (!v.IsForeground && v.LastSeenAt < idleBefore))
            .Select(v => v.Events
                .Where(e => e.Kind == VisitEventKind.PAGE_VIEW)
                .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
                .Select(e => e.RouteKey)
                .FirstOrDefault())
            .Where(route => route != null)
            .GroupBy(route => route!)
            .Select(g => new { g.Key, Visits = g.Count() })
            .OrderByDescending(x => x.Visits).ThenBy(x => x.Key).Take(MaxListItems).ToListAsync(ct);

        return new VisitsResponse(
            TotalViews: await views.CountAsync(ct),
            // The same definition as the overview's VISITORS, so the two tabs agree.
            DailyVisitors: await visits.Select(v => v.VisitorKey).Distinct().CountAsync(ct),
            AuthenticatedViews: await views.CountAsync(e => e.Visit.UserId != null, ct),
            TotalVisits: totals?.Count ?? 0,
            KnownVisits: totals?.Known ?? 0,
            AverageDurationSeconds: totals is null ? null : (int)Math.Round(totals.Duration),
            AverageActiveSeconds: totals is null ? null : (int)Math.Round(totals.Active),
            Series: p.BucketStarts().Select((start, i) => new VisitSeriesPointDto(
                start,
                bucketViews.GetValueOrDefault(i),
                bucketVisitors.GetValueOrDefault(i))).ToList(),
            TopPages: pages.Select(x => new PageCountDto(
                x.Key, x.Views, pageVisitors.GetValueOrDefault(x.Key))).ToList(),
            Referrers: referrers.Select(x => new ReferrerCountDto(x.Key, x.Views)).ToList(),
            Devices: devices.Select(x => new DeviceCountDto(x.Key, x.Views)).ToList(),
            Countries: countries.Select(x => new CountryViewsDto(x.Key, x.Views)).ToList(),
            Locales: locales.Select(x => new LocaleCountDto(x.Key, x.Views)).ToList(),
            TopActions: actions.Select(x => new ActionCountDto(x.Key, x.Count)).ToList(),
            TopErrors: errors.Select(x => new ErrorCountDto(x.Key, x.Count)).ToList(),
            ExitPages: exits.Select(x => new ExitPageDto(x.Key, x.Visits)).ToList());
    }

    // ---------- sessions ----------

    private sealed class SessionRow
    {
        public Visit Visit { get; set; } = null!;
        public string? LastPage { get; set; }
        public int EarlierVisits { get; set; }
    }

    public async Task<PagedResult<VisitSessionDto>> ListSessionsAsync(VisitSessionsQuery q, CancellationToken ct)
    {
        var (from, to) = (q.Period.From, q.Period.To);
        var visits = _db.Set<Visit>().AsNoTracking().Where(v => v.StartedAt >= from && v.StartedAt < to);

        if (q.SteamId is { } steamId)
        {
            if (await MonitoringLookups.FindUserIdAsync(_db, steamId, ct) is not { } userId)
            {
                return new PagedResult<VisitSessionDto>
                {
                    Items = [],
                    TotalCount = 0,
                    Page = q.Page,
                    PageSize = q.PageSize,
                };
            }
            visits = visits.Where(v => v.UserId == userId);
        }
        visits = q.Identity switch
        {
            VisitIdentityFilter.KNOWN => visits.Where(v => v.UserId != null),
            VisitIdentityFilter.ANONYMOUS => visits.Where(v => v.UserId == null),
            _ => visits,
        };
        if (q.TransactionId is { } transactionId)
            visits = visits.Where(v => v.Events.Any(e => e.TransactionId == transactionId));
        if (q.HasErrors is { } hasErrors)
            visits = hasErrors ? visits.Where(v => v.ErrorCount > 0) : visits.Where(v => v.ErrorCount == 0);

        var total = await visits.CountAsync(ct);
        var rows = await Rows(visits
                .OrderByDescending(v => v.StartedAt).ThenByDescending(v => v.Id)
                .Skip((q.Page - 1) * q.PageSize).Take(q.PageSize))
            .ToListAsync(ct);
        return new PagedResult<VisitSessionDto>
        {
            Items = await ToDtosAsync(rows, ct),
            TotalCount = total,
            Page = q.Page,
            PageSize = q.PageSize,
        };
    }

    public async Task<VisitSessionDetailDto?> GetSessionAsync(Guid id, CancellationToken ct)
    {
        var row = await Rows(_db.Set<Visit>().AsNoTracking().Where(v => v.Id == id)).FirstOrDefaultAsync(ct);
        if (row is null) return null;

        // At most VisitRecorder.MaxEventsPerVisit rows by construction.
        var events = await _db.Set<VisitEvent>().AsNoTracking()
            .Where(e => e.VisitId == id)
            .OrderBy(e => e.OccurredAt).ThenBy(e => e.Id)
            .ToListAsync(ct);
        var items = await MonitoringLookups.ItemNamesAsync(_db, events.Select(e => e.TransactionId), ct);

        var timeline = new List<VisitTimelineItemDto>(events.Count);
        for (var i = 0; i < events.Count; i++)
        {
            var e = events[i];
            timeline.Add(new VisitTimelineItemDto(
                e.OccurredAt, TimelineSource.SITE, e.Kind, e.RouteKey, e.TransactionId, items.Find(e.TransactionId),
                e.ActionKey, e.Detail, SecondsOnPage(events, i), null));
        }

        if (row.Visit.UserId is { } userId)
        {
            var own = await _activity.ListOwnAsync(
                userId, row.Visit.StartedAt, row.Visit.LastSeenAt + TimelineTail, ct);
            timeline.AddRange(own.Select(a => new VisitTimelineItemDto(
                a.OccurredAt, TimelineSource.SYSTEM, null, null, a.TransactionId, a.TransactionItemName,
                null, null, null, a)));
        }

        var session = (await ToDtosAsync([row], ct))[0];
        // Stable: a site step stays before a system event of the same instant.
        return new VisitSessionDetailDto(session, timeline.OrderBy(t => t.OccurredAt).ToList());
    }

    /// <summary>Time until the next page was opened; unknown for the last page and for other steps.</summary>
    private static int? SecondsOnPage(IReadOnlyList<VisitEvent> events, int index)
    {
        if (events[index].Kind != VisitEventKind.PAGE_VIEW) return null;
        var next = events.Skip(index + 1).FirstOrDefault(e => e.Kind == VisitEventKind.PAGE_VIEW);
        return next is null ? null : (int)(next.OccurredAt - events[index].OccurredAt).TotalSeconds;
    }

    private IQueryable<SessionRow> Rows(IQueryable<Visit> visits)
    {
        var all = _db.Set<Visit>().AsNoTracking();
        return visits.Select(v => new SessionRow
        {
            Visit = v,
            LastPage = v.Events
                .Where(e => e.Kind == VisitEventKind.PAGE_VIEW)
                .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
                .Select(e => e.RouteKey)
                .FirstOrDefault(),
            // Counts what is still kept: visits past the retention period are gone.
            EarlierVisits = v.UserId == null
                ? 0
                : all.Count(x => x.UserId == v.UserId && x.StartedAt < v.StartedAt),
        });
    }

    private async Task<IReadOnlyList<VisitSessionDto>> ToDtosAsync(IReadOnlyList<SessionRow> rows, CancellationToken ct)
    {
        var users = await MonitoringLookups.UsersAsync(_db, rows.Select(r => r.Visit.UserId), ct);
        var now = _clock.GetUtcNow().UtcDateTime;
        return rows.Select(r =>
        {
            var v = r.Visit;
            var state = VisitLifecycle.Evaluate(v.IsForeground, v.LastSeenAt, v.EndedAt, v.EndReason, now);
            return new VisitSessionDto(
                v.Id, users.Find(v.UserId), v.StartedAt, v.LastSeenAt,
                (int)(v.LastSeenAt - v.StartedAt).TotalSeconds, v.ActiveSeconds,
                state.EndedAt, state.EndReason, state.Presence,
                v.EntryRouteKey, r.LastPage ?? v.EntryRouteKey, v.ReferrerHost, v.Device, v.DeviceType,
                v.CountryCode, v.Locale, v.PageViewCount, v.ActionCount, v.ErrorCount,
                v.UserId is null ? null : r.EarlierVisits + 1);
        }).ToList();
    }
}
