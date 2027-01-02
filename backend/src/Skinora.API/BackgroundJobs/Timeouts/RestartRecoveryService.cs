using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.BackgroundJobs.Timeouts;

/// <summary>
/// Default <see cref="IRestartRecoveryService"/> — extends active phase
/// deadlines by the detected outage window and re-issues the per-transaction
/// Hangfire jobs for SELLER_CONFIRMED rows (05 §4.4).
/// </summary>
/// <remarks>
/// <para>
/// The recovery pass runs at startup, before
/// <see cref="TimeoutSchedulerStartupHook"/> primes the heartbeat and scanner
/// chains, and is repeated there until it succeeds. Transactions already frozen
/// when the platform went down are skipped — their resume is owned by T50.
/// </para>
/// <para>
/// T226 (⚠ PARA) — deadlines, audit row and <c>LastHeartbeat</c> commit together:
/// a pass that fails halfway has changed nothing, so its repetition cannot count
/// the outage twice. Between two attempts the platform is up, so a transaction may
/// enter a phase or be frozen in that time; <see cref="ClockStoodStillFrom"/> and
/// <see cref="RestoreRemainderAsync"/> give each exactly what it lost.
/// </para>
/// <para>
/// The implementation lives in Skinora.API rather than in
/// Skinora.Transactions because it crosses module boundaries
/// (<c>SystemHeartbeats</c> + <c>Transaction</c>) and depends on
/// <see cref="ITimeoutSchedulingService"/> for re-scheduling, mirroring the
/// pattern used by <c>OutboxStartupHook</c>.
/// </para>
/// </remarks>
public sealed class RestartRecoveryService : IRestartRecoveryService
{
    private readonly AppDbContext _db;
    private readonly ITimeoutSchedulingService _scheduling;
    private readonly IAuditLogger _auditLogger;
    private readonly TimeProvider _clock;
    private readonly TimeoutSchedulingOptions _options;
    private readonly ILogger<RestartRecoveryService> _logger;

    public RestartRecoveryService(
        AppDbContext db,
        ITimeoutSchedulingService scheduling,
        IAuditLogger auditLogger,
        TimeProvider clock,
        IOptions<TimeoutSchedulingOptions> options,
        ILogger<RestartRecoveryService> logger)
    {
        _db = db;
        _scheduling = scheduling;
        _auditLogger = auditLogger;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<RestartRecoveryResult> RunAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var heartbeat = await _db.Set<SystemHeartbeat>()
            .FirstOrDefaultAsync(h => h.Id == SeedConstants.SystemHeartbeatId, cancellationToken);
        if (heartbeat is null)
        {
            _logger.LogWarning("SystemHeartbeats singleton missing — skipping restart recovery.");
            return new RestartRecoveryResult(TimeSpan.Zero, false, 0, 0);
        }

        var outage = now - heartbeat.LastHeartbeat;
        if (outage < TimeSpan.FromSeconds(_options.RecoveryThresholdSeconds))
        {
            // Below threshold — fresh restart, no skew. Stamp now and exit.
            heartbeat.LastHeartbeat = now;
            heartbeat.UpdatedAt = now;
            await _db.SaveChangesAsync(cancellationToken);
            return new RestartRecoveryResult(outage, false, 0, 0);
        }

        await using var dbTx = await _db.Database.BeginTransactionAsync(cancellationToken);

        // Every state that carries a live deadline in the 06 §3.5 matrix — the
        // outage skew has to be added back to all of them, not just the two
        // whose names survived the P2P rename. ACCEPTED holds
        // SellerConfirmDeadline and PAYMENT_RECEIVED holds DeliveryDeadline;
        // omitting them would leave those two phases short by the whole outage.
        var activeStates = new[]
        {
            TransactionStatus.CREATED,
            TransactionStatus.ACCEPTED,
            TransactionStatus.SELLER_CONFIRMED,
            TransactionStatus.PAYMENT_RECEIVED,
        };

        var actives = await _db.Set<Transaction>()
            .Where(t => !t.IsDeleted
                        && !t.IsOnHold
                        && t.TimeoutFrozenAt == null
                        && activeStates.Contains(t.Status))
            .ToListAsync(cancellationToken);
        var approvedAt = await ReadApprovalsAsync(actives, heartbeat.LastHeartbeat, cancellationToken);

        var rescheduledPaymentJobs = 0;
        foreach (var transaction in actives)
        {
            var lost = now - ClockStoodStillFrom(transaction, approvedAt, heartbeat.LastHeartbeat, now);
            if (transaction.AcceptDeadline.HasValue)
                transaction.AcceptDeadline = transaction.AcceptDeadline.Value + lost;
            if (transaction.SellerConfirmDeadline.HasValue)
                transaction.SellerConfirmDeadline = transaction.SellerConfirmDeadline.Value + lost;
            if (transaction.PaymentDeadline.HasValue)
                transaction.PaymentDeadline = transaction.PaymentDeadline.Value + lost;
            if (transaction.DeliveryDeadline.HasValue)
                transaction.DeliveryDeadline = transaction.DeliveryDeadline.Value + lost;
        }

        await RestoreRemainderAsync(activeStates, heartbeat.LastHeartbeat, now, cancellationToken);

        // Written before the per-tx Hangfire jobs are re-issued: a write the
        // database refuses must not leave new jobs behind on every attempt.
        heartbeat.LastHeartbeat = now;
        heartbeat.UpdatedAt = now;
        await _db.SaveChangesAsync(cancellationToken);

        foreach (var transaction in actives.Where(t => t.Status == TransactionStatus.SELLER_CONFIRMED))
        {
            if (!transaction.PaymentDeadline.HasValue) continue;
            var remaining = transaction.PaymentDeadline.Value - now;
            try
            {
                await _scheduling.ReschedulePaymentTimeoutAsync(
                    transaction.Id,
                    remaining,
                    transaction.PaymentDeadline.Value,
                    cancellationToken);
                rescheduledPaymentJobs++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Could not re-issue payment timeout for transaction {TransactionId}.",
                    transaction.Id);
            }
        }

