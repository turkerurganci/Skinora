using Prometheus;
using Skinora.Marketplace.Application.Listings;

namespace Skinora.API.Monitoring;

/// <summary>T189 — how long the marketplace's list queries take (05 §12.12 "liste sorgusunun süresi").</summary>
/// <remarks>Answers taken from the cache are not counted: no query ran.</remarks>
public sealed class PrometheusMarketplaceListQueryObserver : IMarketplaceListQueryObserver
{
    public static readonly Histogram Duration = Metrics.CreateHistogram(
        "skinora_backend_market_list_query_seconds",
        "Duration of the marketplace list, product and seller page queries",
        new HistogramConfiguration
        {
            LabelNames = ["endpoint"],
            Buckets = [0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10],
        });

    public void Observed(string endpoint, TimeSpan duration) =>
        Duration.WithLabels(endpoint).Observe(duration.TotalSeconds);
}
