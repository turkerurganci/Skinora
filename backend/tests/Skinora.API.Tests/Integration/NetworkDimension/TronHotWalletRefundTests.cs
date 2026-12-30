using Skinora.Disputes.Application.Admin;
using Skinora.Shared.Enums;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T220 (⚠ PARA, 08 §3.3) — TRON'da depoziti süpürülmüş bir işlemin alıcı
/// iadesi sıcak cüzdandan çıkar. Gerçek itiraz, yönetici kararı, iade ve
/// gönderim servisleri; migration uygulanmış SQL Server.
/// </summary>
public class TronHotWalletRefundTests : PayoutRefundScenario
{
    private const BlockchainNetwork Tron = BlockchainNetwork.TRON;

    // ---------------- yeniden üretim ----------------

    [Fact]
    public async Task A_Buyer_Ruling_After_The_Sweep_Refunds_From_The_Hot_Wallet()
    {
        var tx = await SeedDeliveredAsync(Tron);

        var refund = await RuledRefundAsync(tx);
        await DispatchAsync();

        var sent = Assert.Single(Chain.Sent);
        Assert.Equal(refund.Id, sent.BlockchainTransactionId);
        Assert.True(sent.FromHotWallet, $"The refund was sent from {sent.DepositAddress}, a deposit the sweep emptied.");
        Assert.Equal(TronHot, (await ReloadRowAsync(refund.Id)).FromAddress);
    }

    // ---------------- yardımcılar ----------------

    /// <summary>İtiraz, alıcı lehine karar, iade satırı ve yönetici onayı.</summary>
    private async Task<BlockchainTransaction> RuledRefundAsync(Transaction tx)
    {
        var disputeId = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await RunRefundConsumerAsync(tx);
        var refund = (await FindRowAsync(tx, BlockchainTransactionType.BUYER_REFUND))!;
        Assert.Null((await ApproveAsync(refund.Id)).Error);
        return refund;
    }
}
