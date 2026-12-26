using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Application.Visits;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;

namespace Skinora.API.Retention;

/// <summary>
/// Nightly upkeep of the site-visit log (T172s, 06 §3.28, §6.1): writes down
/// the end of visits whose signs stopped, then hard-deletes visits past the
/// retention window together with their steps.
/// </summary>
/// <remarks>
/// The end is the one every reader already derives
/// (<see cref="VisitLifecycle.Evaluate"/>); storing it only settles it. Steps
/// are deleted before their visits: there is no cascade (09 §10.6).
/// </remarks>
public sealed class VisitRetentionJob
{
    public const string RecurringJobId = "visit-retention-cleanup";
    public const string RetentionDaysKey = "retention.visit_days";
    public const int DefaultRetentionDays = 180;
    public const int BatchSize = 500;

    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;
    private readonly ILogger<VisitRetentionJob> _logger;

    public VisitRetentionJob(AppDbContext db, TimeProvider clock, ILogger<VisitRetentionJob> logger)
    {
        _db = db;
        _clock = clock;
        _logger = logger;
    }

    public void Execute() => ExecuteAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <returns>Number of visits deleted.</returns>
    public async Task<int> ExecuteAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var ended = await CloseSilentAsync(now, cancellationToken);
        var deleted = await PurgeAsync(now, cancellationToken);

        _logger.LogInformation(
            "VisitRetentionJob: {Ended} silent visit(s) ended, {Deleted} visit(s) past the retention window deleted.",
            ended, deleted);
        return deleted;
    }

    private async Task<int> CloseSilentAsync(DateTime now, CancellationToken cancellationToken)
    {
        var lostBefore = now - VisitLifecycle.LostAfter;
        var idleBefore = now - VisitLifecycle.IdleAfter;

        var lost = await _db.Set<Visit>()
            .Where(v => v.EndedAt == null && v.IsForeground && v.LastSeenAt < lostBefore)
            .ExecuteUpdateAsync(s => s
                .SetProperty(v => v.EndedAt, v => (DateTime?)v.LastSeenAt)
                .SetProperty(v => v.EndReason, VisitEndReason.LOST),
                cancellationToken);
        var idle = await _db.Set<Visit>()
            .Where(v => v.EndedAt == null && !v.IsForeground && v.LastSeenAt < idleBefore)
            .ExecuteUpdateAsync(s => s
                .SetProperty(v => v.EndedAt, v => (DateTime?)v.LastSeenAt)
                .SetProperty(v => v.EndReason, VisitEndReason.IDLE),
                cancellationToken);
        return lost + idle;
    }

    private async Task<int> PurgeAsync(DateTime now, CancellationToken cancellationToken)
    {
        var threshold = now.AddDays(-await ReadRetentionDaysAsync(cancellationToken));
        var total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var ids = await _db.Set<Visit>()
                .Where(v => v.StartedAt < threshold)
                .OrderBy(v => v.StartedAt)
                .Take(BatchSize)
                .Select(v => v.Id)
                .ToListAsync(cancellationToken);
            if (ids.Count == 0) return total;

            await _db.Set<VisitEvent>()
                .Where(e => ids.Contains(e.VisitId))
                .ExecuteDeleteAsync(cancellationToken);
            total += await _db.Set<Visit>()
                .Where(v => ids.Contains(v.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }
    }

    private async Task<int> ReadRetentionDaysAsync(CancellationToken cancellationToken)
    {
        var raw = await _db.Set<SystemSetting>()
            .AsNoTracking()
            .Where(s => s.Key == RetentionDaysKey && s.IsConfigured)
            .Select(s => s.Value)
            .SingleOrDefaultAsync(cancellationToken);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days) && days > 0
            ? days
            : DefaultRetentionDays;
    }
}
