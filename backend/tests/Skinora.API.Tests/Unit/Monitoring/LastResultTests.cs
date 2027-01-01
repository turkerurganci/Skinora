using Hangfire;
using Hangfire.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.Monitoring;
using Skinora.API.Services.HotWallet;
using Skinora.API.Services.Reconciliation;
using Skinora.Platform.Application.Wallets;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Reconciliation;

namespace Skinora.API.Tests.Unit.Monitoring;

/// <summary>
/// T226 (⚠ PARA, <c>AlarmStateLostOnBackendRestart</c>) — the result of the last
/// ledger round and the last hot wallet check is published again after a restart.
/// A restart is played as it happens: the process' series are gone and new
/// observers are built over the same storage.
/// </summary>
/// <remarks>In the collection of the other tests that move these process-wide gauges.</remarks>
[Trait("Category", "Unit")]
[Collection(MoneyGauges.Name)]
public sealed class LastResultTests : IDisposable
{
    private const BlockchainNetwork Tron = BlockchainNetwork.TRON;
    private const BlockchainNetwork Ethereum = BlockchainNetwork.ETHEREUM;
    private const string Upper = HotWalletMonitorService.DirectionUpper;

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero));
    private readonly JobStorage _storage = new InMemoryStorage();
    private readonly ILastResultStore _store;

    public LastResultTests()
    {
        _store = StoreOver(new ServiceCollection().AddSingleton(_storage).BuildServiceProvider());
        ClearSeries();
    }

    public void Dispose() => ClearSeries();

    [Fact]
    public void AnOpenMismatch_IsStillPublished_AfterARestart()
    {
        var before = Reconciliation();
        before.Report(Tron, succeeded: true);
        before.ReportMismatches(Tron, ReconciliationScope.DepositAddress, 2);
        before.ReportMismatches(Tron, ReconciliationScope.HotWallet, 0);
        before.Report(Ethereum, succeeded: false);
        var ranAt = _clock.GetUtcNow();

        var after = RestartReconciliation();

        Assert.Equal(2, PrometheusReconciliationRunObserver.Mismatches.WithLabels("TRON", "DepositAddress").Value);
        Assert.Equal(0, PrometheusReconciliationRunObserver.Mismatches.WithLabels("TRON", "HotWallet").Value);
        Assert.Equal(0, PrometheusReconciliationRunObserver.LastRunFailed.WithLabels("TRON").Value);
        Assert.Equal(1, PrometheusReconciliationRunObserver.LastRunFailed.WithLabels("ETHEREUM").Value);
        Assert.Equal(ranAt.ToUnixTimeSeconds(), PrometheusReconciliationRunObserver.LastSuccess.WithLabels("TRON").Value);
        Assert.Equal(new ReconciliationRunSnapshot(ranAt.UtcDateTime, true, 2), after.LastRun(Tron));
        // Never completed: no time of a success is made up.
        Assert.DoesNotContain(PrometheusReconciliationRunObserver.LastSuccess.GetAllLabelValues(), l => l[0] == "ETHEREUM");
    }

    [Fact]
    public void AFailedRound_KeepsTheTimeOfTheLastSuccess()
    {
        var before = Reconciliation();
        before.Report(Tron, succeeded: true);
        var success = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromDays(1));
        before.Report(Tron, succeeded: false);

        RestartReconciliation();

        Assert.Equal(1, PrometheusReconciliationRunObserver.LastRunFailed.WithLabels("TRON").Value);
        Assert.Equal(success.ToUnixTimeSeconds(), PrometheusReconciliationRunObserver.LastSuccess.WithLabels("TRON").Value);
    }

    /// <summary>Unknown is never published as healthy.</summary>
    [Fact]
    public void NothingStored_PublishesNothing()
    {
        var reconciliation = RestartReconciliation();
        RestartHotWallet();

        Assert.Null(reconciliation.LastRun(Tron));
        AssertNoSeries();
    }

    [Fact]
    public void AResultReportedSinceTheStart_IsNotOverwritten()
    {
        Reconciliation().ReportMismatches(Tron, ReconciliationScope.HotWallet, 3);
        HotWalletPass(HotWallet(), breached: true, balance: 5000);

        ClearSeries();
        var reconciliation = Reconciliation(new StaleAfterSave(_store));
        reconciliation.ReportMismatches(Tron, ReconciliationScope.HotWallet, 0);
        reconciliation.RestoreLastResult(Everything);
        var hotWallet = HotWallet(new StaleAfterSave(_store));
        HotWalletPass(hotWallet, breached: false, balance: 100);
        hotWallet.RestoreLastResult(Everything);

        Assert.Equal(0, PrometheusReconciliationRunObserver.Mismatches.WithLabels("TRON", "HotWallet").Value);
        Assert.Equal(0, PrometheusHotWalletThresholdObserver.Breached.WithLabels("TRON", "USDT", "upper").Value);
        Assert.Equal(100, PrometheusHotWalletThresholdObserver.Balance.WithLabels("TRON", "USDT").Value);
    }

    /// <summary>Nobody will compare it again, so its alarm would never resolve.</summary>
    [Fact]
    public void AWalletOrNetworkNoLongerWatched_IsNotPublished()
    {
        var before = Reconciliation();
        before.ReportMismatches(Tron, ReconciliationScope.ColdWallet, 1);
        before.ReportMismatches(Tron, ReconciliationScope.DepositAddress, 1);
        before.ReportMismatches(Ethereum, ReconciliationScope.DepositAddress, 1);
        HotWalletPass(HotWallet(), breached: true, balance: 5000);
        ClearSeries();

        PlatformWalletAddresses? Watched(BlockchainNetwork network) =>
            network == Tron ? new(network, HotWalletAddress: null, ColdWalletAddress: " ") : null;
        Reconciliation().RestoreLastResult(Watched);
        HotWallet().RestoreLastResult(Watched);

        Assert.Equal(
            [["TRON", "DepositAddress"]], PrometheusReconciliationRunObserver.Mismatches.GetAllLabelValues());
        Assert.Empty(PrometheusHotWalletThresholdObserver.Breached.GetAllLabelValues());
    }

    [Fact]
    public void TheHotWalletCheck_IsStillPublished_AfterARestart()
    {
        HotWalletPass(HotWallet(), breached: true, balance: 5000.25m);
        var checkedAt = _clock.GetUtcNow().ToUnixTimeSeconds();
        _clock.Advance(TimeSpan.FromHours(3));

        var after = RestartHotWallet();
        after.ReportAttempt(Tron); // the first pass after the start: must not pretend a check

        Assert.Equal(1, PrometheusHotWalletThresholdObserver.Breached.WithLabels("TRON", "USDT", "upper").Value);
        Assert.Equal(5000.25, PrometheusHotWalletThresholdObserver.Balance.WithLabels("TRON", "USDT").Value);
        Assert.Equal(4000, PrometheusHotWalletThresholdObserver.Threshold.WithLabels("TRON", "USDT", "upper").Value);
        Assert.Equal(checkedAt, PrometheusHotWalletThresholdObserver.LastCheck.WithLabels("TRON").Value);
    }

    /// <summary>A limit switched off is not stored as a limit of 0.</summary>
    [Fact]
    public void AThresholdThatWasRemoved_StaysRemoved()
    {
        HotWalletPass(HotWallet(), breached: true, balance: 5000);
        HotWalletPass(HotWallet(), breached: false, balance: 5000, limit: null);

        RestartHotWallet();

        Assert.Equal(0, PrometheusHotWalletThresholdObserver.Breached.WithLabels("TRON", "USDT", "upper").Value);
        Assert.Empty(PrometheusHotWalletThresholdObserver.Threshold.GetAllLabelValues());
    }

    /// <summary>A round must not fail because its result could not be stored.</summary>
    [Fact]
    public void AStorageThatDoesNotAnswer_StopsNeitherCheck()
    {
        var broken = StoreOver(new ServiceCollection().BuildServiceProvider());

        Reconciliation(broken).ReportMismatches(Tron, ReconciliationScope.HotWallet, 1);
        HotWalletPass(HotWallet(broken), breached: true, balance: 5000);

        Assert.Equal(1, PrometheusReconciliationRunObserver.Mismatches.WithLabels("TRON", "HotWallet").Value);
        Assert.Equal(1, PrometheusHotWalletThresholdObserver.Breached.WithLabels("TRON", "USDT", "upper").Value);
    }

    // ---------------- helpers ----------------

    private static ILastResultStore StoreOver(IServiceProvider services) =>
        new HangfireLastResultStore(services, NullLogger<HangfireLastResultStore>.Instance);

    private PrometheusReconciliationRunObserver Reconciliation(ILastResultStore? store = null) => new(_clock, store ?? _store);

    private PrometheusHotWalletThresholdObserver HotWallet(ILastResultStore? store = null) => new(_clock, store ?? _store);

    private PrometheusReconciliationRunObserver RestartReconciliation()
    {
        ClearSeries();
        var observer = Reconciliation();
        observer.RestoreLastResult(Everything);
        return observer;
    }

    private PrometheusHotWalletThresholdObserver RestartHotWallet()
    {
        ClearSeries();
        var observer = HotWallet();
        observer.RestoreLastResult(Everything);
        return observer;
    }

    private static PlatformWalletAddresses Everything(BlockchainNetwork network) => new(network, "hot", "cold");

    private static void HotWalletPass(
        IHotWalletThresholdObserver observer, bool breached, decimal balance, decimal? limit = 4000)
    {
        observer.ReportAttempt(Tron);
        observer.Report(Tron, "USDT", Upper, breached);
        observer.ReportBalance(Tron, "USDT", balance);
        observer.ReportThreshold(Tron, "USDT", Upper, limit);
        observer.ReportChecked(Tron);
    }

    private static void ClearSeries()
    {
        foreach (var gauge in Gauges)
        {
            foreach (var labels in gauge.GetAllLabelValues().ToList()) gauge.RemoveLabelled(labels);
        }
    }

    private static void AssertNoSeries()
    {
        foreach (var gauge in Gauges) Assert.Empty(gauge.GetAllLabelValues());
    }

    private static readonly Prometheus.Gauge[] Gauges =
    [
        PrometheusReconciliationRunObserver.Mismatches,
        PrometheusReconciliationRunObserver.LastRunFailed,
        PrometheusReconciliationRunObserver.LastSuccess,
        PrometheusHotWalletThresholdObserver.Breached,
        PrometheusHotWalletThresholdObserver.Balance,
        PrometheusHotWalletThresholdObserver.Threshold,
        PrometheusHotWalletThresholdObserver.LastCheck,
    ];

    /// <summary>Takes no writes: what it answers is the state before the restart.</summary>
    private sealed class StaleAfterSave(ILastResultStore inner) : ILastResultStore
    {
        public void Save(string check, IReadOnlyDictionary<string, string> fields)
        {
        }

        public IReadOnlyDictionary<string, string> Load(string check) => inner.Load(check);
    }
}

/// <summary>Test classes that move the reconciliation and hot wallet gauges run one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class MoneyGauges
{
    public const string Name = "Money gauges";
}
