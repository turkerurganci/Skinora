using System.Globalization;
using System.Linq.Expressions;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Channels;
using Skinora.Notifications.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;

namespace Skinora.Notifications.Infrastructure.DeliveryJobs;

/// <summary>
/// T172e — periodic safety net for <see cref="NotificationDelivery"/> rows left
/// <see cref="DeliveryStatus.PENDING"/>: re-queues never-attempted rows
/// (<c>AttemptCount = 0</c>), closes too-old never-attempted rows unsent, and
/// closes interrupted first attempts (<c>AttemptCount &gt;= 1</c>) without
/// resending (05 §7.6).
/// </summary>
/// <remarks>
/// <para>
/// <b>Re-queue:</b> a never-attempted row whose last touch (<c>UpdatedAt</c>; the
/// insert time for a fresh row) is at least <see cref="NotificationDeliverySweepOptions.MinAge"/>
/// old gets a new <see cref="NotificationDeliveryJob"/>. The sweep stamps
/// <c>UpdatedAt</c> first and enqueues only the rows it stamped, so the same row
/// is re-queued at most once per <c>MinAge</c>. A row whose commit-time job is
/// still waiting in the queue may get a second job: the job's first-attempt
/// rule and RowVersion claim let only one of them send.
/// </para>
/// <para>
/// <b>Close (expired):</b> a never-attempted row older than
/// <see cref="NotificationDeliverySweepOptions.MaxAge"/> (by <c>CreatedAt</c>)
/// is set to <see cref="DeliveryStatus.FAILED"/> with
/// <see cref="ExpiredReason"/> and stays <c>AttemptCount = 0</c>. Default 12 hours
/// — the longest step window of a transaction (delivery, owner decision
/// 2026-10-04): a notification older than that can no longer prompt a timely
/// action, and sending it (e.g. "payment window open" for a transaction that
/// was cancelled long ago) would mislead. The in-app copy stays in the inbox. No
/// admin alert per row (a backlog would flood the shared daily e-mail quota) —
/// a warning log + <c>skinora_backend_notification_delivery_expired_total</c>.
/// </para>
/// <para>
/// <b>Close (interrupted):</b> a <c>PENDING</c> row with <c>AttemptCount &gt;= 1</c>
/// is a first attempt that claimed the row but never recorded its outcome — the
/// process stopped or the send was cancelled mid-flight. Delivery is
/// at-most-once (the message may already have gone out), so the job never
/// resends it; once its claim (<c>UpdatedAt</c>) is older than
/// <see cref="NotificationDeliverySweepOptions.InterruptedAge"/> the row is set
/// to <see cref="DeliveryStatus.FAILED"/> with <see cref="InterruptedReason"/>,
/// counted in <c>skinora_backend_notification_delivery_interrupted_total</c> and
/// logged as a warning with its id. A job that still holds such a row (or a
/// later Hangfire retry of it) stops on <see cref="IsClosedBySweeper"/>.
/// </para>
/// <para>
/// Every update is a single conditional statement per row that repeats the
/// selection's condition, so a row that a job claimed or finished between the
/// selection and the update is never overwritten, and a job that read the row
/// before the sweep fails its RowVersion claim instead of sending.
/// </para>
/// </remarks>
[AutomaticRetry(Attempts = 0)] // Recurring — the next run is the retry.
public sealed class NotificationDeliverySweepJob
{
    public const string RecurringJobId = "notification-delivery-sweep";

    /// <summary>Every two minutes.</summary>
    public const string DefaultCron = "*/2 * * * *";

    /// <summary><c>LastError</c> code prefix of a never-attempted row closed unsent.</summary>
    public const string ExpiredCode = "EXPIRED_NOT_SENT";

    /// <summary><c>LastError</c> code prefix of an interrupted first attempt closed without resending.</summary>
    public const string InterruptedCode = "INTERRUPTED_UNKNOWN";

    /// <summary><c>LastError</c> of a row closed unsent.</summary>
    public const string ExpiredReason = ExpiredCode + ": never attempted; closed by the delivery sweeper as too old to send.";

    /// <summary><c>LastError</c> of an interrupted first attempt closed without resending.</summary>
    public const string InterruptedReason = InterruptedCode + ": first attempt claimed but its outcome was never recorded (process stopped or send cancelled); closed by the delivery sweeper without resending — the message may or may not have been delivered.";

    private readonly AppDbContext _dbContext;
    private readonly IBackgroundJobScheduler _jobScheduler;
    private readonly INotificationDeliveryObserver _observer;
    private readonly NotificationDeliverySweepOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<NotificationDeliverySweepJob> _logger;

