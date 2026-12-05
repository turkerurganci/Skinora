using Prometheus;
using Skinora.API.Monitoring;
using Skinora.Notifications.Application.Channels;

namespace Skinora.API.Tests.Unit.Monitoring;

/// <summary>
/// T172e doğrulama tur 2 S4-3 — the four delivery safety-net counters keep the
/// names DEPLOY_RUNBOOK §P.8 tells the operator to query, and each observer
/// call moves its own counter only.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PrometheusNotificationDeliveryObserverTests
{
    private static readonly (string Name, Counter Counter)[] Counters =
    {
        ("skinora_backend_notification_delivery_requeued_total", PrometheusNotificationDeliveryObserver.RequeuedTotal),
        ("skinora_backend_notification_delivery_expired_total", PrometheusNotificationDeliveryObserver.ExpiredTotal),
        ("skinora_backend_notification_delivery_interrupted_total", PrometheusNotificationDeliveryObserver.InterruptedTotal),
        ("skinora_backend_notification_delivery_row_missing_total", PrometheusNotificationDeliveryObserver.RowMissingTotal),
    };

    [Fact]
    public void Counter_Names_Are_The_Ones_The_Runbook_Queries()
    {
        var runbook = File.ReadAllText(Path.Combine(RepositoryRoot(), "Docs", "DEPLOY_RUNBOOK.md"));

        foreach (var (name, counter) in Counters)
        {
            Assert.Equal(name, counter.Name);
            Assert.Contains(name, runbook);
        }
    }

    [Fact]
    public void Each_Call_Moves_Only_Its_Own_Counter()
    {
        INotificationDeliveryObserver observer = new PrometheusNotificationDeliveryObserver();

        AssertMoves(() => observer.Requeued(3), PrometheusNotificationDeliveryObserver.RequeuedTotal, 3);
        AssertMoves(() => observer.Expired(2), PrometheusNotificationDeliveryObserver.ExpiredTotal, 2);
        AssertMoves(() => observer.Interrupted(4), PrometheusNotificationDeliveryObserver.InterruptedTotal, 4);
        AssertMoves(observer.RowMissing, PrometheusNotificationDeliveryObserver.RowMissingTotal, 1);
    }

    private static void AssertMoves(Action call, Counter expected, double by)
    {
        // Counters are process-wide statics; compare deltas, not absolute values.
        var before = Counters.Select(c => c.Counter.Value).ToArray();

        call();

        for (var i = 0; i < Counters.Length; i++)
        {
            var delta = Counters[i].Counter.Value - before[i];
            Assert.Equal(ReferenceEquals(Counters[i].Counter, expected) ? by : 0, delta);
        }
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root (docker-compose.yml) not found.");
    }
}
