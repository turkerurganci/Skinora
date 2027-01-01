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
/// <b>Every event is a unit of work of its own</b> (05 §5.1, ⚠ PARA). The
/// consumers share this dispatcher's context, so what a consumer tracked before
/// it failed would be written by the next save, whoever makes it: the retry then
/// wrote it a second time. The context is emptied before every event and after a
/// failure, the event's rows and its status are saved together, and a failure is
/// written past the context. A save that fails is that event's failure and
/// leaves the rest of the batch alone. With several consumers, each one is
/// committed before the next starts (<see cref="OutboxNotificationPublisher"/>).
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
    private readonly OutboxConsumerBoundary? _consumerBoundary;

    /// <param name="consumerBoundary">
    /// Registered by <c>AddOutboxModule</c>. Without it nothing half-written is
    /// saved either, but a consumer that finished runs again when a later one of
    /// the same event fails.
    /// </param>
    public OutboxDispatcher(
        AppDbContext dbContext,
        IPublisher publisher,
        IOutboxAdminAlertSink alertSink,
        IDistributedLockProvider lockProvider,
        IBackgroundJobScheduler jobScheduler,
        IOptions<OutboxOptions> options,
        TimeProvider clock,
        ILogger<OutboxDispatcher> logger,
        OutboxConsumerBoundary? consumerBoundary = null)
    {
        _dbContext = dbContext;
        _publisher = publisher;
        _alertSink = alertSink;
        _lockProvider = lockProvider;
        _jobScheduler = jobScheduler;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
        _consumerBoundary = consumerBoundary;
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
            .AsNoTracking()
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
            .AsNoTracking()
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

        if (_consumerBoundary is not null)
            _consumerBoundary.CommitFinishedConsumer = ct => _dbContext.SaveChangesAsync(ct);

        foreach (var queued in fresh.Concat(due))
            await ProcessMessageAsync(queued);
    }

    private async Task ProcessMessageAsync(OutboxMessage queued)
    {
        _dbContext.ChangeTracker.Clear();

        // Outside the try: when the database is gone the batch ends here, before
        // the consumers' outside calls and without charging the event an attempt.
        var message = await _dbContext.OutboxMessages.FirstOrDefaultAsync(m => m.Id == queued.Id);
        if (message is null || message.Status != queued.Status || message.RetryCount != queued.RetryCount)
        {
            _logger.LogInformation(
                "Outbox event {EventId} was taken by another dispatcher since this batch was read; skipped.",
                queued.Id);
            return;
        }

        try
        {
            await DeliverAsync(message);

            // A consumer that emptied the context took the row out with it.
            if (_dbContext.Entry(message).State == EntityState.Detached)
                _dbContext.Attach(message);

            message.Status = OutboxMessageStatus.PROCESSED;
            message.ProcessedAt = _clock.GetUtcNow().UtcDateTime;
            message.ErrorMessage = null;
            message.NextAttemptAt = null;
            await _dbContext.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            await RecordFailureAsync(message, ex);
        }
    }

    private async Task DeliverAsync(OutboxMessage message)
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
    }

    private async Task RecordFailureAsync(OutboxMessage message, Exception ex)
    {
        // The half-written rows end here.
        _dbContext.ChangeTracker.Clear();

        message.RetryCount += 1;
        var delay = RetryDelay(_options, message.RetryCount);
        message.Status = OutboxMessageStatus.FAILED;
        message.ProcessedAt = null;
        message.ErrorMessage = Truncate(ex.ToString(), 2000);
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
                await _dbContext.SaveChangesAsync();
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

        try
        {
            // Conditional: the failure may be the unique index telling this
            // dispatcher that another one has just finished the same event.
            var recorded = await _dbContext.OutboxMessages
                .Where(m => m.Id == message.Id && m.Status != OutboxMessageStatus.PROCESSED)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(m => m.Status, OutboxMessageStatus.FAILED)
                    .SetProperty(m => m.ErrorMessage, message.ErrorMessage)
                    .SetProperty(m => m.RetryCount, message.RetryCount)
                    .SetProperty(m => m.NextAttemptAt, message.NextAttemptAt));
            if (recorded == 0)
            {
                _logger.LogInformation(
                    "Outbox event {EventId}: another dispatcher finished it first; this failure is not recorded.",
                    message.Id);
            }
        }
        catch (Exception recordEx)
        {
            // The row stays as it was and the next poll delivers it again. The
            // rest of the batch goes on: if the database is gone, reading the
            // next event ends the batch.
            _logger.LogError(
                recordEx,
                "Outbox event {EventId}: the failure could not be written; the event is delivered again on the next poll.",
                message.Id);
        }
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
