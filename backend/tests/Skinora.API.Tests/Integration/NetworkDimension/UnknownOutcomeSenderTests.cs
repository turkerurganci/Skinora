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
        // Nor does the service sign the row anew from another wallet.
        Assert.All(Chain.Requests, r => Assert.Equal(EvmLower, r.ExpectedFromAddress, ignoreCase: true));
    }

    [Theory]
    [InlineData(BlockchainTransactionType.BUYER_REFUND)]     // stamped by ClaimAsync
    [InlineData(BlockchainTransactionType.EXCESS_REFUND)]    // stamped by TryStampAsync
    [InlineData(BlockchainTransactionType.WRONG_TOKEN_REFUND)]
    public async Task A_Refund_Cut_Off_Names_Its_Sender(BlockchainTransactionType type)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN);
        var refund = await SeedRowAsync(tx, type);
        await SendAndCutAsync("died");

        var stored = await ReloadRowAsync(refund.Id);
        Assert.NotNull(stored.DispatchStartedAt);
        // T220: the sweep is confirmed, so the buyer refund left the hot wallet.
        Assert.Equal(type == BlockchainTransactionType.BUYER_REFUND ? TronHot : await DepositAsync(tx), stored.FromAddress);
        await FollowTheProcedureAsync(refund);
        Assert.Single(Chain.Succeeded);
    }

    /// <summary>
    /// A deposit refund's sender is also saved when the daily limit counts it.
    /// The stamp must not lean on that: whoever stamps, writes it.
    /// </summary>
    [Fact]
    public async Task The_Stamp_Itself_Writes_The_Sender_Of_Every_Refund()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN);
        var refund = await SeedRowAsync(tx, BlockchainTransactionType.EXCESS_REFUND);
        await PatchAsync(refund, b => b.FromAddress = TronHot);

        var claim = await ReadAsync(c => PayoutRefundExclusivity.ClaimOtherRefundAsync(
            c, refund.Id, tx.Id, singleAttempt: true, Now, CancellationToken.None, NewTronHot));

        Assert.True(claim is { Granted: true, FirstAttempt: true });
        var stored = await ReloadRowAsync(refund.Id);
        Assert.NotNull(stored.DispatchStartedAt);
        Assert.Equal(NewTronHot, stored.FromAddress);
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

    /// <summary>"Nothing found" counts up to where the shortest of the searches ends.</summary>
    [Fact]
    public async Task Every_Wallet_Must_Be_Read_Late_Enough()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        ChangeHotWallet(BlockchainNetwork.TRON, NewTronHot);
        var payout = await SeedPayoutAsync(tx, r =>
        {
            r.Status = BlockchainTransactionStatus.FAILED;
            r.CreatedAt = Now.AddHours(-2);
            r.FromAddress = TronHot;
            r.ErrorMessage = "INVALID_REQUEST: refused";
        });
        payout = await ReloadRowAsync(payout.Id);
        foreach (var wallet in new[] { TronHot, NewTronHot })
        {
            Chain.CompleteUntilOf[wallet] = payout.CreatedAt.AddMinutes(9);
            await AssertRefusedAsync(RetryError.EvidenceTooEarly, payout, () => ProposeAsync(payout.Id));
            Chain.CompleteUntilOf.Clear();
        }

        Assert.Null((await ProposeAsync(payout.Id)).Error);
    }

    /// <summary>
    /// Stamped by a backend older than T179: no sender was committed. Once the
    /// money leaves, the books name the wallet it left.
    /// </summary>
    [Fact]
    public async Task A_Row_Stamped_Before_Gets_Its_Sender_When_It_Is_Sent()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedPayoutAsync(tx, r => r.DispatchStartedAt = Now.AddMinutes(-5));
        Assert.Equal("", (await ReloadRowAsync(payout.Id)).FromAddress);

        await DispatchAsync();

        Assert.Equal(
            Assert.Single(Chain.Succeeded).From, (await ReloadRowAsync(payout.Id)).FromAddress, ignoreCase: true);
    }

    /// <summary>
    /// The records name one hot wallet, but the row left before the newer one
    /// left any trace: the address the panel shows today tells the two apart.
    /// </summary>
    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Row_Without_A_Sender_Is_Refused_When_Only_The_Setting_Knows_The_New_Wallet(BlockchainNetwork network)
    {
        var (_, payout) = await SeedUnknownAsync(network, BlockchainTransactionStatus.FAILED);
        ChangeHotWallet(network, NewHotWallet(network));
        await PauseAsync();
        var fill = NotSent(await DescribeAsync(payout)); // @sender: the only wallet in the records
        await RefusedAsync(51045, payout, fill);
        await RefusedAsync(51045, payout, new(fill) { ["sender"] = NewHotWallet(network) });
        ChangeHotWallet(network, HotWallet(network));
        await SettleAsync(payout, NotSent(await DescribeAsync(payout)));
    }

    /// <summary>
    /// The backend was restarted with the new address, the service was not: it
    /// signs nothing, and the row leaves once both use the same wallet.
    /// </summary>
    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Service_With_Another_Hot_Wallet_Signs_Nothing(BlockchainNetwork network)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);
        ChangeBackendWallet(network, NewHotWallet(network));
        await DispatchAsync();

        var waiting = await ReloadRowAsync(payout.Id);
        Assert.Empty(Chain.Transfers);
        Assert.StartsWith("HOT_WALLET_MISMATCH", waiting.ErrorMessage);
        Assert.Equal((BlockchainTransactionStatus.PENDING, 0), (waiting.Status, waiting.RetryCount));
        Assert.Null(waiting.DispatchStartedAt);
        // T226 — the first refusal raises the alarm, on TRON only: Ethereum has
        // outbound-transfer-stuck.
        string[] raised = network == BlockchainNetwork.TRON ? [OutgoingTransferDispatchJob.TronWalletMismatchAlarmKind] : [];
        Assert.Equal(raised, MoneyAlarms.Kinds);

        ChangeHotWallet(network, NewHotWallet(network));
        Clock.Advance(TimeSpan.FromMinutes(30));
        await DispatchAsync();
        Assert.Equal(raised, MoneyAlarms.Kinds); // nothing more once the wallets agree
        var sent = await ReloadRowAsync(payout.Id);
        Assert.Equal(sent.FromAddress, Assert.Single(Chain.Succeeded).From, ignoreCase: true);
    }

    /// <summary>
    /// The backend has no hot wallet address (a payout was never held back for
    /// that): the row says "unknown", not the wallet of its previous attempt.
    /// </summary>
    [Fact]
    public async Task Without_A_Configured_Wallet_The_Old_Sender_Does_Not_Stay_On_The_Row()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var payout = await SeedPayoutAsync(tx, r => r.FromAddress = TronHot); // refused for certain before
        ChangeHotWallet(BlockchainNetwork.TRON, NewTronHot);
        ChangeBackendWallet(BlockchainNetwork.TRON, null);
        await SendAndCutAsync("died");
        await DispatchAsync();

        Assert.Equal("", (await ReloadRowAsync(payout.Id)).FromAddress);
        ChangeBackendWallet(BlockchainNetwork.TRON, NewTronHot);
        await PauseAsync();
        payout = await ReloadRowAsync(payout.Id);
        await RefusedAsync(51045, payout, NotSent(await DescribeAsync(payout)));
    }

    /// <summary>The seller's new address is for new sales; this row was, and stays, pinned to the old one.</summary>
    [Fact]
    public async Task A_Changed_Profile_Address_Does_Not_Move_The_Row_Or_The_Search()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var payout = await SeedPayoutAsync(tx);
        await SendAndRevertAsync();
        payout = await ReloadRowAsync(payout.Id);
        await SetProfileAddressAsync(Seller, WalletAddressType.PAYOUT, BlockchainNetwork.TRON, TronAddress);
        Clock.Advance(TimeSpan.FromMinutes(20));

        await ReopenAsync(payout.Id);
        await DispatchAsync();

        Assert.All(Chain.Searches, s => Assert.Equal(payout.ToAddress, s.To));
        Assert.Equal(payout.ToAddress, Assert.Single(Chain.Succeeded).To);
    }

    /// <summary>A fee collection opened after the wallet changed still knows its deposit.</summary>
    [Fact]
    public async Task A_Reopened_Fee_Collection_Can_Be_Opened_Again()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var deposit = await ReadAsync(c => c.Set<PaymentAddress>().SingleAsync(p => p.TransactionId == tx.Id));
        await SeedRefundAsync(tx, r =>
        {
            r.Type = BlockchainTransactionType.EXCESS_REFUND;
            r.FromAddress = deposit.Address;
            r.TxHash = Hash(BlockchainNetwork.TRON);
            r.Status = BlockchainTransactionStatus.CONFIRMED;
            r.ConfirmedAt = Now;
            r.ConfirmationCount = 20;
        });
        var fees = await SeedRefundAsync(tx, r =>
        {
            r.Type = BlockchainTransactionType.REFUND_FEE_SWEEP;
            r.PaymentAddressId = deposit.Id;
            r.FromAddress = deposit.Address;
            r.ToAddress = TronHot;
            r.Amount = 0.5m;
            r.RefundFeeRecovered = 0.5m;
            r.GasFee = null;
            r.Status = BlockchainTransactionStatus.FAILED;
        });
        ChangeHotWallet(BlockchainNetwork.TRON, NewTronHot);
        for (var round = 0; round < 2; round++)
        {
            Clock.Advance(TimeSpan.FromMinutes(20));
            await ReopenAsync(fees.Id);
            Assert.Equal(deposit.Address, (await ReloadRowAsync(fees.Id)).FromAddress);
            await PatchAsync(fees, b => b.Status = BlockchainTransactionStatus.FAILED); // DESTINATION_NOT_ALLOWED
        }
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

    /// <summary>DEPLOY_RUNBOOK §S to the end: settle, then whatever the settled row allows.</summary>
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
