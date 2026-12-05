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
/// T172e — periodic safety net for <see cref="NotificationDelivery"/> rows that
/// are <see cref="DeliveryStatus.PENDING"/> and were never attempted
/// (<c>AttemptCount = 0</c>): re-queues them, or closes them unsent when they are
/// too old to be useful (05 §7.6).
/// </summary>
/// <remarks>
/// <para>
/// <b>Re-queue:</b> a row whose last touch (<c>UpdatedAt</c>; the insert time
/// for a fresh row) is at least <see cref="NotificationDeliverySweepOptions.MinAge"/>
/// old gets a new <see cref="NotificationDeliveryJob"/>. The sweep stamps
/// <c>UpdatedAt</c>, so the same row is re-queued at most once per
/// <c>MinAge</c>. A row whose commit-time job is still waiting in the queue may
/// get a second job: the job's first-attempt rule and RowVersion claim let only
/// one of them send.
/// </para>
/// <para>
/// <b>Close:</b> a never-attempted row older than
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
/// Both updates are conditional (<c>Status = PENDING AND AttemptCount = 0</c>)
/// and run as single statements, so a job that has claimed the row in the
/// meantime is never overwritten, and a job that read the row before the
/// sweep fails its RowVersion claim instead of sending.
/// </para>
/// </remarks>
[AutomaticRetry(Attempts = 0)] // Recurring — the next run is the retry.
public sealed class NotificationDeliverySweepJob
{
    public const string RecurringJobId = "notification-delivery-sweep";

    /// <summary>Every two minutes.</summary>
    public const string DefaultCron = "*/2 * * * *";

    /// <summary><c>LastError</c> of a row closed unsent.</summary>
    public const string ExpiredReason = "EXPIRED_NOT_SENT: never attempted; closed by the delivery sweeper as too old to send.";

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

    /// <summary>Hangfire entry point (synchronous signature, see <see cref="NotificationDeliveryJob.Execute"/>).</summary>
    public void Execute() => RunAsync(CancellationToken.None).GetAwaiter().GetResult();

    public async Task<NotificationDeliverySweepResult> RunAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var expiryCutoff = now - _options.MaxAge;
        var requeueCutoff = now - _options.MinAge;
        var deliveries = _dbContext.Set<NotificationDelivery>();

        // 1. Close rows too old to send.
        var expiredIds = await deliveries
            .AsNoTracking()
            .Where(d => d.Status == DeliveryStatus.PENDING
                        && d.AttemptCount == 0
                        && d.CreatedAt < expiryCutoff)
            .OrderBy(d => d.CreatedAt)
            .Select(d => d.Id)
            .Take(_options.BatchSize)
            .ToListAsync(cancellationToken);

        var expired = 0;
        if (expiredIds.Count > 0)
        {
            expired = await deliveries
                .Where(d => expiredIds.Contains(d.Id)
                            && d.Status == DeliveryStatus.PENDING
                            && d.AttemptCount == 0)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(d => d.Status, DeliveryStatus.FAILED)
                          .SetProperty(d => d.LastError, ExpiredReason)
                          .SetProperty(d => d.UpdatedAt, now),
                    cancellationToken);
        }

        if (expired > 0)
        {
            _observer.Expired(expired);
            _logger.LogWarning(
                "Notification delivery sweep closed {Count} never-attempted delivery row(s) older than {MaxAgeHours} h unsent (Status FAILED, LastError {Reason}). Ids: {DeliveryIds}",
                expired,
                _options.MaxAge.TotalHours.ToString(CultureInfo.InvariantCulture),
                ExpiredReason,
                string.Join(",", expiredIds));
        }

        // 2. Re-queue never-attempted rows whose job went missing.
        var dueIds = await deliveries
            .AsNoTracking()
            .Where(d => d.Status == DeliveryStatus.PENDING
                        && d.AttemptCount == 0
                        && d.CreatedAt >= expiryCutoff
                        && d.UpdatedAt <= requeueCutoff)
            .OrderBy(d => d.CreatedAt)
            .Select(d => d.Id)
            .Take(_options.BatchSize)
            .ToListAsync(cancellationToken);

        var requeued = 0;
        if (dueIds.Count > 0)
        {
            // Stamp first: a row claimed or closed meanwhile drops out here.
            requeued = await deliveries
                .Where(d => dueIds.Contains(d.Id)
                            && d.Status == DeliveryStatus.PENDING
                            && d.AttemptCount == 0)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.UpdatedAt, now), cancellationToken);

            foreach (var deliveryId in dueIds)
            {
                Expression<Action<NotificationDeliveryJob>> call =
                    job => job.Execute(deliveryId, null!);

                _jobScheduler.Enqueue(call);
            }
        }

        if (requeued > 0)
        {
            _observer.Requeued(requeued);
            _logger.LogWarning(
                "Notification delivery sweep re-queued {Count} never-attempted delivery row(s) older than {MinAgeSeconds} s. Ids: {DeliveryIds}",
                requeued,
                (int)_options.MinAge.TotalSeconds,
                string.Join(",", dueIds));
        }
        else
        {
            _logger.LogDebug("Notification delivery sweep: nothing to re-queue or close.");
        }

        return new NotificationDeliverySweepResult(requeued, expired);
    }
}

/// <summary>Outcome of one <see cref="NotificationDeliverySweepJob"/> run.</summary>
public sealed record NotificationDeliverySweepResult(int Requeued, int Expired);

/// <summary>
/// T172e — sweeper thresholds; config section <c>NotificationDeliverySweep</c>
/// (<c>MinAgeSeconds</c>, <c>MaxAgeHours</c>, <c>BatchSize</c>), restart-bound.
/// </summary>
public sealed class NotificationDeliverySweepOptions
{
    public const string SectionName = "NotificationDeliverySweep";

    /// <summary>A row younger than this (since its last touch) is left to its own job.</summary>
    public TimeSpan MinAge { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>A never-attempted row older than this is closed unsent.</summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromHours(12);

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
            BatchSize = Positive(read($"{SectionName}:BatchSize"), out var batch)
                ? batch
                : defaults.BatchSize,
        };
    }

    private static bool Positive(string? raw, out int value) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value > 0;
}
