using Microsoft.EntityFrameworkCore;
using Skinora.API.Services.Telemetry;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Services.AdminMonitoring;

public sealed record LoginsQuery(
    MonitoringPeriod Period,
    LoginOutcome? Outcome,
    LoginRejectionReason? Reason,
    string? Search,
    string? CountryCode,
    int Page,
    int PageSize);

/// <summary><c>GET /admin/monitoring/logins</c> — 07 §9.36 (T172s).</summary>
public interface IMonitoringLoginsService
{
    Task<LoginsResponse> ListAsync(LoginsQuery query, CancellationToken cancellationToken);

    /// <summary>The newest <paramref name="take"/> attempts of the range, without paging (export).</summary>
    Task<IReadOnlyList<LoginItemDto>> NewestAsync(
        MonitoringPeriod period, int take, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IMonitoringLoginsService"/>
/// <remarks>
/// Successful and refused logins live in two tables. They are joined into one
/// list of keys in the database, paged there, and only the page is read in full.
/// </remarks>
public sealed class MonitoringLoginsService : IMonitoringLoginsService
{
    private const int TopCountries = 20;
    private const int TopIps = 10;

    private readonly AppDbContext _db;

    public MonitoringLoginsService(AppDbContext db)
    {
        _db = db;
    }

    private sealed class LoginKey
    {
        public bool IsRejected { get; set; }
        public long Id { get; set; }
        public DateTime At { get; set; }
    }

    public async Task<LoginsResponse> ListAsync(LoginsQuery query, CancellationToken cancellationToken)
    {
        var successes = Successes(query);
        var rejections = Rejections(query);
        var summary = await SummaryAsync(successes, rejections, cancellationToken);

        // A reason only exists on a refused login.
        var outcome = query.Reason is null ? query.Outcome : LoginOutcome.REJECTED;
        if (query.Reason is { } reason) rejections = rejections.Where(r => r.Reason == reason);

        var total = 0;
        if (outcome != LoginOutcome.REJECTED) total += await successes.CountAsync(cancellationToken);
        if (outcome != LoginOutcome.SUCCESS) total += await rejections.CountAsync(cancellationToken);

        var items = await PageAsync(successes, rejections, outcome,
            (query.Page - 1) * query.PageSize, query.PageSize, cancellationToken);

        return new LoginsResponse(items, total, query.Page, query.PageSize, summary);
    }

    public Task<IReadOnlyList<LoginItemDto>> NewestAsync(
        MonitoringPeriod period, int take, CancellationToken cancellationToken)
    {
        var all = new LoginsQuery(period, null, null, null, null, 1, take);
        return PageAsync(Successes(all), Rejections(all), null, 0, take, cancellationToken);
    }

    // ---------- filters ----------

    // Deleted accounts included: their logins happened, and their personal
    // fields were already replaced.
    private IQueryable<UserLoginLog> Successes(LoginsQuery q)
    {
        var (from, to) = (q.Period.From, q.Period.To);
        var rows = _db.Set<UserLoginLog>().AsNoTracking().IgnoreQueryFilters()
            .Where(l => l.CreatedAt >= from && l.CreatedAt < to);
        if (q.CountryCode is { } country) rows = rows.Where(l => l.CountryCode == country);
        if (q.Search is { } search)
        {
            var escaped = SqlLikeEscaper.Escape(search);
            var contains = $"%{escaped}%";
            var prefix = $"{escaped}%";
            rows = rows.Where(l => EF.Functions.Like(l.User.SteamId, prefix)
                || EF.Functions.Like(l.User.SteamDisplayName, contains)
                || EF.Functions.Like(l.IpAddress, prefix));
        }
        return rows;
    }

    private IQueryable<LoginRejection> Rejections(LoginsQuery q)
    {
        var (from, to) = (q.Period.From, q.Period.To);
        var rows = _db.Set<LoginRejection>().AsNoTracking()
            .Where(r => r.CreatedAt >= from && r.CreatedAt < to);
        if (q.CountryCode is { } country) rows = rows.Where(r => r.CountryCode == country);
        if (q.Search is { } search)
        {
            var escaped = SqlLikeEscaper.Escape(search);
            var contains = $"%{escaped}%";
            var prefix = $"{escaped}%";
            var users = _db.Set<User>().AsNoTracking().IgnoreQueryFilters();
            rows = rows.Where(r => (r.SteamId != null && EF.Functions.Like(r.SteamId, prefix))
                || EF.Functions.Like(r.IpAddress, prefix)
                || users.Any(u => u.Id == r.UserId && EF.Functions.Like(u.SteamDisplayName, contains)));
        }
        return rows;
    }

    // ---------- page ----------

    private async Task<IReadOnlyList<LoginItemDto>> PageAsync(
        IQueryable<UserLoginLog> successes, IQueryable<LoginRejection> rejections, LoginOutcome? outcome,
        int skip, int take, CancellationToken ct)
    {
        var successKeys = successes.Select(l => new LoginKey { IsRejected = false, Id = l.Id, At = l.CreatedAt });
        var rejectionKeys = rejections.Select(r => new LoginKey { IsRejected = true, Id = r.Id, At = r.CreatedAt });
        var source = outcome switch
        {
            LoginOutcome.SUCCESS => successKeys,
            LoginOutcome.REJECTED => rejectionKeys,
            _ => successKeys.Concat(rejectionKeys),
        };
        var keys = await source
            .OrderByDescending(k => k.At).ThenBy(k => k.IsRejected).ThenByDescending(k => k.Id)
            .Skip(skip).Take(take)
            .ToListAsync(ct);

        var successRows = new Dictionary<long, UserLoginLog>();
        foreach (var chunk in keys.Where(k => !k.IsRejected).Select(k => k.Id).Chunk(1000))
        {
            foreach (var row in await _db.Set<UserLoginLog>().AsNoTracking().IgnoreQueryFilters()
                .Where(l => chunk.Contains(l.Id)).ToListAsync(ct))
            {
                successRows[row.Id] = row;
            }
        }
        var rejectionRows = new Dictionary<long, LoginRejection>();
        foreach (var chunk in keys.Where(k => k.IsRejected).Select(k => k.Id).Chunk(1000))
        {
            foreach (var row in await _db.Set<LoginRejection>().AsNoTracking()
                .Where(r => chunk.Contains(r.Id)).ToListAsync(ct))
            {
                rejectionRows[row.Id] = row;
            }
        }
        var users = await MonitoringLookups.UsersAsync(
            _db,
            successRows.Values.Select(l => (Guid?)l.UserId).Concat(rejectionRows.Values.Select(r => r.UserId)),
            ct);

        var items = new List<LoginItemDto>(keys.Count);
        foreach (var key in keys)
        {
            if (!key.IsRejected && successRows.TryGetValue(key.Id, out var success))
            {
                var user = users.Find(success.UserId);
                items.Add(new LoginItemDto(
                    $"S-{success.Id}", success.CreatedAt, LoginOutcome.SUCCESS, null, null, user, user?.SteamId,
                    success.IpAddress, success.CountryCode, UserAgentDescriber.Describe(success.UserAgent),
                    success.UserAgent, success.HasVpnSignal));
            }
            else if (key.IsRejected && rejectionRows.TryGetValue(key.Id, out var rejection))
            {
                items.Add(new LoginItemDto(
                    $"R-{rejection.Id}", rejection.CreatedAt, LoginOutcome.REJECTED, rejection.Reason,
                    rejection.Detail, users.Find(rejection.UserId), rejection.SteamId,
                    rejection.IpAddress, rejection.CountryCode, UserAgentDescriber.Describe(rejection.UserAgent),
                    rejection.UserAgent, null));
            }
        }
        return items;
    }

    // ---------- summary ----------

    /// <summary>
    /// Counts of the whole filtered range. The outcome and reason filters do not
    /// narrow it: it shows how the shown list compares to the rest.
    /// </summary>
    private static async Task<LoginSummaryDto> SummaryAsync(
        IQueryable<UserLoginLog> successes, IQueryable<LoginRejection> rejections, CancellationToken ct)
    {
        var byReason = await rejections
            .GroupBy(r => r.Reason)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var successCountries = await successes
            .GroupBy(l => l.CountryCode)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var rejectionCountries = await rejections
            .GroupBy(r => r.CountryCode)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var topIps = await rejections
            .GroupBy(r => r.IpAddress)
            .Select(g => new { g.Key, Count = g.Count(), LastAt = g.Max(r => r.CreatedAt) })
            .OrderByDescending(x => x.Count).ThenByDescending(x => x.LastAt).ThenBy(x => x.Key)
            .Take(TopIps)
            .ToListAsync(ct);

        return new LoginSummaryDto(
            Success: await successes.CountAsync(ct),
            Rejected: byReason.Sum(r => r.Count),
            DistinctUsers: await successes.Select(l => l.UserId).Distinct().CountAsync(ct),
            DistinctIps: await successes.Select(l => l.IpAddress)
                .Union(rejections.Select(r => r.IpAddress)).CountAsync(ct),
            Vpn: await successes.CountAsync(l => l.HasVpnSignal, ct),
            ByReason: byReason.OrderByDescending(r => r.Count).ThenBy(r => r.Key)
                .Select(r => new ReasonCountDto(r.Key, r.Count)).ToList(),
            // One row per country at most, so merging the two lists here is bounded.
            ByCountry: successCountries.Concat(rejectionCountries)
                .GroupBy(c => c.Key)
                .Select(g => new CountryCountDto(g.Key, g.Sum(c => c.Count)))
                .OrderByDescending(c => c.Count).ThenBy(c => c.CountryCode, StringComparer.Ordinal)
                .Take(TopCountries).ToList(),
            TopRejectedIps: topIps.Select(x => new RejectedIpDto(x.Key, x.Count, x.LastAt)).ToList());
    }
}
