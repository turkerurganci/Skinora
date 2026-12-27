using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Application.Visits;
using Skinora.Platform.Domain.Entities;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Services.Telemetry;

/// <summary>Who sent the batch, as the server sees it — nothing here comes from the body.</summary>
public sealed record VisitCaller(
    Guid? UserId,
    string? IpAddress,
    string? UserAgent,
    string? CountryCode,
    string? OwnHost);

/// <summary>Writes site visits (T172s, 06 §3.28–§3.29).</summary>
public interface IVisitRecorder
{
    /// <summary>Never throws; a batch that cannot be written is dropped.</summary>
    Task RecordAsync(VisitEventBatch batch, VisitCaller caller, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IVisitRecorder"/>
/// <remarks>
/// All signs of a batch are applied under the visit's row lock, so the tabs of
/// one browser cannot overwrite each other's clocks. Creating the visit is
/// guarded by the unique (ClientVisitId, UserId) index: the loser of two
/// concurrent first requests starts over and finds the winner's row.
/// </remarks>
public sealed class VisitRecorder : IVisitRecorder
{
    public const string DailyCapKey = "monitoring.visit_event_daily_cap";
    public const int DefaultDailyCap = 500_000;
    public const int MaxEventsPerVisit = 1000;
    /// <summary>One address may fill this part of the daily cap, so it cannot switch the log off for everybody.</summary>
    public const int SourceShareDivisor = 20;
    private const int MaxAttempts = 4;
    private const int DeadlockVictim = 1205;

    private readonly AppDbContext _db;
    private readonly IVisitTelemetryStore _store;
    private readonly TimeProvider _clock;
    private readonly ILogger<VisitRecorder> _logger;

    public VisitRecorder(
        AppDbContext db,
        IVisitTelemetryStore store,
        TimeProvider clock,
        ILogger<VisitRecorder> logger)
    {
        _db = db;
        _store = store;
        _clock = clock;
        _logger = logger;
    }

    public async Task RecordAsync(
        VisitEventBatch batch, VisitCaller caller, CancellationToken cancellationToken)
    {
        try
        {
            if (batch.Signs.Count == 0 || UserAgentDescriber.IsBot(caller.UserAgent)) return;

            var now = _clock.GetUtcNow().UtcDateTime;
            var today = DateOnly.FromDateTime(now);
            var salt = await _store.GetOrCreateDailySaltAsync(today);
            var signs = await WithinDailyCapAsync(batch.Signs, today, SourceKey(salt, caller), cancellationToken);
            if (signs.Count == 0) return;

            var steps = signs
                .Select(s => new Step(s, now.AddMilliseconds(-s.AgeMs)))
                .OrderBy(s => s.At)
                .ToList();

            // A token outlives its account by minutes; a deleted account must
            // not get new visits after its old ones were unlinked.
            var userId = caller.UserId;
            if (userId is { } id
                && !await _db.Set<User>().AsNoTracking().AnyAsync(u => u.Id == id, cancellationToken))
            {
                userId = null;
            }

            var visitorKey = VisitorKey(salt, caller);

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await ApplyAsync(batch, steps, caller, userId, visitorKey, cancellationToken);
                    return;
                }
                catch (Exception ex) when (attempt < MaxAttempts
                    && ex is DbUpdateException or VisitMovedException or SqlException { Number: DeadlockVictim })
                {
                    _db.ChangeTracker.Clear();
                }
            }
        }
        catch (Exception ex)
        {
            // Deliberately without the payload: it is the visitor's data.
            _logger.LogWarning(ex, "Site visit events could not be recorded; the batch is dropped.");
        }
    }

