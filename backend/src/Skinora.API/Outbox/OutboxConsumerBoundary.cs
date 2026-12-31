using MediatR;

namespace Skinora.API.Outbox;

/// <summary>
/// Where one consumer of an outbox event ends and the next begins (05 §5.1). The
/// dispatcher sets <see cref="CommitFinishedConsumer"/> while it delivers an
/// event; anyone else who publishes through MediatR leaves it empty and saves
/// for itself. Scoped, like the context it commits.
/// </summary>
public sealed class OutboxConsumerBoundary
{
    /// <summary>
    /// Saves what the consumers that have returned wrote, together with their
    /// <c>ProcessedEvents</c> marks.
    /// </summary>
    public Func<CancellationToken, Task>? CommitFinishedConsumer { get; set; }
}

/// <summary>
/// Runs the consumers of an event one after the other, like MediatR's own
/// publisher, and commits the finished ones before the next one starts.
/// </summary>
/// <remarks>
/// A consumer that fails takes only its own rows down: the ones before it are
/// already committed with their marks, so their recipients do not wait for the
/// failing one and the retry skips them. The last consumer's rows are left to
/// the dispatcher, which saves them with the event's status.
/// </remarks>
public sealed class OutboxNotificationPublisher(OutboxConsumerBoundary boundary) : INotificationPublisher
{
    public async Task Publish(
        IEnumerable<NotificationHandlerExecutor> handlerExecutors,
        INotification notification,
        CancellationToken cancellationToken)
    {
        var first = true;
        foreach (var consumer in handlerExecutors)
        {
            if (!first && boundary.CommitFinishedConsumer is { } commit)
                await commit(cancellationToken);
            first = false;

            await consumer.HandlerCallback(notification, cancellationToken);
        }
    }
}
