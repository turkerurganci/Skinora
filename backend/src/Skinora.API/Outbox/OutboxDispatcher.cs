using System.Text.Json;
using MediatR;
using Medallion.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Outbox;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;

namespace Skinora.API.Outbox;

/// <summary>
/// Default <see cref="IOutboxDispatcher"/> — self-rescheduling Hangfire job
/// that drains the <c>OutboxMessages</c> table (09 §13.4, 05 §5.1).
/// </summary>
/// <remarks>
/// <para>
/// Each invocation acquires a Medallion distributed lock named
/// <c>outbox-dispatcher</c> with a non-blocking timeout. If another instance
/// holds the lock the iteration sits out and the rescheduled chain continues.
/// The lock keeps two batches apart; it does not keep the chain single. That is
/// <c>JobChainFilter</c> (T223, 09 §13.4 tekillik garantisi).
/// </para>
/// <para>
/// Each iteration reads the oldest <c>PENDING</c> rows first and then the
/// <c>FAILED</c> rows whose <see cref="OutboxMessage.NextAttemptAt"/> has
/// passed (06 §3.18 retry semantiği, T150). Each row is deserialized using its
/// persisted <see cref="OutboxMessage.EventType"/>, published via
/// <see cref="IPublisher.Publish(object, CancellationToken)"/>, and the
/// status is flipped to <c>PROCESSED</c>. On exception the row's status is
/// set to <c>FAILED</c>, <see cref="OutboxMessage.RetryCount"/> is
/// incremented, the next attempt is pushed out by an exponential backoff
/// (capped), and on the attempt that reaches the configured max retry the
/// <see cref="IOutboxAdminAlertSink"/> hook is invoked — once. A failing row
/// is never dropped: it keeps retrying at the capped backoff, because the
/// events that fail this way (another network's monitor start while its
/// service is down) must still be delivered when the service returns.
/// </para>
/// <para>
/// Rescheduling is wrapped in a <c>try/finally</c> so an exception in the
/// batch never breaks the chain. A next run that is lost afterwards, inside
/// Hangfire, is made up for by <c>JobChainKeeper</c> (T223, 09 §13.4 hata
/// dayanıklılığı).
/// </para>
/// </remarks>
public class OutboxDispatcher : IOutboxDispatcher
{
    /// <summary>
    /// Distributed lock name. Public so tests and operators can reference it.
    /// </summary>
    public const string LockName = "outbox-dispatcher";

    private readonly AppDbContext _dbContext;
    private readonly IPublisher _publisher;
    private readonly IOutboxAdminAlertSink _alertSink;
    private readonly IDistributedLockProvider _lockProvider;
    private readonly IBackgroundJobScheduler _jobScheduler;
    private readonly OutboxOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<OutboxDispatcher> _logger;