    private async Task ApplyAsync(
        VisitEventBatch batch,
        IReadOnlyList<Step> steps,
        VisitCaller caller,
        Guid? userId,
        string visitorKey,
        CancellationToken cancellationToken)
    {
        await using var dbTransaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        var remaining = steps.ToList();
        while (remaining.Count > 0)
        {
            var visit = await FindAsync(batch.ClientVisitId, userId, cancellationToken);

            if (visit is not null && !VisitLifecycle.CanContinue(visit, remaining[0].At))
            {
                await RetireClientIdAsync(visit, cancellationToken);
                visit = null;
            }

            if (visit is null)
            {
                // Signs of life alone do not start a visit; something has to happen.
                remaining = remaining.SkipWhile(s => !s.StartsVisit).ToList();
                if (remaining.Count == 0) break;
                visit = Start(batch, remaining[0], caller, userId, visitorKey);
                _db.Set<Visit>().Add(visit);
                await _db.SaveChangesAsync(cancellationToken);
            }

            var budget = MaxEventsPerVisit
                - await _db.Set<VisitEvent>().CountAsync(e => e.VisitId == visit.Id, cancellationToken);

            var applied = 0;
            foreach (var step in remaining)
            {
                // Something after a sign-out inside one batch belongs to the next visit.
                if (applied > 0 && !VisitLifecycle.CanContinue(visit, step.At)) break;
                Apply(visit, step, ref budget);
                applied++;
            }
            await _db.SaveChangesAsync(cancellationToken);
            remaining = remaining.Skip(applied).ToList();
        }

        await dbTransaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// The visit these signs belong to, locked, or null when a new one starts.
    /// Signed in: the account's own visit, else the unidentified one, which is
    /// bound to the account now. Signed out (or an expired token): whoever this
    /// browser visit already belongs to.
    /// </summary>
    private async Task<Visit?> FindAsync(Guid clientVisitId, Guid? userId, CancellationToken cancellationToken)
    {
        var rows = await _db.Set<Visit>()
            .AsNoTracking()
            .Where(v => v.ClientVisitId == clientVisitId)
            .OrderByDescending(v => v.LastSeenAt)
            .Select(v => new { v.Id, v.UserId })
            .ToListAsync(cancellationToken);

        if (userId is null)
        {
            return rows.Count == 0 ? null : await LockAsync(rows[0].Id, clientVisitId, cancellationToken);
        }

        var own = rows.FirstOrDefault(r => r.UserId == userId);
        var anonymous = rows.FirstOrDefault(r => r.UserId is null);

        if (own is null)
        {
            if (anonymous is null) return null;
            var bound = await LockAsync(anonymous.Id, clientVisitId, cancellationToken);
            if (bound.UserId is not null && bound.UserId != userId) throw new VisitMovedException();
            bound.UserId = userId;
            await _db.SaveChangesAsync(cancellationToken);
            return bound;
        }

        var visit = await LockAsync(own.Id, clientVisitId, cancellationToken);
        if (anonymous is not null)
        {
            // Two tabs raced: one opened the visit signed in, the other did not
            // have its session yet. It is one visit.
            await MergeAsync(visit, await LockAsync(anonymous.Id, clientVisitId, cancellationToken), cancellationToken);
        }
        return visit;
    }

    /// <summary>
    /// Takes the row lock with a no-op write (works on every provider), then
    /// reads the row as it is under the lock.
    /// </summary>
    private async Task<Visit> LockAsync(Guid id, Guid clientVisitId, CancellationToken cancellationToken)
    {
        var locked = await _db.Set<Visit>()
            .Where(v => v.Id == id && v.ClientVisitId == clientVisitId)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.ClientVisitId, clientVisitId), cancellationToken);
        if (locked == 0) throw new VisitMovedException();