        if (rescheduledPaymentJobs > 0) await _db.SaveChangesAsync(cancellationToken);

        // WP16 — 05 §4.4:536 requires the automatic timeout extension to be
        // audited (the automatic counterpart of the manual MAINTENANCE_MODE_CHANGED
        // downtime trail). One summary row per recovery pass; SYSTEM actor; the
        // heartbeat singleton that drove the outage calculation is the entity.
        // Committed with the deadlines and the heartbeat.
        await _auditLogger.LogAsync(
            new AuditLogEntry(
                UserId: null,
                ActorId: SeedConstants.SystemUserId,
                ActorType: ActorType.SYSTEM,
                Action: AuditAction.TIMEOUT_AUTO_EXTENDED,
                EntityType: "SystemHeartbeat",
                EntityId: SeedConstants.SystemHeartbeatId.ToString(),
                OldValue: null,
                NewValue: JsonSerializer.Serialize(new
                {
                    outageSeconds = (long)outage.TotalSeconds,
                    extendedCount = actives.Count,
                    rescheduledPaymentJobs,
                }),
                IpAddress: null),
            cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        await dbTx.CommitAsync(cancellationToken);

        _logger.LogInformation(
            "Restart recovery extended {ExtendedCount} transaction deadline(s) by {OutageSeconds}s "
            + "and rescheduled {ReschedCount} payment job(s).",
            actives.Count, (long)outage.TotalSeconds, rescheduledPaymentJobs);

        return new RestartRecoveryResult(outage, true, actives.Count, rescheduledPaymentJobs);
    }

    /// <summary>
    /// When the platform went down, or the start of the phase if that is later: a
    /// phase entered between two attempts (T226) did not live through the outage.
    /// Never later than <paramref name="now"/>: a phase entered after the pass read the
    /// clock, but before it read the rows, lost nothing (T229).
    /// </summary>
    private static DateTime ClockStoodStillFrom(
        Transaction transaction, Dictionary<Guid, DateTime> approvedAt, DateTime wentDownAt, DateTime now)
    {
        DateTime? phaseStart = transaction.Status switch
        {
            // A flagged listing gets its acceptance window from the admin's approval.
            TransactionStatus.CREATED =>
                approvedAt.TryGetValue(transaction.Id, out var approval) ? approval : transaction.CreatedAt,
            TransactionStatus.ACCEPTED => transaction.AcceptedAt,
            TransactionStatus.SELLER_CONFIRMED => transaction.SellerReadyConfirmedAt,
            TransactionStatus.PAYMENT_RECEIVED => transaction.PaymentReceivedAt,
            _ => null,
        };
        if (phaseStart is not { } start || start <= wentDownAt) return wentDownAt;
        return start < now ? start : now;
    }

    /// <summary>
    /// When the listings among <paramref name="rows"/> that were approved after
    /// <paramref name="wentDownAt"/> left FLAGGED (06 §3.6). Read after the rows: the
    /// approval commits both together, so a row seen as CREATED has its record here.
    /// </summary>
    private async Task<Dictionary<Guid, DateTime>> ReadApprovalsAsync(
        List<Transaction> rows, DateTime wentDownAt, CancellationToken cancellationToken)
    {
        var listings = rows.Where(t => t.Status == TransactionStatus.CREATED).Select(t => t.Id).ToList();
        if (listings.Count == 0) return [];
        return await _db.Set<TransactionHistory>()
            .Where(h => listings.Contains(h.TransactionId)
                        && h.PreviousStatus == TransactionStatus.FLAGGED
                        && h.NewStatus == TransactionStatus.CREATED
                        && h.CreatedAt > wentDownAt)
            .GroupBy(h => h.TransactionId)
            .Select(g => new { g.Key, At = g.Max(h => h.CreatedAt) })
            .ToDictionaryAsync(a => a.Key, a => a.At, cancellationToken);
    }

    /// <summary>
    /// A clock stopped while the pass was being repeated (an outage, a maintenance or
    /// a hold) stored what was left of a deadline that did not count the outage yet.
    /// </summary>
    private async Task RestoreRemainderAsync(
        TransactionStatus[] activeStates, DateTime wentDownAt, DateTime now, CancellationToken cancellationToken)
    {
        var stoppedSince = wentDownAt.AddSeconds(_options.RecoveryThresholdSeconds);
        var stopped = await _db.Set<Transaction>()
            .Where(t => !t.IsDeleted && t.TimeoutFrozenAt >= stoppedSince && activeStates.Contains(t.Status))
            .ToListAsync(cancellationToken);
        var approvedAt = await ReadApprovalsAsync(stopped, wentDownAt, cancellationToken);
        foreach (var transaction in stopped)
        {
            var from = ClockStoodStillFrom(transaction, approvedAt, wentDownAt, now);
            if (from >= now || from >= transaction.TimeoutFrozenAt) continue; // stored with the whole new phase
            transaction.TimeoutRemainingSeconds = TimeoutFreezeService.ComputeRemainingSeconds(
                TimeoutFreezeService.GetActiveDeadline(transaction), from);
        }
    }
}
