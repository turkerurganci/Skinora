using Microsoft.EntityFrameworkCore;
using Skinora.API.Services.WalletClosures;
using Skinora.Disputes.Application.Admin;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T179 doğrulama tur 2, bulgu 1 (⚠ PARA) — "gitmedi" kanıtı satırın gerçek
/// göndereninden okunur: gönderen hesap damgayla aynı anda kaydedilir, süreç
/// nerede ölürse ölsün ve sıcak cüzdan ne zaman değişirse değişsin.
/// </summary>
public sealed partial class UnknownOutcomeProcedureTests
{
    private const string NewTronHot = "TXYZopYRdj2D9XRtbG411XZZ3kM5VkAeBf";

    private static string NewHotWallet(BlockchainNetwork network) =>
        network == BlockchainNetwork.TRON ? NewTronHot : EvmChecksummed2;

    /// <summary>The measured table of the report: which wallet, and how the answer was lost.</summary>
    [Theory]
    [InlineData(true, "died")]
    [InlineData(false, "died")]
    [InlineData(true, "lost")]
    public async Task A_Reopened_Payout_That_Left_Is_Never_Paid_Again(bool walletChanged, string cut)
    {
        var (_, payout) = await SeedReopenedPayoutThatLeftAsync(walletChanged, cut);

        await FollowTheProcedureAsync(payout);

        var paid = Assert.Single(Chain.Succeeded);
        var row = await ReloadRowAsync(payout.Id);
        Assert.Equal((BlockchainTransactionStatus.CONFIRMED, paid.Hash, paid.From), (row.Status, row.TxHash, row.FromAddress));
    }

    [Theory]
    [InlineData(true, "died")]
    [InlineData(false, "died")]
    [InlineData(true, "lost")]
    public async Task A_Reopened_Payout_That_Left_Is_Never_Refunded_As_Well(bool walletChanged, string cut)
    {
        var (tx, payout) = await SeedReopenedPayoutThatLeftAsync(walletChanged, cut);

        await SettleAsTheChainSaysAsync(payout);
        var dispute = await SeedEscalatedDisputeAsync(tx);
        var ruled = await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR);
        await RunRefundConsumerAsync(tx);
        await DispatchAsync();

