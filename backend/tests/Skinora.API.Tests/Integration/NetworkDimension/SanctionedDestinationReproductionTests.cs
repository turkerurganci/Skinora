using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Transfers;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T177 yeniden üretim (backlog <c>SanctionsScanMissesPinnedAddresses</c>) —
/// değiştirilmemiş kodda GEÇER, yani hatayı gösterir: yaptırımlı adrese para gider.
/// </summary>
public sealed class SanctionedDestinationReproductionTests : SanctionedDestinationScenario
{
    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Pinned_Payout_Address_The_Profile_No_Longer_Carries_Is_Missed_And_Paid(BlockchainNetwork network)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedPinnedAsync(network);
        await SeedRowAsync(tx, BlockchainTransactionType.SELLER_PAYOUT);
        await SetProfileAddressAsync(
            Seller, WalletAddressType.PAYOUT, network, network == BlockchainNetwork.TRON ? TronHot : EvmLower);

        await ListAddressAsync(network, tx.SellerPayoutAddress!);
        await DispatchAsync();

        Assert.Empty(await SanctionsFlagsAsync(Seller));
        Assert.False((await ReloadAsync(tx)).IsOnHold);
        Assert.Equal(tx.SellerPayoutAddress, Assert.Single(Chain.Sent).ToAddress);
    }

    [Fact]
    public async Task With_A_Pending_Flag_A_New_Transaction_Is_Not_Frozen()
    {
        await SetProfileAddressAsync(
            Seller, WalletAddressType.PAYOUT, BlockchainNetwork.ETHEREUM, EvmLower2);
        await using (var ctx = CreateContext())
        {
            await Violations(ctx).RecordWalletAttemptAsync(Seller.Id, EvmLower, "MANUAL", CancellationToken.None);
        }
        Assert.Single(await SanctionsFlagsAsync(Seller));
        var tx = await SeedPinnedAsync(BlockchainNetwork.ETHEREUM);

        await ListAddressAsync(BlockchainNetwork.ETHEREUM, EvmLower2);

        Assert.False((await ReloadAsync(tx)).IsOnHold);
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionType.BUYER_REFUND)]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionType.EXCESS_REFUND)]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionType.WRONG_TOKEN_REFUND)]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND)]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionType.LATE_PAYMENT_REFUND)]
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.BUYER_REFUND)]
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.EXCESS_REFUND)]
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.WRONG_TOKEN_REFUND)]
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND)]
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.LATE_PAYMENT_REFUND)]
    public async Task A_Cancelled_Transactions_Refund_Is_Sent_To_A_Listed_Address(
        BlockchainNetwork network, BlockchainTransactionType type)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedPinnedAsync(network, TransactionStatus.CANCELLED_ADMIN);
        await SeedRowAsync(tx, type);

        // The profile address matches as well: the flag is raised, but a finished
        // transaction cannot be frozen, so nothing stops the money.
        await SetProfileAddressAsync(Buyer, WalletAddressType.REFUND, network, tx.BuyerRefundAddress!);
        await ListAddressAsync(network, tx.BuyerRefundAddress!);
        await DispatchAsync();

        Assert.Single(await SanctionsFlagsAsync(Buyer));
        Assert.Equal(tx.BuyerRefundAddress, Assert.Single(Chain.Sent).ToAddress);
    }
}
