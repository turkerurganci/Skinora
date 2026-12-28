using Prometheus;
using Skinora.API.Services.Reconciliation;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Reconciliation;

namespace Skinora.API.Monitoring;

/// <summary>
/// T158 (i) — publishes <see cref="IReconciliationRunObserver"/> per network:
/// <c>skinora_backend_reconciliation_last_run_failed{network}</c> (1 = the
/// last round could not read the balances, 0 = it ran) and the time of the
/// last completed round. The <c>reconciliation-network-failed</c> alert fires
/// on the first; it stays raised until a later round of that network
/// completes. A network that has not run since the backend started publishes
/// nothing (the alarm cannot see it — DEPLOY_RUNBOOK §J).
/// T165 — <c>skinora_backend_reconciliation_mismatches{network,scope}</c>: the
/// mismatches the last completed round found per scope, read by the
/// <c>reconciliation-mismatch</c> money alarm (critical, Telegram + e-mail).
/// T180 — <c>skinora_backend_reconciliation_run_started_timestamp_seconds</c>
/// (0 = no round is running) and
/// <c>skinora_backend_reconciliation_last_run_duration_seconds</c>, read by the
/// <c>reconciliation-run-too-long</c> warning (08 §11.8: over one hour). The
/// first catches a round still running, the second one that ended between two
/// scrapes of the alarm. A round covers every network, one after the other.
/// </summary>
public sealed class PrometheusReconciliationRunObserver : IReconciliationRunObserver, IReconciliationRunHistory
{
    public static readonly Gauge LastRunFailed = Metrics.CreateGauge(
        "skinora_backend_reconciliation_last_run_failed",
        "1 when the last ledger reconciliation round of the network could not read its balances, 0 when it ran",
        new GaugeConfiguration { LabelNames = ["network"] });

    public static readonly Gauge LastSuccess = Metrics.CreateGauge(
        "skinora_backend_reconciliation_last_success_timestamp_seconds",
        "Unix time of the last completed ledger reconciliation round of the network",
        new GaugeConfiguration { LabelNames = ["network"] });

    public static readonly Gauge Mismatches = Metrics.CreateGauge(
        "skinora_backend_reconciliation_mismatches",
        "Ledger / chain mismatches found by the last completed reconciliation round of the network, per scope (DepositAddress, HotWallet, ColdWallet)",
        new GaugeConfiguration { LabelNames = ["network", "scope"] });

    public static readonly Gauge RunStarted = Metrics.CreateGauge(
        "skinora_backend_reconciliation_run_started_timestamp_seconds",
        "Unix time the running ledger reconciliation round started (the oldest one when two overlap); 0 when none is running");

    public static readonly Gauge LastRunDuration = Metrics.CreateGauge(
        "skinora_backend_reconciliation_last_run_duration_seconds",
        "How long the last ledger reconciliation round took, all networks together (0 until one ended since the backend started)");

    private readonly List<DateTimeOffset> _running = [];

    private readonly TimeProvider _clock;
    private readonly object _lock = new();
    private readonly Dictionary<BlockchainNetwork, (DateTime At, bool Succeeded)> _runs = [];
    private readonly Dictionary<(BlockchainNetwork Network, ReconciliationScope Scope), int> _mismatches = [];

    public PrometheusReconciliationRunObserver(TimeProvider clock)
    {
        _clock = clock;
    }

    public void Report(BlockchainNetwork network, bool succeeded)
    {
        lock (_lock) _runs[network] = (_clock.GetUtcNow().UtcDateTime, succeeded);

        var label = network.ToString();
        LastRunFailed.WithLabels(label).Set(succeeded ? 0 : 1);
        if (succeeded)
        {
            LastSuccess.WithLabels(label).Set(_clock.GetUtcNow().ToUnixTimeSeconds());
        }
    }

    public void ReportMismatches(BlockchainNetwork network, ReconciliationScope scope, int mismatches)
    {
        lock (_lock) _mismatches[(network, scope)] = mismatches;
        Mismatches.WithLabels(network.ToString(), scope.ToString()).Set(mismatches);
    }

    /// <inheritdoc/>
    public IDisposable BeginRun()
    {
        var startedAt = _clock.GetUtcNow();
        lock (_lock)
        {
            _running.Add(startedAt);
            PublishRunning();
        }
        return new Run(this, startedAt);
    }

    private void EndRun(DateTimeOffset startedAt)
    {
        lock (_lock)
        {
            _running.Remove(startedAt);
            PublishRunning();
            LastRunDuration.Set((_clock.GetUtcNow() - startedAt).TotalSeconds);
        }
    }

    private void PublishRunning() =>
        RunStarted.Set(_running.Count == 0 ? 0 : _running.Min().ToUnixTimeSeconds());

    private sealed class Run(PrometheusReconciliationRunObserver owner, DateTimeOffset startedAt) : IDisposable
    {
        private bool _ended;

        public void Dispose()
        {
            if (_ended) return;
            _ended = true;
            owner.EndRun(startedAt);
        }
    }

    /// <inheritdoc/>
    public ReconciliationRunSnapshot? LastRun(BlockchainNetwork network)
    {
        lock (_lock)
        {
            if (!_runs.TryGetValue(network, out var run)) return null;
            var counts = _mismatches.Where(m => m.Key.Network == network).Select(m => m.Value).ToList();
            return new ReconciliationRunSnapshot(
                run.At, run.Succeeded, counts.Count == 0 ? null : counts.Sum());
        }
    }
}
