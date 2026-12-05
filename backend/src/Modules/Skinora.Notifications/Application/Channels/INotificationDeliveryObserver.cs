namespace Skinora.Notifications.Application.Channels;

/// <summary>
/// T172e — makes the delivery safety net visible outside the log. The API host
/// publishes it as Prometheus counters (<c>PrometheusNotificationDeliveryObserver</c>);
/// other hosts and tests get <see cref="NullNotificationDeliveryObserver"/>.
/// </summary>
/// <remarks>
/// Every call means a delivery job did not run on the normal path (enqueued
/// after the producer's commit): a requeued row lost its job, an expired row was
/// never sent, an interrupted row's first attempt stopped mid-send (outcome
/// unknown, not resent), a missing row was enqueued for a write that did not commit.
/// </remarks>
public interface INotificationDeliveryObserver
{
    /// <summary>The sweeper re-queued <paramref name="count"/> never-attempted rows.</summary>
    void Requeued(int count);

    /// <summary>The sweeper closed <paramref name="count"/> never-attempted rows as too old to send.</summary>
    void Expired(int count);

    /// <summary>
    /// The sweeper closed <paramref name="count"/> interrupted first attempts
    /// (claimed, outcome never recorded) without resending.
    /// </summary>
    void Interrupted(int count);

    /// <summary>A delivery job found no row for its id (producer rolled back, or the row was archived).</summary>
    void RowMissing();
}

/// <summary>No-op <see cref="INotificationDeliveryObserver"/> for hosts without metrics.</summary>
public sealed class NullNotificationDeliveryObserver : INotificationDeliveryObserver
{
    public static readonly NullNotificationDeliveryObserver Instance = new();

    public void Requeued(int count)
    {
    }

    public void Expired(int count)
    {
    }

    public void Interrupted(int count)
    {
    }

    public void RowMissing()
    {
    }
}
