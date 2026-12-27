using Microsoft.EntityFrameworkCore;
using Moq;
using Skinora.API.Services;
using Skinora.API.Services.OutboundApprovals;
using Skinora.Disputes.Application.Admin;
using Skinora.Disputes.Application.Disputes;
using Skinora.Disputes.Domain.Entities;
using Skinora.Platform.Application.Audit;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Interfaces;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T172t doğrulama turu 1, Bulgu 1 (⚠ PARA) — <see cref="Transaction.HasActiveDispute"/>
/// iki eşzamanlı itiraz yazımından sonra itiraz satırlarıyla çelişmemeli: bayrak
/// yanlış <c>false</c> kalırsa ödeme açık itiraza rağmen gider, yanlış
/// <c>true</c> kalırsa hiç gitmez. Gerçek itiraz, karar, onay ve gönderim servisleri.
/// </summary>
/// <remarks>YENİDEN ÜRETİM: iki test de bugünkü (hatalı) davranışı gösterir.</remarks>
public sealed class ActiveDisputeFlagTests : PayoutRefundScenario
{
    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task A_Dispute_Opened_While_Another_Is_Ruled_On_Does_Not_Leave_The_Flag_Off(BlockchainNetwork network)
    {
        var tx = await SeedDeliveredAsync(network, TransactionStatus.PAYMENT_RECEIVED);
        var first = await SeedDisputeAsync(tx, DisputeType.DELIVERY);

        // The buyer's second dispute reads Steam; the admin rules on the first meanwhile.
        await using (var ctx = CreateContext())
        {
            var outcome = await Disputes(ctx, duringAutoCheck: async () => Assert.Equal(
                    AdminResolveDisputeStatus.Resolved,
                    (await RuleAsync(first, DisputeResolutionOutcome.SELLER_FAVOR)).Status))
                .OpenAsync(Buyer.Id, tx.Id, new OpenDisputeRequest(DisputeType.WRONG_ITEM), CancellationToken.None);
            Assert.Equal(OpenDisputeStatus.Opened, outcome.Status);
        }

        Assert.Equal(1, await CountActiveDisputesAsync(tx));
        Assert.False((await ReloadAsync(tx)).HasActiveDispute); // HATA: itiraz açık, bayrak kapalı

        await MarkDeliveredAsync(tx);
        var payout = await SeedPayoutAsync(tx);
        Assert.Null((await ApproveAsync(payout.Id)).Error);
        await DispatchAsync();
        Assert.Equal(payout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId); // HATA: ödeme gitti
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task Two_Seller_Rulings_At_The_Same_Moment_Do_Not_Leave_The_Flag_On(BlockchainNetwork network)
    {
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);
        var delivery = await SeedDisputeAsync(tx, DisputeType.DELIVERY);
        var wrongItem = await SeedDisputeAsync(tx, DisputeType.WRONG_ITEM);

        var outcome = await RuleWhileAsync(delivery,
            async () => await RuleAsync(wrongItem, DisputeResolutionOutcome.SELLER_FAVOR));
        Assert.Equal(AdminResolveDisputeStatus.Resolved, outcome.Status);

        Assert.Equal(0, await CountActiveDisputesAsync(tx));
        Assert.True((await ReloadAsync(tx)).HasActiveDispute); // HATA: açık itiraz yok, bayrak açık
        Assert.Equal(ApprovalError.TransactionBlocked, (await ApproveAsync(payout.Id)).Error);
        await DispatchAsync();
        Assert.Empty(Chain.Sent); // HATA: ödeme süresiz bekler
    }

    // ---------------- steps ----------------

    /// <summary>A seller-favour ruling with <paramref name="meanwhile"/> running after its reads and before its save.</summary>
    private async Task<AdminResolveDisputeOutcome> RuleWhileAsync(Guid disputeId, Func<Task> meanwhile)
    {
        await using var ctx = CreateContext();
        var outbox = new Mock<IOutboxService>();
        outbox.Setup(o => o.PublishAsync(It.IsAny<IDomainEvent>(), It.IsAny<CancellationToken>())).Returns(meanwhile);
        return await new AdminDisputeService(ctx, outbox.Object, new AuditLogger(ctx, Clock), Clock).ResolveAsync(
            Admin.Id, disputeId,
            new AdminResolveDisputeRequest(DisputeResolutionOutcome.SELLER_FAVOR, "Yönetici notu.", null),
            null, CancellationToken.None);
    }

    /// <summary>An ESCALATED dispute of <paramref name="type"/>, flag on — as the services leave it.</summary>
    private async Task<Guid> SeedDisputeAsync(Transaction tx, DisputeType type)
    {
        await using var ctx = CreateContext();
        var dispute = new Dispute
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            OpenedByUserId = Buyer.Id,
            Type = type,
            Status = DisputeStatus.ESCALATED,
        };
        ctx.Set<Dispute>().Add(dispute);
        await ctx.SaveChangesAsync();
        await ctx.Set<Transaction>().Where(t => t.Id == tx.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.HasActiveDispute, true));
        return dispute.Id;
    }

    private async Task MarkDeliveredAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        await ctx.Set<Transaction>().Where(t => t.Id == tx.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.Status, TransactionStatus.ITEM_DELIVERED));
    }

    private async Task<int> CountActiveDisputesAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<Dispute>().CountAsync(d => d.TransactionId == tx.Id
            && (d.Status == DisputeStatus.OPEN || d.Status == DisputeStatus.ESCALATED));
    }
}