    public OutboxDispatcher(
        AppDbContext dbContext,
        IPublisher publisher,
        IOutboxAdminAlertSink alertSink,
        IDistributedLockProvider lockProvider,
        IBackgroundJobScheduler jobScheduler,
        IOptions<OutboxOptions> options,
        TimeProvider clock,
        ILogger<OutboxDispatcher> logger)
    {
        _dbContext = dbContext;
        _publisher = publisher;
        _alertSink = alertSink;
        _lockProvider = lockProvider;
        _jobScheduler = jobScheduler;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task ProcessAndRescheduleAsync()
    {
        try
        {
            var lockTimeout = TimeSpan.FromSeconds(_options.LockAcquireTimeoutSeconds);

            await using var handle = await _lockProvider
                .CreateLock(LockName)
                .TryAcquireAsync(lockTimeout, CancellationToken.None);

            if (handle is null)
            {
                _logger.LogDebug("Outbox dispatcher skipped — distributed lock held by another instance.");
                return;
            }

            await ProcessBatchAsync();
        }
        catch (Exception ex)
        {
            // Swallow at the chain boundary so the finally block can still
            // schedule the next iteration. Per-message failures are handled
            // inside ProcessBatchAsync; this catch only fires for catastrophic
            // failures (DB unreachable, lock provider crash etc.).
            _logger.LogError(ex, "Outbox dispatcher iteration failed.");
        }
        finally
        {
            try
            {
                _jobScheduler.Schedule<IOutboxDispatcher>(
                    d => d.ProcessAndRescheduleAsync(),
                    TimeSpan.FromSeconds(_options.PollingIntervalSeconds));
            }
            catch (Exception scheduleEx)
            {
                // T223 — the job chain keeper notices the silence and queues a
                // new link.
                _logger.LogCritical(
                    scheduleEx,
                    "Outbox dispatcher could not reschedule itself — the job chain keeper restarts the chain.");
            }
        }
    }

    private async Task ProcessBatchAsync()
    {
        var now = _clock.GetUtcNow().UtcDateTime;

        // T150 (OutboxNoBackoffOrDeadLetter, T148 validation N1). Fresh rows and
        // retries are read separately. Before, PENDING and FAILED were one
        // oldest-first batch re-read on every poll: enough failures — a
        // configured-but-unreachable network's monitor starts, say — took every
        // slot, and every other event (TRON's included) waited behind them for
        // good. Now fresh rows come first and are dispatched first; a failed
        // row is only read once its backoff has passed, into the slots fresh
        // rows left plus RetrySlotsPerBatch kept for retries.
        var fresh = await _dbContext.OutboxMessages
            .Where(m => m.Status == OutboxMessageStatus.PENDING)
            // CreatedAt alone left ties undefined: rows published in one unit of
            // work share it, because DateTime.UtcNow resolves far coarser than
            // the gap between two Add calls. Sequence breaks those ties in
            // publish order (T140-OutboxDispatchOrderNonDeterministic).
            .OrderBy(m => m.CreatedAt)
            .ThenBy(m => m.Sequence)
            .Take(_options.BatchSize)
            .ToListAsync();

        var retrySlots = Math.Max(_options.BatchSize - fresh.Count, _options.RetrySlotsPerBatch);
        var due = await _dbContext.OutboxMessages
            .Where(m => m.Status == OutboxMessageStatus.FAILED
                        && (m.NextAttemptAt == null || m.NextAttemptAt <= now))
            // Longest-waiting retry first (a pre-T150 row has no stamp and
            // sorts first), so a few rows that fail fast cannot keep the slots
            // from the rest of the failures; publish order breaks ties.
            .OrderBy(m => m.NextAttemptAt)
            .ThenBy(m => m.CreatedAt)
            .ThenBy(m => m.Sequence)
            .Take(retrySlots)
            .ToListAsync();

        var batch = fresh.Concat(due).ToList();
        if (batch.Count == 0)
            return;

        foreach (var message in batch)
        {
            try
            {
                var concreteType = OutboxEventTypeName.Resolve(message.EventType)
                    ?? throw new InvalidOperationException(
                        $"Unknown outbox event type '{message.EventType}'.");

                var deserialized = JsonSerializer.Deserialize(
                    message.Payload,
                    concreteType,
                    OutboxService.PayloadSerializerOptions)
                    ?? throw new InvalidOperationException(
                        $"Outbox payload for event {message.Id} ({message.EventType}) deserialized to null.");

                if (deserialized is not IDomainEvent)
                {
                    throw new InvalidOperationException(
                        $"Outbox event type '{message.EventType}' does not implement IDomainEvent.");
                }

                // IPublisher.Publish(object) dispatches by runtime type so
                // every INotificationHandler<TConcreteEvent> registered in
                // DI receives the call.
                await _publisher.Publish(deserialized);

                message.Status = OutboxMessageStatus.PROCESSED;
                message.ProcessedAt = _clock.GetUtcNow().UtcDateTime;
                message.ErrorMessage = null;
                message.NextAttemptAt = null;
            }
            catch (Exception ex)
            {
                message.Status = OutboxMessageStatus.FAILED;
                message.ErrorMessage = Truncate(ex.ToString(), 2000);
                message.RetryCount += 1;
                var delay = RetryDelay(_options, message.RetryCount);
                message.NextAttemptAt = _clock.GetUtcNow().UtcDateTime.Add(delay);

                _logger.LogWarning(
                    ex,
                    "Outbox event {EventId} ({EventType}) failed on attempt {RetryCount} (alert at {MaxRetry}); next attempt in {Delay}.",
                    message.Id,
                    message.EventType,
                    message.RetryCount,
                    _options.MaxRetryCount,
                    delay);

                // Once, on the attempt that reaches the threshold — the row
                // keeps retrying at the capped backoff afterwards, and an alert
                // per retry would repeat the same news every 15 minutes.
                if (message.RetryCount == _options.MaxRetryCount)
                {
                    try
                    {
                        await _alertSink.RaiseMaxRetryExceededAsync(message);
                    }
                    catch (Exception alertEx)
                    {
                        // Alert sink failure must not abort the batch.
                        _logger.LogError(
                            alertEx,
                            "Outbox admin alert sink failed for event {EventId}.",
                            message.Id);
                    }
                }
            }
        }

        await _dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Backoff before the next attempt of a row that has failed
    /// <paramref name="retryCount"/> times: base · 2^(retryCount−1), capped.
    /// </summary>
    public static TimeSpan RetryDelay(OutboxOptions options, int retryCount)
    {
        var baseSeconds = Math.Max(1, options.RetryBackoffBaseSeconds);
        var maxSeconds = Math.Max(baseSeconds, options.RetryBackoffMaxSeconds);
        // 2^30 already exceeds any sane cap; clamp the exponent so the shift
        // cannot overflow for a row that has failed for weeks.
        var exponent = Math.Clamp(retryCount - 1, 0, 30);
        var seconds = Math.Min((double)baseSeconds * (1L << exponent), maxSeconds);
        return TimeSpan.FromSeconds(seconds);
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