        Assert.Equal(payout.ToAddress, Assert.Single(Chain.Succeeded).To);
        Assert.Equal(AdminResolveDisputeStatus.PayoutBlocksRefund, ruled.Status);
    }

    [Fact]
    public async Task The_Sql_Refuses_The_Evidence_Of_The_Wallet_The_Row_Did_Not_Leave_From()
    {
        var (_, payout) = await SeedReopenedPayoutThatLeftAsync(walletChanged: true, "died");
        await PauseAsync();
        payout = await ReloadRowAsync(payout.Id);

        var fill = new Dictionary<string, object?>(NotSent(await DescribeAsync(payout))) { ["sender"] = TronHot };

        await RefusedAsync(51043, payout, fill);
        await AssertRefusedAsync(RetryError.RowMayHaveLeft, payout, () => ProposeAsync(payout.Id));
    }

    /// <summary>The wallet is changed after the cut: the row still says where the money left from.</summary>
    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Payout_Cut_Off_Before_The_Wallet_Changed_Names_The_Old_Wallet(BlockchainNetwork network)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);
        await SendAndCutAsync("died");

        var stored = await ReloadRowAsync(payout.Id);
        Assert.NotNull(stored.DispatchStartedAt);
        Assert.Equal(HotWallet(network), stored.FromAddress, ignoreCase: true);
        ChangeHotWallet(network, NewHotWallet(network));

        // The closure tool, too, verifies the hash against the old wallet.
        await using (var ctx = CreateContext())
        {
            var left = Assert.Single(Chain.Succeeded);
            var asked = await ClosureTool(ctx).ProposeAsync(Admin.Id, payout.Id, left.Hash, Reason, null, CancellationToken.None);
            Assert.True(asked.Error is null, asked.Message);
            await using var other = CreateContext();
            var done = await ClosureTool(other).ApproveAsync(
                SecondAdmin.Id, asked.Value!.Id, left.Hash, null, CancellationToken.None);
            Assert.True(done.Error is null, done.Message);
        }
        await ConfirmAsync();
        await DispatchAsync();
        Assert.Single(Chain.Succeeded);
        Assert.Equal(BlockchainTransactionStatus.CONFIRMED, (await ReloadRowAsync(payout.Id)).Status);
    }

    /// <summary>
    /// The Ethereum service answers a known id with the old transaction, so a
    /// second attempt must not write today's wallet over the one that signed.
    /// </summary>
    [Fact]
    public async Task A_Later_Attempt_Does_Not_Rename_The_Sender_Of_The_First()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedPayoutAsync(tx);
        await SendAndCutAsync("lost");
        ChangeHotWallet(BlockchainNetwork.ETHEREUM, EvmChecksummed2);
        Clock.Advance(TimeSpan.FromMinutes(5));
        Chain.BroadcastRefusal = new(TransferBroadcastStatus.TransientFailure, null, "TRANSPORT_FAILURE", "no answer");
        await DispatchAsync();

        Assert.Equal(EvmLower, (await ReloadRowAsync(payout.Id)).FromAddress);

        Chain.BroadcastRefusal = null;
        Clock.Advance(TimeSpan.FromMinutes(10));
        await DispatchAsync();
        var row = await ReloadRowAsync(payout.Id);
        var left = Assert.Single(Chain.Succeeded);
        Assert.Equal((left.Hash, EvmLower), (row.TxHash, row.FromAddress));
    }

    [Theory]
    [InlineData(BlockchainTransactionType.BUYER_REFUND)]     // stamped by ClaimAsync
    [InlineData(BlockchainTransactionType.EXCESS_REFUND)]    // stamped by TryStampAsync
    [InlineData(BlockchainTransactionType.WRONG_TOKEN_REFUND)]
    public async Task A_Refund_Cut_Off_Names_Its_Deposit(BlockchainTransactionType type)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN);
        var refund = await SeedRowAsync(tx, type);
        await SendAndCutAsync("died");

        var stored = await ReloadRowAsync(refund.Id);
        Assert.NotNull(stored.DispatchStartedAt);
        Assert.Equal(await DepositAsync(tx), stored.FromAddress);
        await FollowTheProcedureAsync(refund);
        Assert.Single(Chain.Succeeded);
    }

    /// <summary>Opening a row again drops the old sender; the audit row keeps it. A sweep's sender never changes.</summary>
    [Theory]
    [InlineData(BlockchainTransactionType.SELLER_PAYOUT, true)]
    [InlineData(BlockchainTransactionType.EXCESS_REFUND, true)]
    [InlineData(BlockchainTransactionType.SWEEP, false)]
    public async Task Opening_A_Row_Again_Drops_The_Sender_The_Dispatcher_Writes(
        BlockchainTransactionType type, bool dropped)
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var deposit = await DepositAsync(tx);
        var sender = type == BlockchainTransactionType.SELLER_PAYOUT ? TronHot : deposit;
        var row = type == BlockchainTransactionType.SWEEP
            ? (await FindRowAsync(tx, BlockchainTransactionType.SWEEP))!
            : await SeedRowAsync(tx, type);
        await PatchAsync(row, b =>
        {
            b.Status = BlockchainTransactionStatus.FAILED;
            b.FromAddress = sender;
            b.TxHash = null;
            b.ConfirmedAt = null;
            b.ConfirmationCount = 0;
            b.ErrorMessage = "INVALID_REQUEST: refused";
        });
        Clock.Advance(TimeSpan.FromMinutes(20));

        await ReopenAsync(row.Id);

        Assert.Equal(dropped ? "" : deposit, (await ReloadRowAsync(row.Id)).FromAddress);
        var audit = (await AuditValuesAsync(AuditAction.OUTBOUND_ROW_RETRY_APPROVED))[^1];
        Assert.Contains(sender, audit.GetRawText());
    }

    /// <summary>
    /// A row signed more than once (before T172t) remembers only its last sender:
    /// the tool looks at every hot wallet the network ever had.
    /// </summary>
    [Theory]
    [InlineData(true)]   // the row's own sender is the older wallet, the payment left today's
    [InlineData(false)]  // the other way round
    public async Task A_Payout_That_Left_Another_Hot_Wallet_Of_The_Network_Is_Found(bool leftTheNewWallet)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON); // its sweep names the first wallet
        ChangeHotWallet(BlockchainNetwork.TRON, NewTronHot);
        var (own, other) = leftTheNewWallet ? (TronHot, NewTronHot) : (NewTronHot, TronHot);
        var payout = await SeedPayoutAsync(tx, r =>
        {
            r.Status = BlockchainTransactionStatus.FAILED;
            r.CreatedAt = Now.AddHours(-2);
            r.FromAddress = own;
            r.ErrorMessage = "INVALID_REQUEST: refused";
        });
        payout = await ReloadRowAsync(payout.Id);
        var left = Chain.Put(BlockchainNetwork.TRON, other, payout.ToAddress, payout.Amount, at: Now.AddHours(-1));

        await AssertRefusedAsync(RetryError.UnmatchedTransferFound, payout, () => ProposeAsync(payout.Id));

        Assert.Contains(left.Hash, (await AuditValuesAsync(AuditAction.OUTBOUND_ROW_RETRY_REFUSED))[^1].GetRawText());
    }

    // =================================================================
    // Steps
    // =================================================================

    /// <summary>
    /// Refused for certain from the first wallet, opened again by two people,
    /// and sent; the backend never wrote the answer down.
    /// </summary>
    private async Task<(Transaction Tx, BlockchainTransaction Payout)> SeedReopenedPayoutThatLeftAsync(
        bool walletChanged, string cut)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var payout = await SeedPayoutAsync(tx);
        Chain.BroadcastRefusal = new(
            TransferBroadcastStatus.InvalidRequest, null, "TRANSFER_LIMIT_NOT_CONFIGURED", "nothing signed");
        await DispatchAsync();
        Chain.BroadcastRefusal = null;
        payout = await ReloadRowAsync(payout.Id);
        Assert.Equal((BlockchainTransactionStatus.FAILED, TronHot), (payout.Status, payout.FromAddress));
        Assert.Null(payout.DispatchStartedAt);

        if (walletChanged) ChangeHotWallet(BlockchainNetwork.TRON, NewTronHot);
        Clock.Advance(TimeSpan.FromMinutes(20));
        await ReopenAsync(payout.Id);
        await SendAndCutAsync(cut);

        await DispatchAsync(); // the next run closes the interrupted row
        payout = await ReloadRowAsync(payout.Id);
        Assert.Equal(BlockchainTransactionStatus.FAILED, payout.Status);
        Assert.NotNull(payout.DispatchStartedAt);
        Assert.Equal(walletChanged ? NewTronHot : TronHot, Assert.Single(Chain.Succeeded).From);
        return (tx, payout);
    }

    private async Task SendAndCutAsync(string cut)
    {
        Chain.Cut = cut;
        var died = await Record.ExceptionAsync(DispatchAsync);
        Chain.Cut = null;
        if (cut == "died") Assert.IsType<BackendDiedException>(died);
        else Assert.Null(died);
    }

    /// <summary>DEPLOY_RUNBOOK §R to the end: settle, then whatever the settled row allows.</summary>
    private async Task FollowTheProcedureAsync(BlockchainTransaction row)
    {
        await SettleAsTheChainSaysAsync(row);
        if ((await ReloadRowAsync(row.Id)).Status == BlockchainTransactionStatus.FAILED) await ReopenAsync(row.Id);
        await DispatchAsync();
        await ConfirmAsync();
    }

    /// <summary>
    /// What two careful people do: read the account the row names, and write
    /// down what the chain says about it.
    /// </summary>
    private async Task SettleAsTheChainSaysAsync(BlockchainTransaction row)
    {
        await PauseAsync();
        if ((await ReloadRowAsync(row.Id)).Status == BlockchainTransactionStatus.PENDING)
        {
            await ResumeAsync();
            await DispatchAsync(); // the interrupted row ends FAILED
            await PauseAsync();
        }
        row = await ReloadRowAsync(row.Id);
        var described = await DescribeAsync(row);
        described["sender"] = row.FromAddress;
        var found = Chain.Succeeded
            .Where(t => t.From == row.FromAddress && t.To == row.ToAddress && t.Amount == row.Amount).ToList();
        await SettleAsync(row, found.Count == 0 ? NotSent(described) : Sent(described, Assert.Single(found)));
        await ResumeAsync();
    }
}
