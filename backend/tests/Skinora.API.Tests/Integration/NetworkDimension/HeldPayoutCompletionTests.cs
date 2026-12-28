using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Admin;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T178 (⚠ PARA) — backlog <c>HeldPayoutConfirmationNeverCompletes</c>: işlem
/// dondurulmuşken zincirde onaylanan satıcı ödemesi, dondurma kalkınca işlemi
/// tamamlar.
/// </summary>
public class HeldPayoutCompletionTests : HeldPayoutCompletionScenario
{
    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task Payout_Confirmed_During_A_Hold_Completes_The_Transaction_When_The_Hold_Is_Lifted(
        BlockchainNetwork network)
    {
        var tx = await SeedPayoutOnChainAsync(network);
        await HoldAsync(tx.Id);
        await ConfirmPayoutOnChainAsync();
        await DeliverPayoutEventsAsync(tx.Id);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await TransactionAsync(tx.Id)).Status);

        var outcome = await ResumeAsync(tx.Id);

        Assert.Equal(ReleaseEmergencyHoldStatus.Released, outcome.Status);
        var after = await TransactionAsync(tx.Id);
        Assert.Equal(TransactionStatus.COMPLETED, after.Status);
        Assert.NotNull(after.CompletedAt);
    }
}
