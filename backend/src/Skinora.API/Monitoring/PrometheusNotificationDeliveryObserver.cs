using Prometheus;
using Skinora.Notifications.Application.Channels;

namespace Skinora.API.Monitoring;

/// <summary>
/// T172e — publishes <see cref="INotificationDeliveryObserver"/> as four counters:
/// <c>skinora_backend_notification_delivery_requeued_total</c> (the sweeper gave a
/// never-attempted row a new job), <c>skinora_backend_notification_delivery_expired_total</c>
/// (the sweeper closed a never-attempted row unsent),
/// <c>skinora_backend_notification_delivery_interrupted_total</c> (the sweeper
/// closed an interrupted first attempt without resending; outcome unknown) and
/// <c>skinora_backend_notification_delivery_row_missing_total</c> (a job found no
/// row). On the normal path all four stay flat; a rise means a job was lost, a
/// send was cut off mid-flight or a producer rolled back (DEPLOY_RUNBOOK §P.8).
/// </summary>
/// <remarks>Unlabelled counters, so every series exists at 0 from the first scrape.</remarks>
public sealed class PrometheusNotificationDeliveryObserver : INotificationDeliveryObserver
{
    public static readonly Counter RequeuedTotal = Metrics.CreateCounter(
        "skinora_backend_notification_delivery_requeued_total",
        "Never-attempted notification delivery rows re-queued by the delivery sweeper");

    public static readonly Counter ExpiredTotal = Metrics.CreateCounter(
        "skinora_backend_notification_delivery_expired_total",
        "Never-attempted notification delivery rows closed unsent by the delivery sweeper (too old)");

    public static readonly Counter InterruptedTotal = Metrics.CreateCounter(
        "skinora_backend_notification_delivery_interrupted_total",
        "Interrupted first delivery attempts (claimed, outcome never recorded) closed by the delivery sweeper without resending");

    public static readonly Counter RowMissingTotal = Metrics.CreateCounter(
        "skinora_backend_notification_delivery_row_missing_total",
        "Notification delivery jobs that found no delivery row");

    public void Requeued(int count) => RequeuedTotal.Inc(count);

    public void Expired(int count) => ExpiredTotal.Inc(count);

    public void Interrupted(int count) => InterruptedTotal.Inc(count);

    public void RowMissing() => RowMissingTotal.Inc();
}
