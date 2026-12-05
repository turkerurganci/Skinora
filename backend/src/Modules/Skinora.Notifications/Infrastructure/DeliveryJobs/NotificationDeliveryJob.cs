using System.Linq.Expressions;
using Hangfire;
using Hangfire.Server;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Channels;
using Skinora.Notifications.Application.Templates;
using Skinora.Notifications.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;

namespace Skinora.Notifications.Infrastructure.DeliveryJobs;

/// <summary>
/// Hangfire job that runs a single <see cref="NotificationDelivery"/> through
/// its <see cref="INotificationChannelHandler"/> and records the outcome
/// (05 §7.5 retry policy; 08 §4.3 deferred-tier escalation introduced by T78).
/// </summary>
/// <remarks>
/// <para>
/// <b>Two-tier retry policy (T78):</b>
/// </para>
/// <list type="bullet">
///   <item><b>Immediate tier (this job):</b> initial run + Hangfire
///         <see cref="AutomaticRetryAttribute"/> retries at 1 dk / 5 dk / 15 dk
///         (matches 05 §7.5). On the final transient failure the row is
///         flipped to <see cref="DeliveryStatus.DEFERRED"/> and a
///         <see cref="DeferredNotificationDeliveryJob"/> is scheduled 30 dk
///         out — the throw is swallowed so Hangfire records "Succeeded"
///         (the deferred tier owns the retry from here).</item>
///   <item><b>Deferred tier:</b> three further attempts at 30 dk / 1 sa /
///         4 sa managed explicitly by <see cref="DeferredNotificationDeliveryJob"/>.</item>
/// </list>
/// <para>
/// <b>Exception classification:</b>
/// </para>
/// <list type="bullet">
///   <item><see cref="PermanentChannelDeliveryException"/> — flip to FAILED,
///         fire admin alert, swallow the throw (no retry, no deferred).</item>
///   <item><see cref="TransientChannelDeliveryException"/> — re-throw on
///         intermediate attempts so Hangfire retries; on the final attempt
///         flip to DEFERRED + schedule tier 1.</item>
///   <item>Any other <see cref="Exception"/> — conservatively treated as
///         transient (mirrors pre-T78 behaviour so untouched stub
///         channels keep working).</item>
/// </list>
/// </remarks>
[AutomaticRetry(
    Attempts = MaxRetryAttempts,
    DelaysInSeconds = new[] { 60, 300, 900 },
    OnAttemptsExceeded = AttemptsExceededAction.Fail)]
public sealed class NotificationDeliveryJob
{
    /// <summary>
    /// Number of automatic retries. With Hangfire semantics this means total
    /// attempts = 1 (initial) + 3 (retries) = 4 — matched 1 : 1 to the three
    /// backoff entries in 05 §7.5.
    /// </summary>
    public const int MaxRetryAttempts = 3;

    /// <summary>
    /// Delay between the immediate-tier final attempt and the first
    /// deferred-tier attempt (08 §4.3 — 30 dakika).
    /// </summary>
    internal static readonly TimeSpan FirstDeferredDelay = TimeSpan.FromMinutes(30);

    private readonly AppDbContext _dbContext;
    private readonly IEnumerable<INotificationChannelHandler> _channelHandlers;
    private readonly INotificationTemplateResolver _templateResolver;
    private readonly INotificationAdminAlertSink _alertSink;
    private readonly IBackgroundJobScheduler _jobScheduler;
    private readonly INotificationDeliveryObserver _observer;
    private readonly ILogger<NotificationDeliveryJob> _logger;

    public NotificationDeliveryJob(
        AppDbContext dbContext,
        IEnumerable<INotificationChannelHandler> channelHandlers,
        INotificationTemplateResolver templateResolver,
        INotificationAdminAlertSink alertSink,
        IBackgroundJobScheduler jobScheduler,
        INotificationDeliveryObserver observer,
        ILogger<NotificationDeliveryJob> logger)
    {
        _dbContext = dbContext;
        _channelHandlers = channelHandlers;
        _templateResolver = templateResolver;
        _alertSink = alertSink;
        _jobScheduler = jobScheduler;
        _observer = observer;
        _logger = logger;
    }

    /// <summary>
    /// Hangfire entry point — its expression serializer requires a synchronous
    /// signature (T32 RefreshTokenCleanupJob mirrors this shape). The core
    /// work lives in <see cref="RunAsync"/> so integration tests can inject an
    /// explicit attempt number without instantiating a Hangfire
    /// <see cref="PerformContext"/>.
    /// </summary>
    public void Execute(Guid deliveryId, PerformContext? context)
    {
        var cancellationToken = context?.CancellationToken?.ShutdownToken
                                ?? CancellationToken.None;
        var attemptNumber = (context?.GetJobParameter<int>("RetryCount") ?? 0) + 1;

        RunAsync(deliveryId, attemptNumber, cancellationToken).GetAwaiter().GetResult();
    }

