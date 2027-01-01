using Prometheus;
using Skinora.Marketplace.Application.Orders;
using Skinora.Shared.Enums;

namespace Skinora.API.Monitoring;

/// <summary>T194 — marketplace orders closed before the seller's approval (05 §12.12), by reason and network.</summary>
public sealed class PrometheusOrderClosingObserver : IOrderClosingObserver
{
    public static readonly Counter Closings = Metrics.CreateCounter(
        "skinora_backend_market_orders_closed_total",
        "Marketplace orders closed before the seller's approval, by reason and network",
        new CounterConfiguration { LabelNames = ["reason", "network"] });

    public void Closed(MarketplaceOrderCloseReason reason, BlockchainNetwork network) =>
        Closings.WithLabels(reason.ToString(), network.ToString()).Inc();
}
