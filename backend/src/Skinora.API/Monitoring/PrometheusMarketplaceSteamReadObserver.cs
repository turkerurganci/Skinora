using Prometheus;
using Skinora.Marketplace.Application.SteamReads;

namespace Skinora.API.Monitoring;

/// <summary>
/// T186 — how the marketplace's Steam reads end (05 §12.12). The "busy" answers
/// per operation are the <c>result="busy"</c> series; the requests themselves
/// are counted by the Steam service, by class.
/// </summary>
public sealed class PrometheusMarketplaceSteamReadObserver : IMarketplaceSteamReadObserver
{
    public static readonly Counter Results = Metrics.CreateCounter(
        "skinora_backend_market_steam_read_results_total",
        "Marketplace operations that needed Steam, by operation and result",
        new CounterConfiguration { LabelNames = ["operation", "result"] });

    public void Observed(string operation, string result) => Results.WithLabels(operation, result).Inc();
}
