using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Skinora.API.Services.WalletClosures;
using Skinora.Disputes.Application.Admin;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T179 (⚠ PARA) — DEPLOY_RUNBOOK §S yordamı: sahibin çalıştıracağı iki SQL
/// dosyası olduğu gibi, gerçek SQL Server'da ve migration uygulanmış şemada
/// koşulur; ardından yeniden gönderme aracı, iade kararı ve gönderim işi aynı
/// satırla denenir. Betikler sunucu saatini okuduğu için sahne gerçek saattedir.
/// </summary>
public sealed partial class UnknownOutcomeProcedureTests : OutboundRowRetryScenario
{
    private const string Evidence = "Tronscan ve Etherscan: adresten cikan butun gonderimler okundu, sonuc yazildi.";
    private const string PauseKey = "outbound.dispatch_paused";

    public UnknownOutcomeProcedureTests() => Clock.SetUtcNow(DateTimeOffset.UtcNow);

    private DateTime Now => Clock.GetUtcNow().UtcDateTime;

    /// <summary>When the operator reads: the scripts compare with the server clock, which the scene may be ahead of.</summary>
    private DateTime ReadingTime => Now < DateTime.UtcNow ? Now : DateTime.UtcNow;

    // =================================================================
    // The three outcomes, on a row whose outcome is unknown
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task Sent_A_Waiting_Row_Is_Bound_With_The_Closure_Tool_Not_With_Sql(BlockchainNetwork network)
    {
        var (tx, payout) = await SeedUnknownAsync(network, BlockchainTransactionStatus.PENDING);
        var left = Chain.Put(network, HotWallet(network), payout.ToAddress, payout.Amount);
        await PauseAsync();
        await RefusedAsync(51020, payout, Sent(await DescribeAsync(payout), left));

        await using (var ctx = CreateContext())
        {
            var asked = await ClosureTool(ctx).ProposeAsync(
                Admin.Id, payout.Id, left.Hash, Reason, null, CancellationToken.None);
            Assert.True(asked.Error is null, asked.Message);
            await using var other = CreateContext();
            var done = await ClosureTool(other).ApproveAsync(
                SecondAdmin.Id, asked.Value!.Id, left.Hash, null, CancellationToken.None);
            Assert.True(done.Error is null, done.Message);
        }
        await AssertPaidAsync(tx, payout, left);
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task Sent_A_Failed_Row_Gets_Its_Hash_And_Is_Never_Sent_Or_Refunded(BlockchainNetwork network)
    {
        var (tx, payout) = await SeedUnknownAsync(network, BlockchainTransactionStatus.FAILED);
        var left = Chain.Put(network, HotWallet(network), payout.ToAddress, payout.Amount);
        await PauseAsync();
        await SettleAsync(payout, Sent(await DescribeAsync(payout), left));

        Assert.Equal(BlockchainTransactionStatus.DETECTED, (await ReloadRowAsync(payout.Id)).Status);
        await AssertPaidAsync(tx, payout, left);
    }

    /// <summary>
    /// T220 (DEPLOY_RUNBOOK §S.6) — a TRON sweep that left but is written FAILED,
    /// and the refund the emptied deposit could not pay. The sweep gets its
    /// hash; the refund is then opened again and leaves the hot wallet, once.
    /// </summary>
    [Fact]
    public async Task Sent_A_Tron_Sweep_Gets_Its_Hash_And_The_Refund_Then_Leaves_The_Hot_Wallet()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN);
        var deposit = await DepositAsync(tx);
        await SetSweepAsync(tx, BlockchainTransactionStatus.FAILED);
        var sweep = await ReadAsync(c => c.Set<BlockchainTransaction>().AsNoTracking()
            .SingleAsync(b => b.TransactionId == tx.Id && b.Type == BlockchainTransactionType.SWEEP));
        await PatchAsync(sweep, r =>
        {
            r.TxHash = null;
            r.FromAddress = deposit;
            r.ToAddress = HotWallet(BlockchainNetwork.TRON);
            r.CreatedAt = Now.AddHours(-3);
            r.ErrorMessage = "TRANSPORT_FAILURE: no answer";
        });
        sweep = await ReloadRowAsync(sweep.Id);
        var left = Chain.Put(BlockchainNetwork.TRON, deposit, sweep.ToAddress, sweep.Amount);
        var refund = await SeedRowAsync(tx, BlockchainTransactionType.BUYER_REFUND, r =>
        {
            r.Status = BlockchainTransactionStatus.FAILED;
            r.CreatedAt = Now.AddHours(-2);
            r.FromAddress = deposit;
            r.ErrorMessage = "DEPOSIT_TRANSFER_WOULD_REVERT: refused";
        });

        await PauseAsync();
        await SettleAsync(sweep, Sent(await DescribeAsync(sweep), left));
        await ResumeAsync();
        await ConfirmAsync();
        Assert.Equal(BlockchainTransactionStatus.CONFIRMED, (await ReloadRowAsync(sweep.Id)).Status);
        await ReopenAsync(refund.Id);
        await DispatchAsync();
        await DispatchAsync();