    public NotificationDeliverySweepJob(
        AppDbContext dbContext,
        IBackgroundJobScheduler jobScheduler,
        INotificationDeliveryObserver observer,
        NotificationDeliverySweepOptions options,
        TimeProvider clock,
        ILogger<NotificationDeliverySweepJob> logger)
    {
        _dbContext = dbContext;
        _jobScheduler = jobScheduler;
        _observer = observer;
        _options = options;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// True when the sweeper closed the row (expired or interrupted): no job may
    /// send it any more.
    /// </summary>
    public static bool IsClosedBySweeper(NotificationDelivery delivery) =>
        delivery.Status == DeliveryStatus.FAILED
        && (delivery.AttemptCount == 0
            || (delivery.LastError?.StartsWith(InterruptedCode, StringComparison.Ordinal) ?? false));

    /// <summary>Hangfire entry point (synchronous signature, see <see cref="NotificationDeliveryJob.Execute"/>).</summary>
    public void Execute() => RunAsync(CancellationToken.None).GetAwaiter().GetResult();

    public async Task<NotificationDeliverySweepResult> RunAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var expiryCutoff = now - _options.MaxAge;
        var requeueCutoff = now - _options.MinAge;
        var interruptedCutoff = now - _options.InterruptedAge;
        var deliveries = _dbContext.Set<NotificationDelivery>();

        // 1. Close interrupted first attempts (claimed, outcome never recorded) without resending.
        var interruptedCandidates = await SelectIdsAsync(
            d => d.Status == DeliveryStatus.PENDING
                 && d.AttemptCount >= 1
                 && d.UpdatedAt < interruptedCutoff,
            cancellationToken);

        var interruptedIds = new List<Guid>();
        foreach (var id in interruptedCandidates)
        {
            var closed = await deliveries
                .Where(d => d.Id == id
                            && d.Status == DeliveryStatus.PENDING
                            && d.AttemptCount >= 1
                            && d.UpdatedAt < interruptedCutoff)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(d => d.Status, DeliveryStatus.FAILED)
                          .SetProperty(d => d.LastError, InterruptedReason)
                          .SetProperty(d => d.UpdatedAt, now),
                    cancellationToken);
            if (closed == 1)
                interruptedIds.Add(id);
        }

        if (interruptedIds.Count > 0)
        {
            _observer.Interrupted(interruptedIds.Count);
            _logger.LogWarning(
                "Notification delivery sweep closed {Count} interrupted first attempt(s) (PENDING, AttemptCount >= 1, claimed over {InterruptedAgeMinutes} min ago) without resending (Status FAILED, LastError {Code}); delivery outcome unknown. Ids: {DeliveryIds}",
                interruptedIds.Count,
                (int)_options.InterruptedAge.TotalMinutes,
                InterruptedCode,
                string.Join(",", interruptedIds));
        }

        // 2. Close never-attempted rows too old to send.
        var expiredCandidates = await SelectIdsAsync(
            d => d.Status == DeliveryStatus.PENDING
                 && d.AttemptCount == 0
                 && d.CreatedAt < expiryCutoff,
            cancellationToken);

