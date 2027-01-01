using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Skinora.API.Tests.Integration.NetworkDimension;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.JobChains;

/// <summary>
/// T226 (⚠ PARA) — the keeper may queue the payout sender beside a run Hangfire
/// queued itself. The real job through the real Hangfire server, with its own
/// lock: each payout leaves once.
/// </summary>
public sealed class RescuedMoneyJobTests : OutboundRowRetryScenario
{
    [Fact]
    public async Task TwoQueuedRunsOfTheSender_SendEveryPayoutOnce()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var payouts = new List<BlockchainTransaction>();
        foreach (var network in new[] { BlockchainNetwork.TRON, BlockchainNetwork.ETHEREUM })
        {
            for (var i = 0; i < 4; i++) payouts.Add(await SeedPayoutAsync(await SeedDeliveredAsync(network)));
        }

        await using var host = new JobChainHost(
            ConnectionString,
            configure: s => s.AddScoped(_ => Dispatcher(CreateContext(), Chain)));
        new RecurringJobManager(host.Storage).AddOrUpdate<OutgoingTransferDispatchJob>(
            OutgoingTransferDispatchJob.RecurringJobId, j => j.Execute(), "0 3 * * *");
        await host.MakeLateAsync(OutgoingTransferDispatchJob.RecurringJobId, TimeSpan.FromMinutes(5));
        await using var scheduler = await host.HoldLockAsync("HangFire:recurring-jobs:lock");
        // The copies the scheduler queued before it got stuck.
        for (var i = 0; i < 3; i++) host.Client.Enqueue<OutgoingTransferDispatchJob>(j => j.Execute());

        await host.StartAsync(withHooks: false);

        await JobChainHost.WaitUntilAsync(
            async () => await host.FinishedRunsAsync(typeof(OutgoingTransferDispatchJob)) >= 4,
            TimeSpan.FromSeconds(90), "the four runs did not finish");
        Assert.Equal(1, host.Observed.RecurringQueued);
        foreach (var payout in payouts) Assert.Single(Chain.Requests, r => r.BlockchainTransactionId == payout.Id);
        Assert.Equal(payouts.Count, Chain.Transfers.Count);
    }

    /// <summary>The jobs that create or send money hold their own lock; the keeper relies on it.</summary>
    [Theory]
    [InlineData(typeof(OutgoingTransferDispatchJob))]
    [InlineData(typeof(SellerPayoutQueueJob))]
    [InlineData(typeof(SweepQueueJob))]
    [InlineData(typeof(RefundFeeSweepQueueJob))]
    public void AMoneyJob_StillHoldsItsOwnLock(Type job) =>
        Assert.Single(
            job.GetMethod("Execute")!.GetCustomAttributes(typeof(DisableConcurrentExecutionAttribute), inherit: true));
}