        var tracked = _db.Set<Visit>().Local.FirstOrDefault(v => v.Id == id);
        if (tracked is not null) return tracked;
        return await _db.Set<Visit>().SingleAsync(v => v.Id == id, cancellationToken);
    }

    private async Task MergeAsync(Visit target, Visit source, CancellationToken cancellationToken)
    {
        await _db.Set<VisitEvent>()
            .Where(e => e.VisitId == source.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.VisitId, target.Id), cancellationToken);

        if (source.StartedAt < target.StartedAt)
        {
            target.StartedAt = source.StartedAt;
            target.EntryRouteKey = source.EntryRouteKey;
            target.ReferrerHost = source.ReferrerHost;
        }
        if (source.LastSeenAt > target.LastSeenAt) target.LastSeenAt = source.LastSeenAt;
        // Parallel tabs cover the same minutes; adding the two up would invent time.
        target.ActiveSeconds = Math.Max(target.ActiveSeconds, source.ActiveSeconds);
        target.PageViewCount += source.PageViewCount;
        target.ActionCount += source.ActionCount;
        target.ErrorCount += source.ErrorCount;

        _db.Set<Visit>().Remove(source);
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Frees the browser's id for a new visit; the old one keeps its own row.</summary>
    private async Task RetireClientIdAsync(Visit visit, CancellationToken cancellationToken)
    {
        visit.ClientVisitId = visit.Id;
        await _db.SaveChangesAsync(cancellationToken);
    }

    private static Visit Start(
        VisitEventBatch batch, Step first, VisitCaller caller, Guid? userId, string visitorKey)
    {
        var host = batch.ReferrerHost;
        if (host is not null && string.Equals(host, caller.OwnHost, StringComparison.OrdinalIgnoreCase)) host = null;

        var device = UserAgentDescriber.Describe(caller.UserAgent);
        return new Visit
        {
            Id = Guid.NewGuid(),
            ClientVisitId = batch.ClientVisitId,
            UserId = userId,
            VisitorKey = visitorKey,
            StartedAt = first.At,
            LastSeenAt = first.At,
            EntryRouteKey = first.Sign.RouteKey,
            ReferrerHost = host,
            DeviceType = UserAgentDescriber.DeviceTypeOf(caller.UserAgent),
            Device = device is { Length: > VisitConfiguration.DeviceMaxLength }
                ? device[..VisitConfiguration.DeviceMaxLength]
                : device,
            CountryCode = caller.CountryCode,
            Locale = batch.Locale,
        };
    }

    private void Apply(Visit visit, Step step, ref int budget)
    {
        VisitLifecycle.ApplySign(visit, step.Sign.Kind, step.At, step.Sign.Detail);

        // The clocks keep running past the cap; only the steps stop being kept.
        if (step.Sign.Kind is not { } kind || budget <= 0) return;
        budget--;

        switch (kind)
        {
            case VisitEventKind.PAGE_VIEW: visit.PageViewCount++; break;
            case VisitEventKind.ACTION: visit.ActionCount++; break;
            case VisitEventKind.ERROR: visit.ErrorCount++; break;
        }

        _db.Set<VisitEvent>().Add(new VisitEvent
        {
            VisitId = visit.Id,
            Kind = kind,
            RouteKey = step.Sign.RouteKey,
            TransactionId = step.Sign.TransactionId,
            ActionKey = step.Sign.ActionKey,
            Detail = step.Sign.Detail,
            OccurredAt = step.At,
        });
    }

    private async Task<IReadOnlyList<VisitSign>> WithinDailyCapAsync(
        IReadOnlyList<VisitSign> signs, DateOnly today, string source, CancellationToken cancellationToken)
    {
        var stored = signs.Count(s => s.Kind is not null);
        if (stored == 0) return signs;

        var cap = await ReadDailyCapAsync(cancellationToken);

        // The source's share comes first: what it refuses must not eat the common cap.
        var share = Math.Max(MaxEventsPerVisit, cap / SourceShareDivisor);
        var fromSource = await _store.AddDailyEventsAsync(today, stored, source);
        if (fromSource > share)
        {
            if (fromSource - stored <= share)
            {
                _logger.LogWarning(
                    "One address used its share of {Share} site visit events; its further steps are not recorded until the next UTC day.",
                    share);
            }
            signs = KeepSteps(signs, share - (fromSource - stored));
            stored = signs.Count(s => s.Kind is not null);
            if (stored == 0) return signs;
        }

        var total = await _store.AddDailyEventsAsync(today, stored);
        if (total <= cap) return signs;

        var before = total - stored;
        // The counter only grows, so exactly one batch of the day crosses the line.
        if (before <= cap)
        {
            _logger.LogWarning(
                "The daily cap of {Cap} site visit events ({Key}) is reached; nothing more is recorded until the next UTC day.",
                cap, DailyCapKey);
        }

        return KeepSteps(signs, cap - before);
    }

    /// <summary>Signs of life always pass; of the steps only the first <paramref name="allowed"/>.</summary>
    private static List<VisitSign> KeepSteps(IReadOnlyList<VisitSign> signs, long allowed)
    {
        var kept = new List<VisitSign>(signs.Count);
        foreach (var sign in signs)
        {
            if (sign.Kind is null) kept.Add(sign);
            else if (allowed-- > 0) kept.Add(sign);
        }
        return kept;
    }

    private async Task<int> ReadDailyCapAsync(CancellationToken cancellationToken)
    {
        var raw = await _db.Set<SystemSetting>()
            .AsNoTracking()
            .Where(s => s.Key == DailyCapKey && s.IsConfigured)
            .Select(s => s.Value)
            .SingleOrDefaultAsync(cancellationToken);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cap) && cap > 0
            ? cap
            : DefaultDailyCap;
    }

    private static string VisitorKey(string salt, VisitCaller caller) =>
        Hash(salt, $"{AddressOf(caller)?.ToString() ?? "unknown"}|{caller.UserAgent}");

    /// <summary>The address alone; for IPv6 its /64, because one line owns all of that.</summary>
    private static string SourceKey(string salt, VisitCaller caller)
    {
        var bytes = AddressOf(caller)?.GetAddressBytes() ?? [];
        return Hash(salt, "source|" + Convert.ToHexString(bytes.Length == 16 ? bytes[..8] : bytes));
    }

    private static IPAddress? AddressOf(VisitCaller caller) =>
        !IPAddress.TryParse(caller.IpAddress, out var parsed) ? null
        : parsed.IsIPv4MappedToIPv6 ? parsed.MapToIPv4()
        : parsed;

    private static string Hash(string salt, string value) =>
        Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(salt), Encoding.UTF8.GetBytes(value)))[..32];

    private sealed record Step(VisitSign Sign, DateTime At)
    {
        public bool StartsVisit => Sign.Kind is VisitEventKind.PAGE_VIEW
            or VisitEventKind.ACTION or VisitEventKind.ERROR or VisitEventKind.RETURNED;
    }

    /// <summary>The row changed identity between the lookup and the lock; look again.</summary>
    private sealed class VisitMovedException : Exception;
}
