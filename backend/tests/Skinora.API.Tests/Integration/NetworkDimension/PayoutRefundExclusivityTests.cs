using Skinora.Disputes.Application.Admin;
using Skinora.Shared.Enums;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>T172t yeniden üretim (geçici).</summary>
public sealed class PayoutRefundExclusivityTests : PayoutRefundScenario
{
    [Fact]
    public async Task Repro_Dispute_Does_Not_Stop_The_Waiting_Payout_And_Both_Payout_And_Refund_Leave()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedPayoutAsync(tx);
        await DispatchAsync();
        Assert.Empty(Chain.Sent); // kapı kapalı, onay bekliyor

        var disputeId = await OpenDisputeAsync(tx);
        Assert.True((await ReloadAsync(tx)).HasActiveDispute);

        Assert.Null((await ApproveAsync(payout.Id)).Error);
        await DispatchAsync();
        Assert.Equal(payout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId); // itiraz açıkken ödeme çıktı

        var ruling = await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR);
        Assert.Equal(AdminResolveDisputeStatus.Resolved, ruling.Status);
        await RunRefundConsumerAsync(tx);
        var refund = await FindRowAsync(tx, BlockchainTransactionType.BUYER_REFUND);
        Assert.NotNull(refund);
        Assert.Null((await ApproveAsync(refund.Id)).Error);
        await DispatchAsync();

        // İki kez para çıktı: satıcı ödemesi + alıcı iadesi.
        Assert.Equal([payout.Id, refund.Id], Chain.Sent.Select(s => s.BlockchainTransactionId).ToArray());
    }

    [Fact]
    public async Task Repro_Unsent_Payout_Stays_Sendable_After_The_Buyer_Ruling()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedPayoutAsync(tx);
        var disputeId = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await RunRefundConsumerAsync(tx);
        var refund = await FindRowAsync(tx, BlockchainTransactionType.BUYER_REFUND);

        Assert.Null((await ApproveAsync(payout.Id)).Error);
        Assert.Null((await ApproveAsync(refund!.Id)).Error);
        await DispatchAsync();

        Assert.Equal(2, Chain.Sent.Count);
    }
}