        var paid = Assert.Single(Chain.Succeeded, t => t.Hash != left.Hash);
        Assert.Equal((HotWallet(BlockchainNetwork.TRON), refund.ToAddress), (paid.From, paid.To));
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionStatus.PENDING, "REVERTED")]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionStatus.FAILED, "NOT_SENT")]
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionStatus.FAILED, "REVERTED")]
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionStatus.PENDING, "NOT_SENT")]
    public async Task Not_Paid_The_Tool_Accepts_The_Row_And_It_Leaves_Exactly_Once(
        BlockchainNetwork network, BlockchainTransactionStatus status, string result)
    {
        var (_, payout, old) = await SettleUnpaidAsync(network, status, result);
        await ResumeAsync();
        await DispatchAsync();
        Assert.Empty(Chain.Succeeded); // FAILED: nothing leaves on its own

        await ReopenAsync(payout.Id);
        await DispatchAsync();
        await DispatchAsync();
        await ConfirmAsync();
        await DispatchAsync();

        var sent = Assert.Single(Chain.Succeeded);
        Assert.NotEqual(old, sent.Hash);
        var paid = await ReloadRowAsync(payout.Id);
        Assert.Equal((BlockchainTransactionStatus.CONFIRMED, sent.Hash), (paid.Status, paid.TxHash));
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON, "REVERTED")]
    [InlineData(BlockchainNetwork.TRON, "NOT_SENT")]
    [InlineData(BlockchainNetwork.ETHEREUM, "REVERTED")]
    [InlineData(BlockchainNetwork.ETHEREUM, "NOT_SENT")]
    public async Task Not_Paid_The_Refund_Can_Start_And_Then_The_Tool_Refuses(BlockchainNetwork network, string result)
    {
        var (tx, payout, _) = await SettleUnpaidAsync(network, BlockchainTransactionStatus.FAILED, result);
        await ResumeAsync();
        var retry = await ProposeAsync(payout.Id);
        Assert.Null(retry.Error);
        Clock.Advance(TimeSpan.FromMinutes(12));

        var dispute = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await AssertRefusedAsync(RetryError.RefundStarted, payout, () => ApproveRetryAsync(retry.Value!.Id));
        await RunRefundConsumerAsync(tx);
        await DispatchAsync();
        await DispatchAsync();

        Assert.Equal(tx.BuyerRefundAddress, Assert.Single(Chain.Succeeded).To, ignoreCase: true);
    }

    // =================================================================
    // The same on a marketplace order (T181 columns)
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.TRON, "REVERTED")]
    [InlineData(BlockchainNetwork.TRON, "NOT_SENT")]
    [InlineData(BlockchainNetwork.ETHEREUM, "REVERTED")]
    [InlineData(BlockchainNetwork.ETHEREUM, "NOT_SENT")]
    public async Task A_Marketplace_Payout_Is_Settled_Opened_And_Leaves_Exactly_Once(
        BlockchainNetwork network, string result)
    {
        var (tx, payout) = await SeedUnknownAsync(network, BlockchainTransactionStatus.FAILED);
        await MakeMarketplaceAsync(tx);
        var before = await ChannelStateAsync(tx);
        await AssertRefusedAsync(RetryError.RowMayHaveLeft, payout, () => ProposeAsync(payout.Id));

        var old = await SettleUnpaidAsync(network, payout, result);
        await ResumeAsync();
        var proposed = await ProposeAsync(payout.Id);
        Assert.Null(proposed.Error);
        Clock.Advance(TimeSpan.FromMinutes(12));
        await AssertRefusedAsync(
            RetryError.SelfApproval, payout, () => ApproveRetryAsync(proposed.Value!.Id, Admin.Id));
        Assert.Null((await ApproveRetryAsync(proposed.Value!.Id)).Error);
        await DispatchAsync();
        await DispatchAsync();
        await ConfirmAsync();
        await DispatchAsync();

        var sent = Assert.Single(Chain.Succeeded);
        Assert.NotEqual(old, sent.Hash);
        var paid = await ReloadRowAsync(payout.Id);
        Assert.Equal((BlockchainTransactionStatus.CONFIRMED, sent.Hash), (paid.Status, paid.TxHash));
        // The columns of an incoming payment stay empty on an outgoing row.
        Assert.Equal(
            ((DateTime?)null, (PaymentTimingDecision?)null, (DateTime?)null),
            (paid.BlockTime, paid.PaymentTimingDecision, paid.RefundEvaluatedAt));
        // Neither the SQL nor the tool touches the order's place in the payout
        // share (05 §12.10: only the release job does) or the buyer's payment.
        Assert.Equal(before, await ChannelStateAsync(tx));
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Marketplace_Payout_Of_An_Order_That_Went_The_Refund_Way_Is_Refused(BlockchainNetwork network)
    {
        var (tx, payout) = await SeedUnknownAsync(network, BlockchainTransactionStatus.FAILED);
        await MakeMarketplaceAsync(tx);
        await SettleUnpaidAsync(network, payout, "REVERTED");
        await ResumeAsync();
        var retry = await ProposeAsync(payout.Id);
        Assert.Null(retry.Error);
        Clock.Advance(TimeSpan.FromMinutes(12));

        var dispute = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await AssertRefusedAsync(RetryError.RefundStarted, payout, () => ApproveRetryAsync(retry.Value!.Id));
        await RunRefundConsumerAsync(tx);
        await DispatchAsync();
        await DispatchAsync();

        Assert.Equal(tx.BuyerRefundAddress, Assert.Single(Chain.Succeeded).To, ignoreCase: true);
    }

    [Fact]
    public async Task Before_The_Row_Is_Settled_Neither_The_Tool_Nor_The_Refund_Moves()
    {
        var (tx, payout) = await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.FAILED);
        await AssertRefusedAsync(RetryError.RowMayHaveLeft, payout, () => ProposeAsync(payout.Id));
        await AssertRefundBlockedAsync(tx);
    }

    [Fact]
    public async Task An_Ethereum_Nonce_Used_By_Another_Transaction_Frees_The_Refund_But_Not_The_Retry()
    {
        var (tx, payout) = await SeedUnknownAsync(BlockchainNetwork.ETHEREUM, BlockchainTransactionStatus.FAILED);
        var signed = Hash(BlockchainNetwork.ETHEREUM);
        Chain.Journal(payout.Id, signed);
        await PauseAsync();
        var fill = NotSent(await DescribeAsync(payout));
        fill["ethereumRecord"] = "NONCE_TAKEN";
        fill["latestNonce"] = 8;                 // the taken nonce: used on chain,
        fill["pendingNonce"] = 8;                // unknown to the journal
        // Only that one may be unexplained: a second could be the row's own earlier signature.
        foreach (var missing in new int?[] { null, 0, 2 })
            await RefusedAsync(51035, payout, new(fill) { ["missingNonces"] = missing });
        fill["missingNonces"] = 1;
        await SettleAsync(payout, fill);
        await ResumeAsync();

        await AssertRefusedAsync(RetryError.SignerRecordConflict, payout, () => ProposeAsync(payout.Id));
        var dispute = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
    }

    /// <summary>
    /// Doğrulama tur 1, bulgu 1 (⚠ PARA): günlük eski yedekten döndüyse satırın son
    /// imzasını değil öncekini gösterir; geri dönmüş eski hash "para gitmedi" demek değildir.
    /// </summary>
    [Theory]
    [InlineData("latestNonce", 8)]
    [InlineData("pendingNonce", 8)]
    [InlineData("missingNonces", 1)]
    [InlineData("missingNonces", null)]
    [InlineData("journalNextNonce", null)]
    public async Task A_Reopened_Ethereum_Row_Is_Reverted_Only_When_The_Journal_Knows_Every_Nonce(
        string field, int? value)
    {
        var (_, payout) = await SeedUnknownAsync(BlockchainNetwork.ETHEREUM, BlockchainTransactionStatus.PENDING);
        var first = Chain.Put(BlockchainNetwork.ETHEREUM, HotWallet(BlockchainNetwork.ETHEREUM), payout.ToAddress,
            payout.Amount, result: "REVERT", at: Now.AddHours(-2));
        await SeedApprovedRetryAsync(payout, first.Hash);
        await PauseAsync();
        var fill = Reverted(await DescribeAsync(payout), first);

        await RefusedAsync(51035, payout, new(fill) { [field] = value });
        await SettleAsync(payout, fill);
    }

    [Fact]
    public async Task A_Row_That_Was_Never_Reopened_Needs_The_Same_Proof_To_Be_Reverted()
    {
        var (_, payout) = await SeedUnknownAsync(BlockchainNetwork.ETHEREUM, BlockchainTransactionStatus.FAILED);
        var undone = Chain.Put(BlockchainNetwork.ETHEREUM, HotWallet(BlockchainNetwork.ETHEREUM), payout.ToAddress,
            payout.Amount, result: "REVERT");
        await PauseAsync();
        var fill = Reverted(await DescribeAsync(payout), undone);
        await RefusedAsync(51035, payout, new(fill) { ["missingNonces"] = 1 });
        await SettleAsync(payout, fill);
    }

    // =================================================================
    // Whose transfers were read (bulgu 5)
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionType.SELLER_PAYOUT)]
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.SELLER_PAYOUT)]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionType.BUYER_REFUND)]       // the sweep is confirmed: hot wallet
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.BUYER_REFUND)]   // the same
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionType.EXCESS_REFUND)]
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.EXCESS_REFUND)]
    public async Task Every_Result_Names_The_Rows_Own_Sender(BlockchainNetwork network, BlockchainTransactionType type)
    {
        foreach (var recorded in new[] { true, false })
        {
            var (tx, row) = await SeedUnknownRowAsync(network, type);
            var deposit = await DepositAsync(tx);
            var hot = HotWallet(network);
            var fromHot = type is BlockchainTransactionType.SELLER_PAYOUT or BlockchainTransactionType.BUYER_REFUND;
            var (own, other) = fromHot ? (hot, deposit) : (deposit, hot);
            if (recorded) await PatchAsync(row, b => b.FromAddress = own);
            await PauseAsync();
            var described = await DescribeAsync(row);
            var hash = new ChainTransfer(Hash(network), network, own, row.ToAddress, row.Amount, row.Token, "REVERT", Now);

            foreach (var fill in new[] { Sent(described, hash), Reverted(described, hash), NotSent(described) })
            {
                foreach (var wrong in new object?[] { null, "", other })
                    await RefusedAsync(51043, row, new(fill) { ["sender"] = wrong });
            }
            await SettleAsync(row, new(NotSent(described)) { ["sender"] = own });
        }
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Sender_The_Records_Cannot_Tell_Is_Refused(BlockchainNetwork network)
    {
        // The row records none and the network has had two hot wallets.
        var (_, payout) = await SeedUnknownAsync(network, BlockchainTransactionStatus.FAILED);
        var older = await SeedDeliveredAsync(network);
        await ReadAsync(c => c.Set<BlockchainTransaction>()
            .Where(b => b.TransactionId == older.Id && b.Type == BlockchainTransactionType.SWEEP)
            .ExecuteUpdateAsync(u => u.SetProperty(
                b => b.ToAddress, network == BlockchainNetwork.TRON ? TronBuyer : EvmBuyer)));
        await PauseAsync();
        var fill = NotSent(await DescribeAsync(payout));
        await RefusedAsync(51045, payout, fill);
        await RefusedAsync(51045, payout, new(fill) { ["panelHotWallet"] = null });
        await PatchAsync(payout, b => b.FromAddress = HotWallet(network));
        await SettleAsync(payout, fill);
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task A_Refund_Whose_Sweep_Is_On_Its_Way_Has_No_Known_Sender(BlockchainNetwork network)
    {
        var (tx, refund) = await SeedUnknownRowAsync(network, BlockchainTransactionType.BUYER_REFUND);
        await SetSweepAsync(tx, BlockchainTransactionStatus.DETECTED);
        await PauseAsync();
        var fill = NotSent(await DescribeAsync(refund));
        await RefusedAsync(51045, refund, fill);

        // A sweep that failed left the money on the deposit.
        await SetSweepAsync(tx, BlockchainTransactionStatus.FAILED);
        await RefusedAsync(51043, refund, fill);
        await SettleAsync(refund, new(fill) { ["sender"] = await DepositAsync(tx) });
    }

    [Fact]
    public async Task A_Restored_Row_With_A_Note_Can_Be_Settled_As_Not_Sent()
    {
        var (_, payout) = await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.FAILED, r =>
        {
            r.DispatchStartedAt = null;
            r.ErrorMessage = "POST_RESTORE_DUPLICATE: inceleniyor";
        });
        await PauseAsync();
        var described = await DescribeAsync(payout);
        await RefusedAsync(51020, payout, Sent(described, Chain.Put(BlockchainNetwork.TRON, TronHot, payout.ToAddress, 1m)));
        await SettleAsync(payout, NotSent(described));
        await ResumeAsync();
        await ReopenAsync(payout.Id);
    }

    // =================================================================
    // Rows from before T172t: the hash on the row is not the whole story
    // =================================================================

    [Fact]
    public async Task An_Old_Tron_Payout_Whose_First_Attempt_Left_Is_Bound_To_It_And_Blocks_The_Refund()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var first = Chain.Put(BlockchainNetwork.TRON, TronHot, tx.SellerPayoutAddress!, 49.5m);
        var second = Chain.Put(BlockchainNetwork.TRON, TronHot, tx.SellerPayoutAddress!, 49.5m, result: "OUT_OF_ENERGY");
        var payout = await SeedPayoutAsync(tx, r =>
        {
            r.Status = BlockchainTransactionStatus.FAILED;
            r.TxHash = second.Hash;
            r.RetryCount = 1;
            r.ErrorMessage = "TRANSFER_REVERTED: OUT_OF_ENERGY";
        });
        var listed = Assert.Single(await ListAsync());
        Assert.Equal(("TRON_FAILED_HASH", payout.Id), ((string)listed["Kind"]!, (Guid)listed["Id"]!));
        await AssertRefusedAsync(RetryError.UnmatchedTransferFound, payout, () => ProposeAsync(payout.Id));

        await PauseAsync();
        await SettleAsync(payout, Sent(await DescribeAsync(payout), first));

        var audit = await SettledAuditAsync();
        Assert.Equal(second.Hash, audit.Before.GetProperty("txHash").GetString());
        Assert.Equal(first.Hash, audit.After.GetProperty("txHash").GetString());
        await AssertPaidAsync(tx, payout, first);
        Assert.Empty(await ListAsync());
    }

    // =================================================================
    // What the script refuses
    // =================================================================

    [Fact]
    public async Task Nothing_Is_Written_Before_The_Conditions_Are_Met()
    {
        var (_, tron) = await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.FAILED);
        var (_, ethereum) = await SeedUnknownAsync(BlockchainNetwork.ETHEREUM, BlockchainTransactionStatus.FAILED);
        var described = await DescribeAsync(tron);
        await RefusedAsync(51002, tron, NotSent(described));               // sending is not paused
        await PauseAsync(secondsAgo: 200);
        await RefusedAsync(51003, tron, NotSent(described));               // paused, 300 seconds not over
        await PauseAsync();

        async Task Refuse(int number, BlockchainTransaction row, string field, object? value, bool sent = false)
        {
            var text = await DescribeAsync(row);
            var fill = sent ? Sent(text, new ChainTransfer(Hash(row.Network), row.Network, HotWallet(row.Network),
                row.ToAddress, row.Amount, row.Token, "SUCCESS", Now)) : NotSent(text);
            fill[field] = value;
            await RefusedAsync(number, row, fill);
        }

        await Refuse(51001, tron, "result", null);
        await Refuse(51001, tron, "result", "GONE");
        await Refuse(51004, tron, "approvedBy", Admin.Id);                 // the same person twice
        await Refuse(51004, tron, "approvedBy", Guid.NewGuid());
        await Refuse(51004, tron, "preparedBy", null);
        await Refuse(51005, tron, "evidence", "baktim");
        await Refuse(51010, tron, "rowId", Guid.NewGuid());
        await Refuse(51010, tron, "seenDispatchStartedAt", Now);
        await Refuse(51010, tron, "seenStatus", "PENDING");
        await Refuse(51030, tron, "serviceRestartedAt", null);
        await Refuse(51030, tron, "serviceRestartedAt", Now.AddMinutes(-26)); // before the 300 seconds were over
        await Refuse(51031, tron, "evidenceReadAt", null);
        await Refuse(51031, tron, "evidenceReadAt", Now.AddMinutes(-21));
        await Refuse(51031, tron, "evidenceReadAt", Now.AddMinutes(30));
        await Refuse(51032, tron, "evidenceReadAt", Now.AddMinutes(-11));  // nine minutes after the restart
        await Refuse(51033, tron, "tronSolidBlockAt", null);
        await Refuse(51033, tron, "tronSolidBlockAt", Now.AddMinutes(-20).AddSeconds(59));
        await Refuse(51034, ethereum, "ethereumRecord", null);
        await Refuse(51034, ethereum, "ethereumRecord", "EMPTY");
        await Refuse(51035, ethereum, "latestNonce", 8);                   // the account is ahead of the journal
        await Refuse(51035, ethereum, "pendingNonce", 8);
        await Refuse(51035, ethereum, "missingNonces", 1);
        await Refuse(51035, ethereum, "journalNextNonce", null);
        await Refuse(51040, tron, "txHash", Hash(BlockchainNetwork.TRON));
        await Refuse(51041, tron, "txHash", null, sent: true);
        await Refuse(51041, tron, "txHash", Hash(BlockchainNetwork.ETHEREUM), sent: true);
        await Refuse(51041, ethereum, "txHash", Hash(BlockchainNetwork.TRON), sent: true);
        await Refuse(51043, tron, "sender", null, sent: true);

        var inboundHash = await ReadAsync(c => c.Set<BlockchainTransaction>()
            .Where(b => b.TransactionId == tron.TransactionId && b.TxHash != null).Select(b => b.TxHash!).FirstAsync());
        await Refuse(51042, tron, "txHash", inboundHash, sent: true);

        await PatchAsync(tron, b => b.FromAddress = TronHot);
        await Refuse(51043, tron, "sender", TronBuyer, sent: true);

        await PatchAsync(ethereum, b => b.Status = BlockchainTransactionStatus.PENDING);
        await PatchAsync(ethereum, b => b.DispatchStartedAt = null);
        await Refuse(51021, ethereum, "evidence", Evidence);               // simply waiting for its turn
        await PatchAsync(ethereum, b =>
        {
            b.Status = BlockchainTransactionStatus.FAILED;
            b.ErrorMessage = "REFUND_SUPERSEDED_PAYOUT: iade";
        });
        await Refuse(51013, ethereum, "txHash", Hash(BlockchainNetwork.ETHEREUM), sent: true);
        await PatchAsync(ethereum, b =>
        {
            b.Status = BlockchainTransactionStatus.DETECTED;
            b.TxHash = Hash(BlockchainNetwork.ETHEREUM);
        });
        await Refuse(51012, ethereum, "evidence", Evidence);
        var inbound = await ReadAsync(c => c.Set<BlockchainTransaction>().AsNoTracking()
            .FirstAsync(b => b.Type == BlockchainTransactionType.BUYER_PAYMENT));
        await Refuse(51011, inbound, "evidence", Evidence);
    }

    [Fact]
    public async Task A_Twin_Row_Stops_The_Binding_Until_The_Transfers_Were_Counted()
    {
        var (_, payout) = await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.FAILED);
        await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.PENDING);
        var left = Chain.Put(BlockchainNetwork.TRON, TronHot, payout.ToAddress, payout.Amount);
        await PauseAsync();
        var fill = Sent(await DescribeAsync(payout), left);

        await RefusedAsync(51044, payout, fill);
        fill["identicalRowsCounted"] = true;
        await SettleAsync(payout, fill);
    }

    [Fact]
    public async Task The_List_Shows_Every_Row_To_Look_At_And_Nothing_Else()
    {
        var (_, waiting) = await SeedUnknownAsync(BlockchainNetwork.ETHEREUM, BlockchainTransactionStatus.PENDING);
        var (_, failed) = await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.FAILED);
        var (_, restored) = await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.FAILED, r =>
        {
            r.DispatchStartedAt = null;
            r.ErrorMessage = "POST_RESTORE_DUPLICATE: inceleniyor";
        });
        var (_, tronHash) = await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.FAILED,
            r => r.TxHash = Hash(BlockchainNetwork.TRON));
        // Not for this list: a final Ethereum revert, a row in the queue, a refused one, a sent one.
        await SeedUnknownAsync(BlockchainNetwork.ETHEREUM, BlockchainTransactionStatus.FAILED,
            r => r.TxHash = Hash(BlockchainNetwork.ETHEREUM));
        await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.PENDING, r => r.DispatchStartedAt = null);
        await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.FAILED, r => r.DispatchStartedAt = null);
        await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.DETECTED,
            r => r.TxHash = Hash(BlockchainNetwork.TRON));

        var rows = await ListAsync();

        Assert.Equal(
            new[] { (waiting.Id, "UNKNOWN_OUTCOME"), (failed.Id, "UNKNOWN_OUTCOME"), (restored.Id, "UNKNOWN_OUTCOME"),
                (tronHash.Id, "TRON_FAILED_HASH") }.OrderBy(x => x.Item1),
            rows.Select(r => ((Guid)r["Id"]!, (string)r["Kind"]!)).OrderBy(x => x.Item1));
        Assert.Equal("TRON_FAILED_HASH", rows[^1]["Kind"]);
        // What the chain search of S.3 needs: the deposit and the moment to search from.
        var described = rows.Single(r => (Guid)r["Id"]! == failed.Id);
        var deposit = await ReadAsync(c => c.Set<PaymentAddress>().SingleAsync(p => p.TransactionId == failed.TransactionId));
        Assert.Equal(deposit.Address, described["DepositAddress"]);
        // One hour before the earlier of the two moments, like the tool (bulgu 4).
        Assert.True(failed.CreatedAt < failed.DispatchStartedAt);
        AssertSearchedFrom(failed.CreatedAt.AddHours(-1), described);
        // A row the restore wrote anew may repeat a payment as old as its transaction.
        var restoredTx = await ReadAsync(c => c.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == restored.TransactionId));
        Assert.NotEqual(restoredTx.CreatedAt, restored.CreatedAt);
        AssertSearchedFrom(
            (restoredTx.CreatedAt < restored.CreatedAt ? restoredTx.CreatedAt : restored.CreatedAt).AddHours(-1),
            rows.Single(r => (Guid)r["Id"]! == restored.Id));

        static void AssertSearchedFrom(DateTime expected, Dictionary<string, object?> row) => Assert.Equal(
            new DateTimeOffset(DateTime.SpecifyKind(expected, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
            long.Parse((string)row["SearchSinceMs"]!, CultureInfo.InvariantCulture), 1.0);
    }

    [Fact]
    public async Task The_Search_Starts_Where_The_Tool_Starts_It()
    {
        var (_, stamped) = await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.FAILED,
            r => r.DispatchStartedAt = Now.AddHours(-3)); // before the row: a clock that went back
        var (_, restored) = await SeedUnknownAsync(BlockchainNetwork.TRON, BlockchainTransactionStatus.FAILED, r =>
        {
            r.DispatchStartedAt = null;
            r.ErrorMessage = "POST_RESTORE_DUPLICATE: inceleniyor";
        });
        await ReadAsync(c => c.Set<Transaction>().Where(t => t.Id == restored.TransactionId)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.CreatedAt, Now.AddDays(-4))));

        foreach (var row in await ListAsync())
        {
            var since = DateTimeOffset.FromUnixTimeMilliseconds(
                long.Parse((string)row["SearchSinceMs"]!, CultureInfo.InvariantCulture)).UtcDateTime;
            var expected = (Guid)row["Id"]! == stamped.Id ? Now.AddHours(-4) : Now.AddDays(-4).AddHours(-1);
            Assert.True((since - expected).Duration() < TimeSpan.FromSeconds(1), $"{since:O} / {expected:O}");
        }
    }

    // =================================================================
    // Steps
    // =================================================================

    /// <summary>Any outbound row handed to the signer and never answered.</summary>
    private async Task<(Transaction Tx, BlockchainTransaction Row)> SeedUnknownRowAsync(
        BlockchainNetwork network, BlockchainTransactionType type)
    {
        if (type == BlockchainTransactionType.SELLER_PAYOUT)
            return await SeedUnknownAsync(network, BlockchainTransactionStatus.FAILED);
        var tx = await SeedDeliveredAsync(network, TransactionStatus.CANCELLED_ADMIN);
        var row = await SeedRowAsync(tx, type, r =>
        {
            r.Status = BlockchainTransactionStatus.FAILED;
            r.CreatedAt = Now.AddHours(-2);
            r.DispatchStartedAt = Now.AddHours(-1);
            r.ErrorMessage = "TRANSPORT_FAILURE: no answer";
        });
        return (tx, await ReloadRowAsync(row.Id));
    }

    private Task<string> DepositAsync(Transaction tx) => ReadAsync(c => c.Set<PaymentAddress>()
        .Where(p => p.TransactionId == tx.Id).Select(p => p.Address).SingleAsync());

    private Task SetSweepAsync(Transaction tx, BlockchainTransactionStatus status) => ReadAsync(async ctx =>
    {
        var sweep = await ctx.Set<BlockchainTransaction>()
            .SingleAsync(b => b.TransactionId == tx.Id && b.Type == BlockchainTransactionType.SWEEP);
        sweep.Status = status;
        sweep.ConfirmedAt = null;
        sweep.ConfirmationCount = 0;
        return await ctx.SaveChangesAsync();
    });

    /// <summary>A payout handed to the signer an hour ago and never answered.</summary>
    private async Task<(Transaction Tx, BlockchainTransaction Payout)> SeedUnknownAsync(
        BlockchainNetwork network, BlockchainTransactionStatus status, Action<BlockchainTransaction>? customise = null)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx, r =>
        {
            r.Status = status;
            r.CreatedAt = Now.AddHours(-2);
            r.DispatchStartedAt = Now.AddHours(-1);
            r.ErrorMessage = "TRANSPORT_FAILURE: no answer";
            customise?.Invoke(r);
        });
        return (tx, await ReloadRowAsync(payout.Id));
    }

    private async Task<(Transaction Tx, BlockchainTransaction Payout, string? OldHash)> SettleUnpaidAsync(
        BlockchainNetwork network, BlockchainTransactionStatus status, string result)
    {
        var (tx, payout) = await SeedUnknownAsync(network, status);
        return (tx, payout, await SettleUnpaidAsync(network, payout, result));
    }

    private async Task<string?> SettleUnpaidAsync(
        BlockchainNetwork network, BlockchainTransaction payout, string result)
    {
        string? hash = null;
        var fill = NotSent(await DescribeAsync(payout));
        if (result == "REVERTED")
        {
            hash = Chain.Put(network, HotWallet(network), payout.ToAddress, payout.Amount, result: "REVERT",
                at: Now.AddMinutes(-55)).Hash;
            if (network == BlockchainNetwork.ETHEREUM) Chain.Journal(payout.Id, hash);
            fill["result"] = "REVERTED";
            fill["txHash"] = hash;
            fill["sender"] = HotWallet(network);
            fill["ethereumRecord"] = null;
        }
        await PauseAsync();
        await SettleAsync(payout, fill);

        var settled = await ReloadRowAsync(payout.Id);
        Assert.Equal((BlockchainTransactionStatus.FAILED, hash), (settled.Status, settled.TxHash));
        Assert.Equal(result == "REVERTED", settled.DispatchStartedAt is not null);
        return hash;
    }

    /// <summary>The order as the marketplace will leave it: released for payout, its payment accepted in time.</summary>
    private Task MakeMarketplaceAsync(Transaction tx) => ReadAsync(async ctx =>
    {
        var order = await ctx.Set<Transaction>().SingleAsync(t => t.Id == tx.Id);
        order.Channel = TransactionChannel.MARKETPLACE;
        order.PaymentGraceEndsAt = Now.AddDays(-9);
        order.DeliveryTimeoutMinutes = 720;
        order.PayoutReleasedAt = Now.AddHours(-3);
        var payment = await ctx.Set<BlockchainTransaction>().SingleAsync(
            b => b.TransactionId == tx.Id && b.Type == BlockchainTransactionType.BUYER_PAYMENT);
        payment.BlockTime = Now.AddDays(-9);
        payment.PaymentOutcome = PaymentOutcome.ACCEPTED;
        return await ctx.SaveChangesAsync();
    });

    private Task<string> ChannelStateAsync(Transaction tx) => ReadAsync(async ctx =>
    {
        var t = await ctx.Set<Transaction>().AsNoTracking().SingleAsync(x => x.Id == tx.Id);
        var p = await ctx.Set<BlockchainTransaction>().AsNoTracking().SingleAsync(
            b => b.TransactionId == tx.Id && b.Type == BlockchainTransactionType.BUYER_PAYMENT);
        return string.Join('|', t.Channel, t.PaymentGraceEndsAt?.Ticks, t.DeliveryTimeoutMinutes, t.PayoutReleasedAt?.Ticks,
            p.BlockTime?.Ticks, p.PaymentTimingDecision, p.PaymentOutcome, p.RefundEvaluatedAt?.Ticks);
    });

    private async Task AssertPaidAsync(Transaction tx, BlockchainTransaction payout, ChainTransfer left)
    {
        await ResumeAsync();
        await ConfirmAsync();
        await DispatchAsync();
        var row = await ReloadRowAsync(payout.Id);
        Assert.Equal((BlockchainTransactionStatus.CONFIRMED, left.Hash), (row.Status, row.TxHash));
        Assert.Empty(Chain.Requests); // the platform sent nothing more
        await AssertRefusedAsync(RetryError.RowNotFailed, row, () => ProposeAsync(row.Id));
        await AssertRefundBlockedAsync(tx);
    }

    private async Task AssertRefundBlockedAsync(Transaction tx)
    {
        var dispute = await SeedEscalatedDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.PayoutBlocksRefund,
            (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
    }

    private Task PauseAsync(int secondsAgo = 1800) => SetPauseAsync("true", secondsAgo);

    private Task ResumeAsync() => SetPauseAsync("false", 0);

    private Task SetPauseAsync(string value, int secondsAgo) => ReadAsync(ctx => ctx.Set<SystemSetting>()
        .Where(s => s.Key == PauseKey).ExecuteUpdateAsync(u => u
            .SetProperty(s => s.Value, value)
            .SetProperty(s => s.UpdatedAt, DateTime.UtcNow.AddSeconds(-secondsAgo))));

    private Task PatchAsync(BlockchainTransaction row, Action<BlockchainTransaction> change) => ReadAsync(async ctx =>
    {
        change(await ctx.Set<BlockchainTransaction>().SingleAsync(b => b.Id == row.Id));
        return await ctx.SaveChangesAsync();
    });

    /// <summary>The "row as the list showed it" part of the block, copied from the list's own output.</summary>
    private async Task<Dictionary<string, object?>> DescribeAsync(BlockchainTransaction row)
    {
        var listed = (await ListAsync()).SingleOrDefault(r => (Guid)r["Id"]! == row.Id);
        var now = await ReloadRowAsync(row.Id);
        return new Dictionary<string, object?>
        {
            ["rowId"] = row.Id,
            ["seenStatus"] = listed?["Status"] ?? now.Status.ToString(),
            ["seenTxHash"] = listed is null ? now.TxHash : listed["TxHash"],
            ["seenDispatchStartedAt"] = listed is null ? now.DispatchStartedAt : listed["DispatchStartedAt"],
            ["preparedBy"] = Admin.Id,
            ["approvedBy"] = SecondAdmin.Id,
            ["evidence"] = Evidence,
            ["sender"] = HotWallet(row.Network),
            ["panelHotWallet"] = Wallets.For(row.Network).HotWalletAddress,
        };
    }

    private Dictionary<string, object?> Sent(Dictionary<string, object?> row, ChainTransfer left) => new(row)
    {
        ["result"] = "SENT",
        ["txHash"] = left.Hash,
        ["sender"] = left.From,
    };

    /// <summary>Paused 30 minutes ago, restarted 20 minutes ago, read 5 minutes ago.</summary>
    private Dictionary<string, object?> NotSent(Dictionary<string, object?> row) => new(row)
    {
        ["result"] = "NOT_SENT",
        ["serviceRestartedAt"] = ReadingTime.AddMinutes(-20),
        ["evidenceReadAt"] = ReadingTime.AddMinutes(-5),
        ["tronSolidBlockAt"] = ReadingTime.AddMinutes(-6),
        ["ethereumRecord"] = "NONE",
        ["journalNextNonce"] = 7,
        ["latestNonce"] = 7,
        ["pendingNonce"] = 7,
        ["missingNonces"] = 0,
    };

    /// <summary>The same reading as <see cref="NotSent"/>, with the transaction the chain undid.</summary>
    private Dictionary<string, object?> Reverted(Dictionary<string, object?> row, ChainTransfer undone) => new(NotSent(row))
    {
        ["result"] = "REVERTED",
        ["txHash"] = undone.Hash,
        ["sender"] = undone.From,
        ["ethereumRecord"] = null,
    };

    /// <summary>The row was opened once before: the approved request keeps the hash it had.</summary>
    private Task SeedApprovedRetryAsync(BlockchainTransaction row, string previousHash) => ReadAsync(async ctx =>
    {
        ctx.Set<OutboundRowRetry>().Add(new OutboundRowRetry
        {
            Id = Guid.NewGuid(),
            BlockchainTransactionId = row.Id,
            Network = row.Network,
            PreviousTxHash = previousHash,
            RowFingerprint = new string('0', 64),
            Reason = Reason,
            ProposalEvidence = "{}",
            DecisionEvidence = "{}",
            Status = OutboundRowRetryStatus.APPROVED,
            ProposedByAdminId = Admin.Id,
            DecidedByAdminId = SecondAdmin.Id,
            DecidedAt = Now.AddMinutes(-90),
        });
        return await ctx.SaveChangesAsync();
    });

    /// <summary>Preview first (it must leave no trace), then for real.</summary>
    private async Task SettleAsync(BlockchainTransaction row, Dictionary<string, object?> fill)
    {
        var before = await StateAsync(row.Id);
        var preview = await RunSettleAsync(fill, apply: false);
        Assert.StartsWith("PREVIEW ONLY", (string)preview[^1]["Outcome"]!);
        Assert.Equal(before, await StateAsync(row.Id));

        var written = await RunSettleAsync(fill, apply: true);
        Assert.Equal("WRITTEN", written[^1]["Outcome"]);

        var (old, now) = await SettledAuditAsync();
        Assert.Equal(row.Status.ToString(), old.GetProperty("status").GetString());
        Assert.Equal((string?)fill["result"], now.GetProperty("result").GetString());
        Assert.Equal(row.TransactionId, now.GetProperty("transactionId").GetGuid());
        Assert.Equal(Admin.Id, now.GetProperty("preparedByAdminId").GetGuid());
        Assert.Equal(SecondAdmin.Id, now.GetProperty("approvedByAdminId").GetGuid());
        Assert.Equal(Evidence, now.GetProperty("evidence").GetString());
        Assert.StartsWith("SETTLED_" + fill["result"], (await ReloadRowAsync(row.Id)).ErrorMessage);
    }

    private async Task RefusedAsync(int number, BlockchainTransaction row, Dictionary<string, object?> fill)
    {
        var before = await StateAsync(row.Id);
        var refused = await Record.ExceptionAsync(() => RunSettleAsync(fill, apply: true));
        Assert.True(refused is SqlException { Number: var n } && n == number, $"expected {number}, got: {refused}");
        Assert.Equal(before, await StateAsync(row.Id));
    }

    private async Task<string> StateAsync(Guid rowId)
    {
        var row = await ReloadRowAsync(rowId);
        return JsonSerializer.Serialize(new
        {
            row.Status,
            row.TxHash,
            row.DispatchStartedAt,
            row.FromAddress,
            row.ErrorMessage,
            row.NextAttemptAt,
            row.ConfirmationCount,
            Audits = await CountAuditAsync(AuditAction.OUTBOUND_ROW_SETTLED),
        });
    }

    private Task<(JsonElement Before, JsonElement After)> SettledAuditAsync() => ReadAsync(async ctx =>
    {
        // Through the entity: the row the script wrote must be readable by the application.
        var log = await ctx.Set<AuditLog>().AsNoTracking()
            .Where(a => a.Action == AuditAction.OUTBOUND_ROW_SETTLED).OrderByDescending(a => a.Id).FirstAsync();
        Assert.Equal(SecondAdmin.Id, log.ActorId);
        return (JsonSerializer.Deserialize<JsonElement>(log.OldValue!), JsonSerializer.Deserialize<JsonElement>(log.NewValue!));
    });

    // =================================================================
    // The files themselves
    // =================================================================

    private async Task<List<Dictionary<string, object?>>> ListAsync() =>
        (await RunAsync(Script("list-unsettled-outbound-rows.sql")))
        .Select(r => JsonSerializer.Deserialize<JsonElement>((string)r["UnsettledRow"]!))
        .Select(e => e.EnumerateObject().ToDictionary(p => p.Name, p => (object?)(p.Value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String when p.Name == "Id" => p.Value.GetGuid(),
            JsonValueKind.String => p.Value.GetString(),
            _ => p.Value.GetRawText(),
        })))
        .ToList();

    /// <summary>Fills in the block as the runbook tells the owner to, and changes nothing else.</summary>
    private Task<List<Dictionary<string, object?>>> RunSettleAsync(Dictionary<string, object?> fill, bool apply)
    {
        var sql = Script("settle-outbound-row.sql");
        foreach (var (name, value) in new Dictionary<string, object?>(fill) { ["apply"] = apply })
        {
            var line = new Regex($@"^(DECLARE @{name} [^=\r\n]+= )[^;\r\n]+;", RegexOptions.Multiline);
            Assert.Single(line.Matches(sql));
            sql = line.Replace(sql, m => m.Groups[1].Value + Literal(value) + ";");
        }
        return RunAsync(sql);
    }

    private static string Literal(object? value) => value switch
    {
        null or DBNull => "NULL",
        bool b => b ? "1" : "0",
        int i => i.ToString(CultureInfo.InvariantCulture),
        DateTime d => $"'{d.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture)}'",
        _ => $"'{value}'",
    };

    /// <summary>With the session options sqlcmd starts with, not the ones SqlClient would set.</summary>
    private async Task<List<Dictionary<string, object?>>> RunAsync(string sql)
    {
        await using var ctx = CreateContext();
        await ctx.Database.OpenConnectionAsync();
        var connection = (SqlConnection)ctx.Database.GetDbConnection();
        await using (var options = new SqlCommand("SET QUOTED_IDENTIFIER OFF;", connection))
        {
            await options.ExecuteNonQueryAsync();
        }
        var rows = new List<Dictionary<string, object?>>();
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        do
        {
            while (await reader.ReadAsync())
            {
                rows.Add(Enumerable.Range(0, reader.FieldCount).ToDictionary(
                    reader.GetName, i => reader.IsDBNull(i) ? null : reader.GetValue(i)));
            }
        } while (await reader.NextResultAsync());
        return rows;
    }

    private static string Script(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "scripts", "db"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, "scripts", "db", name));
    }
}