        var expiredIds = new List<Guid>();
        foreach (var id in expiredCandidates)
        {
            var closed = await deliveries
                .Where(d => d.Id == id
                            && d.Status == DeliveryStatus.PENDING
                            && d.AttemptCount == 0)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(d => d.Status, DeliveryStatus.FAILED)
                          .SetProperty(d => d.LastError, ExpiredReason)
                          .SetProperty(d => d.UpdatedAt, now),
                    cancellationToken);
            if (closed == 1)
                expiredIds.Add(id);
        }

        if (expiredIds.Count > 0)
        {
            _observer.Expired(expiredIds.Count);
            _logger.LogWarning(
                "Notification delivery sweep closed {Count} never-attempted delivery row(s) older than {MaxAgeHours} h unsent (Status FAILED, LastError {Reason}). Ids: {DeliveryIds}",
                expiredIds.Count,
                _options.MaxAge.TotalHours.ToString(CultureInfo.InvariantCulture),
                ExpiredReason,
                string.Join(",", expiredIds));
        }

        // 3. Re-queue never-attempted rows whose job went missing.
        var dueCandidates = await SelectIdsAsync(
            d => d.Status == DeliveryStatus.PENDING
                 && d.AttemptCount == 0
                 && d.CreatedAt >= expiryCutoff
                 && d.UpdatedAt <= requeueCutoff,
            cancellationToken);

        var requeuedIds = new List<Guid>();
        foreach (var id in dueCandidates)
        {
            // Stamp first, enqueue only what was stamped: a row claimed, closed
            // or stamped by another sweep meanwhile drops out here.
            var stamped = await deliveries
                .Where(d => d.Id == id
                            && d.Status == DeliveryStatus.PENDING
                            && d.AttemptCount == 0
                            && d.UpdatedAt <= requeueCutoff)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.UpdatedAt, now), cancellationToken);
            if (stamped != 1)
                continue;

            var deliveryId = id;
            Expression<Action<NotificationDeliveryJob>> call =
                job => job.Execute(deliveryId, null!);

            _jobScheduler.Enqueue(call);
            requeuedIds.Add(id);
        }

        if (requeuedIds.Count > 0)
        {
            _observer.Requeued(requeuedIds.Count);
            _logger.LogWarning(
                "Notification delivery sweep re-queued {Count} never-attempted delivery row(s) older than {MinAgeSeconds} s. Ids: {DeliveryIds}",
                requeuedIds.Count,
                (int)_options.MinAge.TotalSeconds,
                string.Join(",", requeuedIds));
        }

        if (interruptedIds.Count == 0 && expiredIds.Count == 0 && requeuedIds.Count == 0)
        {
            _logger.LogDebug("Notification delivery sweep: nothing to re-queue or close.");
        }

        return new NotificationDeliverySweepResult(requeuedIds.Count, expiredIds.Count, interruptedIds.Count);
    }

    private Task<List<Guid>> SelectIdsAsync(
        Expression<Func<NotificationDelivery, bool>> predicate,
        CancellationToken cancellationToken) =>
        _dbContext.Set<NotificationDelivery>()
            .AsNoTracking()
            .Where(predicate)
            .OrderBy(d => d.CreatedAt)
            .Select(d => d.Id)
            .Take(_options.BatchSize)
            .ToListAsync(cancellationToken);
}

/// <summary>Outcome of one <see cref="NotificationDeliverySweepJob"/> run.</summary>
public sealed record NotificationDeliverySweepResult(int Requeued, int Expired, int Interrupted = 0);

/// <summary>
/// T172e — sweeper thresholds; config section <c>NotificationDeliverySweep</c>
/// (<c>MinAgeSeconds</c>, <c>MaxAgeHours</c>, <c>InterruptedAgeMinutes</c>,
/// <c>BatchSize</c>), restart-bound.
/// </summary>
public sealed class NotificationDeliverySweepOptions
{
    public const string SectionName = "NotificationDeliverySweep";

    /// <summary>A row younger than this (since its last touch) is left to its own job.</summary>
    public TimeSpan MinAge { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>A never-attempted row older than this is closed unsent.</summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromHours(12);

    /// <summary>
    /// A claimed first attempt (<c>PENDING</c>, <c>AttemptCount &gt;= 1</c>) whose
    /// claim is older than this is closed as interrupted. Default 30 minutes: a
    /// live first attempt holds that state only for one send, bounded by the
    /// channel HTTP timeout (≤ 100 s), and a Hangfire re-run after a restart or
    /// crash (SQL storage re-fetches an orphaned job within ~5 min) does not
    /// resend it anyway; 30 min is far past both, so a row closed here is never
    /// one a live run is still sending, while the row still leaves
    /// <c>PENDING</c> the same day it got stuck.
    /// </summary>
    public TimeSpan InterruptedAge { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Rows handled per step per run.</summary>
    public int BatchSize { get; init; } = 200;

    /// <summary>Reads the section; missing, non-numeric or non-positive values keep the default.</summary>
    public static NotificationDeliverySweepOptions FromConfiguration(Func<string, string?> read)
    {
        var defaults = new NotificationDeliverySweepOptions();
        return new NotificationDeliverySweepOptions
        {
            MinAge = Positive(read($"{SectionName}:MinAgeSeconds"), out var minAge)
                ? TimeSpan.FromSeconds(minAge)
                : defaults.MinAge,
            MaxAge = Positive(read($"{SectionName}:MaxAgeHours"), out var maxAge)
                ? TimeSpan.FromHours(maxAge)
                : defaults.MaxAge,
            InterruptedAge = Positive(read($"{SectionName}:InterruptedAgeMinutes"), out var interruptedAge)
                ? TimeSpan.FromMinutes(interruptedAge)
                : defaults.InterruptedAge,
            BatchSize = Positive(read($"{SectionName}:BatchSize"), out var batch)
                ? batch
                : defaults.BatchSize,
        };
    }

    private static bool Positive(string? raw, out int value) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value > 0;
}