    public async Task RunAsync(
        Guid deliveryId,
        int attemptNumber,
        CancellationToken cancellationToken)
    {
        var delivery = await _dbContext.Set<NotificationDelivery>()
            .FirstOrDefaultAsync(d => d.Id == deliveryId, cancellationToken);

        if (delivery is null)
        {
            // T172e — jobs are enqueued after the producer's commit
            // (NotificationDeliveryEnqueueInterceptor), so a missing row means
            // the write rolled back or the row was archived. Not silent: a
            // warning + metric, and if the row does commit later (a commit EF
            // did not see) NotificationDeliverySweepJob re-queues it.
            _observer.RowMissing();
            _logger.LogWarning(
                "NotificationDelivery {DeliveryId} not found — job skipped (producer rolled back or row archived; a later commit is re-queued by the delivery sweeper).",
                deliveryId);
            return;
        }

        if (delivery.Status == DeliveryStatus.SENT)
        {
            // Idempotency at row level — duplicate enqueue or replay should
            // not trigger a second external send.
            return;
        }

        if (delivery.Status == DeliveryStatus.FAILED && delivery.AttemptCount == 0)
        {
            // T172e — closed by the sweeper as too old to send (never attempted).
            _logger.LogInformation(
                "NotificationDelivery {DeliveryId} was closed unsent ({LastError}) — job skipped.",
                delivery.Id,
                delivery.LastError);
            return;
        }

        if (attemptNumber == 1
            && (delivery.Status != DeliveryStatus.PENDING || delivery.AttemptCount != 0))
        {
            // T172e — the first attempt belongs to exactly one job. The
            // commit-time job and a sweeper job can both exist for one row;
            // whichever claims the row first owns it (and its Hangfire
            // retries), the other one stops here.
            _logger.LogInformation(
                "NotificationDelivery {DeliveryId} already attempted ({Status}, AttemptCount={AttemptCount}) — duplicate first-attempt job skipped.",
                delivery.Id,
                delivery.Status,
                delivery.AttemptCount);
            return;
        }

        var notification = await _dbContext.Set<Notification>()
            .FirstOrDefaultAsync(n => n.Id == delivery.NotificationId, cancellationToken)
            ?? throw new InvalidOperationException(
                $"Notification {delivery.NotificationId} referenced by delivery {delivery.Id} is missing.");

        var handler = _channelHandlers.FirstOrDefault(h => h.Channel == delivery.Channel)
            ?? throw new InvalidOperationException(
                $"No INotificationChannelHandler registered for channel {delivery.Channel}.");

        // T172e — claim the attempt before sending. The save is guarded by the
        // row's RowVersion (09 §10.4): if a concurrent job (or the sweeper)
        // changed the row since it was read, the save fails and this job
        // stops without sending — the same row is never sent twice.
        delivery.AttemptCount += 1;
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            _logger.LogInformation(
                "NotificationDelivery {DeliveryId} was claimed by another run — job skipped.",
                delivery.Id);
            return;
        }

        var rendered = new RenderedNotificationTemplate(notification.Title, notification.Body);

        try
        {
            await handler.SendAsync(delivery.TargetExternalId, rendered, cancellationToken);

            delivery.Status = DeliveryStatus.SENT;
            delivery.SentAt = DateTime.UtcNow;
            delivery.LastError = null;

            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (PermanentChannelDeliveryException pex)
        {
            // 422 / auth / config errors — retrying cannot help. Flip the row
            // to FAILED, fire the alert, and swallow so Hangfire does not
            // schedule the next retry attempt.
            delivery.Status = DeliveryStatus.FAILED;
            delivery.LastError = Truncate(pex.Message, 1000);
            await _dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogWarning(
                pex,
                "Notification delivery {DeliveryId} permanently failed on attempt {Attempt}.",
                delivery.Id,
                attemptNumber);

            await _alertSink.RaiseDeliveryExhaustedAsync(delivery, cancellationToken);
        }
        catch (Exception ex)
        {
            // Transient failure (or an unknown exception type that we
            // conservatively treat as transient — pre-T78 behaviour).
            var isFinalAttempt = attemptNumber > MaxRetryAttempts;

            if (isFinalAttempt)
            {
                // Immediate-tier budget exhausted — hand the row off to the
                // deferred tier (30 dk / 1 sa / 4 sa per 08 §4.3). Swallow
                // the throw so Hangfire marks this job "Succeeded"; the
                // deferred-tier job is the sole retry authority from here.
                delivery.Status = DeliveryStatus.DEFERRED;
                delivery.LastError = Truncate(ex.Message, 1000);
                await _dbContext.SaveChangesAsync(cancellationToken);

                Expression<Action<DeferredNotificationDeliveryJob>> call =
                    job => job.Execute(delivery.Id, DeferredNotificationDeliveryJob.FirstTier, null!);

                var jobId = _jobScheduler.Schedule(call, FirstDeferredDelay);

                _logger.LogWarning(
                    ex,
                    "Notification delivery {DeliveryId} exhausted immediate retries — deferred (tier 1, jobId={JobId}).",
                    delivery.Id,
                    jobId);

                return;
            }

            delivery.Status = DeliveryStatus.FAILED;
            delivery.LastError = Truncate(ex.Message, 1000);
            await _dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogWarning(
                ex,
                "Notification delivery {DeliveryId} failed on attempt {Attempt}/{MaxAttempt}.",
                delivery.Id,
                attemptNumber,
                MaxRetryAttempts + 1);

            // Re-throw so Hangfire's AutomaticRetry pipeline picks the row up
            // for the next backoff window.
            throw;
        }
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
