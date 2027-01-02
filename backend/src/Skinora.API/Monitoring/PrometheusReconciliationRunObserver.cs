using System.Globalization;
using Prometheus;
using Skinora.API.Services.Reconciliation;
using Skinora.Platform.Application.Wallets;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Reconciliation;

namespace Skinora.API.Monitoring;

/// <summary>
/// T158 (i) — publishes <see cref="IReconciliationRunObserver"/> per network:
/// <c>skinora_backend_reconciliation_last_run_failed{network}</c> (1 = the
/// last round could not read the balances, 0 = it ran) and the time of the
/// last completed round. The <c>reconciliation-network-failed</c> alert fires
/// on the first; it stays raised until a later round of that network
/// completes. T226 — results survive a restart (<see cref="LastResultRestorer"/>);
/// a network that never ran publishes nothing (the alarm cannot see it —
/// DEPLOY_RUNBOOK §J).
/// T165 — <c>skinora_backend_reconciliation_mismatches{network,scope}</c>: the
/// mismatches the last completed round found per scope, read by the
/// <c>reconciliation-mismatch</c> money alarm (critical, Telegram + e-mail).
/// T180 — <c>skinora_backend_reconciliation_run_started_timestamp_seconds</c>
/// (0 = no round is running) and
/// <c>skinora_backend_reconciliation_last_run_duration_seconds</c>, read by the
/// <c>reconciliation-run-too-long</c> warning (08 §11.8: over one hour). The
/// first catches a round still running, the second one that ended between two
/// scrapes of the alarm. A round covers every network, one after the other.
/// T229 — <c>skinora_backend_reconciliation_schedule_gap_seconds</c>: the longest
/// time the schedule leaves between two rounds, set by
/// <see cref="ReconciliationJobRegistrar"/>. <c>reconciliation-overdue</c> compares
/// the age of the last success with it: a round that never runs reports nothing.
/// </summary>
public sealed class PrometheusReconciliationRunObserver
    : IReconciliationRunObserver, IReconciliationRunHistory, ILastResultPublisher
{
    /// <summary>Name of the check in the <see cref="ILastResultStore"/>.</summary>
    public const string Check = "reconciliation";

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

    public static readonly Gauge LastRunDuration = CreateLastRunDuration(Metrics.DefaultFactory);

    /// <summary>
    /// The longest time between two rounds of the schedule. Starts at the default
    /// schedule's: a 0 would read every stored result as overdue.
    /// </summary>
    public static readonly Gauge ScheduleGap = CreateScheduleGap(Metrics.DefaultFactory);

    private readonly List<DateTimeOffset> _running = [];

    private readonly TimeProvider _clock;
    private readonly ILastResultStore? _store;
    private readonly object _lock = new();
    private readonly Dictionary<BlockchainNetwork, (DateTime At, bool Succeeded)> _runs = [];
    private readonly Dictionary<(BlockchainNetwork Network, ReconciliationScope Scope), int> _mismatches = [];

    public PrometheusReconciliationRunObserver(TimeProvider clock, ILastResultStore? store = null)
    {
        _clock = clock;
        _store = store;
    }

    /// <summary>T229 — no series until a round ended: a 0 at start would resolve an open <c>reconciliation-run-too-long</c>.</summary>
    public static Gauge CreateLastRunDuration(IMetricFactory factory) => factory.CreateGauge(
        "skinora_backend_reconciliation_last_run_duration_seconds",
        "How long the last ledger reconciliation round took, all networks together (no series until one ended since the backend started)",
        new GaugeConfiguration { SuppressInitialValue = true });

    public static Gauge CreateScheduleGap(IMetricFactory factory)
    {
        var gauge = factory.CreateGauge(
            "skinora_backend_reconciliation_schedule_gap_seconds",
            "Longest time the schedule leaves between two ledger reconciliation rounds");
        gauge.Set(ReconciliationJobRegistrar.LongestGap(ReconciliationJob.DefaultCron, DateTime.UtcNow).TotalSeconds);
        return gauge;
    }

    public void Report(BlockchainNetwork network, bool succeeded)
    {
        var at = _clock.GetUtcNow().UtcDateTime;
        lock (_lock) PublishRun(network, at, succeeded, successAt: succeeded ? at : null);

        var fields = new Dictionary<string, string>
        {
            [Field(network, "ranAt")] = Text(at),
            [Field(network, "succeeded")] = succeeded.ToString(),
        };
        if (succeeded) fields[Field(network, "successAt")] = Text(at);
        _store?.Save(Check, fields);
    }

    public void ReportMismatches(BlockchainNetwork network, ReconciliationScope scope, int mismatches)
    {
        lock (_lock) PublishMismatches(network, scope, mismatches);
        _store?.Save(Check, new Dictionary<string, string>
        {
            [Field(network, scope.ToString())] = mismatches.ToString(CultureInfo.InvariantCulture),
        });
    }

    /// <inheritdoc/>
    public void RestoreLastResult(Func<BlockchainNetwork, PlatformWalletAddresses?> watched)
    {
        if (_store?.Load(Check) is not { Count: > 0 } stored) return;
        foreach (var network in Enum.GetValues<BlockchainNetwork>())
        {
            if (watched(network) is not { } wallets) continue;
            lock (_lock)
            {
                if (!_runs.ContainsKey(network)
                    && Time(stored.GetValueOrDefault(Field(network, "ranAt"))) is { } ranAt
                    && bool.TryParse(stored.GetValueOrDefault(Field(network, "succeeded")), out var succeeded))
                {
                    PublishRun(network, ranAt, succeeded, Time(stored.GetValueOrDefault(Field(network, "successAt"))));
                }

                foreach (var scope in Enum.GetValues<ReconciliationScope>())
                {
                    if (IsCompared(scope, wallets)
                        && !_mismatches.ContainsKey((network, scope))
                        && int.TryParse(
                            stored.GetValueOrDefault(Field(network, scope.ToString())),
                            NumberStyles.None, CultureInfo.InvariantCulture, out var mismatches))
                    {
                        PublishMismatches(network, scope, mismatches);
                    }
                }
            }
        }
    }

    /// <summary>A wallet without an address is not compared any more (<see cref="ReportMismatches"/>).</summary>
    private static bool IsCompared(ReconciliationScope scope, PlatformWalletAddresses wallets) => scope switch
    {
        ReconciliationScope.HotWallet => !string.IsNullOrWhiteSpace(wallets.HotWalletAddress),
        ReconciliationScope.ColdWallet => !string.IsNullOrWhiteSpace(wallets.ColdWalletAddress),
        _ => true,
    };

    private void PublishRun(BlockchainNetwork network, DateTime at, bool succeeded, DateTime? successAt)
    {
        _runs[network] = (at, succeeded);
        LastRunFailed.WithLabels(network.ToString()).Set(succeeded ? 0 : 1);
        if (successAt is { } success)
        {
            LastSuccess.WithLabels(network.ToString()).Set(new DateTimeOffset(success).ToUnixTimeSeconds());
        }
    }

    private void PublishMismatches(BlockchainNetwork network, ReconciliationScope scope, int mismatches)
    {
        _mismatches[(network, scope)] = mismatches;
        Mismatches.WithLabels(network.ToString(), scope.ToString()).Set(mismatches);
    }

    private static string Field(BlockchainNetwork network, string name) => $"{network}:{name}";

    private static string Text(DateTime at) => at.ToString("O", CultureInfo.InvariantCulture);

    private static DateTime? Time(string? text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;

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
