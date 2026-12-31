using Microsoft.EntityFrameworkCore;
using Skinora.API.Services.WalletClosures;
using Skinora.Disputes.Application.Admin;
using Skinora.Payments.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T179 (⚠ PARA) — yeniden gönderme aracı (07 §9.37), gerçek SQL Server'da ve
/// gerçek gönderim, onay, itiraz ve iade servisleriyle. Araç yanılırsa para iki
/// kez gider; bu yüzden her ret hâli ayrı sınanır.
/// </summary>
public class OutboundRowRetryTests : OutboundRowRetryScenario
{
    // =================================================================
    // The whole way: reverted, opened again, sent once more — once
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task A_Reverted_Payout_Is_Opened_By_Two_Admins_And_Sent_Exactly_Once_With_A_New_Hash(
        BlockchainNetwork network)
    {
        var (tx, payout) = await SeedRevertedPayoutAsync(network);
        var oldHash = payout.TxHash!;
        await ReadAsync(ctx => ctx.Set<BlockchainTransaction>().Where(b => b.Id == payout.Id)
            .ExecuteUpdateAsync(u => u
                .SetProperty(b => b.RetryCount, 4)
                .SetProperty(b => b.ConfirmationCount, 25)
                .SetProperty(b => b.ApprovedAt, Start.UtcDateTime)
                .SetProperty(b => b.ApprovedByAdminId, Admin.Id)
                .SetProperty(b => b.PlatformNetworkCost, 1250m)));

        var proposed = await ProposeAsync(payout.Id);
        Assert.Null(proposed.Error);
        Assert.Equal(OutboundRowRetryStatus.PROPOSED, proposed.Value!.Status);
        Assert.Equal(oldHash, proposed.Value.PreviousTxHash);
        Assert.Equal(BlockchainTransactionStatus.FAILED, (await ReloadRowAsync(payout.Id)).Status);
        Clock.Advance(TimeSpan.FromMinutes(12));
        var approved = await ApproveRetryAsync(proposed.Value.Id);
        Assert.Null(approved.Error);
        Assert.Equal(OutboundRowRetryStatus.APPROVED, approved.Value!.Status);

        var open = await ReloadRowAsync(payout.Id);
        Assert.Equal(BlockchainTransactionStatus.PENDING, open.Status);
        Assert.Null(open.TxHash);
        Assert.Null(open.DispatchStartedAt);
        Assert.Null(open.NextAttemptAt);
        Assert.Null(open.BlockNumber);
        Assert.Null(open.ApprovedAt);
        Assert.Null(open.ApprovedByAdminId);
        Assert.Equal(0, open.RetryCount);
        Assert.Equal(0, open.ConfirmationCount);
        // Gönderen boşalır: yeni deneme hangi hesaptan çıkarsa onu yazar (T179 tur 2).
        Assert.Equal((payout.Amount, payout.ToAddress, string.Empty, payout.Token),
            (open.Amount, open.ToAddress, open.FromAddress, open.Token));

        await DispatchAsync();
        await DispatchAsync();
        await ConfirmAsync();
        await DispatchAsync();

        var sent = Assert.Single(Chain.Succeeded);
        Assert.NotEqual(oldHash, sent.Hash);
        var done = await ReloadRowAsync(payout.Id);
        Assert.Equal(BlockchainTransactionStatus.CONFIRMED, done.Status);
        Assert.Equal(sent.Hash, done.TxHash);
        // Only the service that remembers ids is told what it replaces.
        Assert.Equal(
            network == BlockchainNetwork.ETHEREUM ? oldHash : null, Chain.Requests[^1].ReplacesRevertedTxHash);

        // The old attempt lives on in the audit log.
        var audit = Assert.Single(await AuditValuesAsync(AuditAction.OUTBOUND_ROW_RETRY_APPROVED));
        var before = audit.GetProperty("before");
        Assert.Equal(oldHash, before.GetProperty("txHash").GetString());
        Assert.Equal(4, before.GetProperty("retryCount").GetInt32());
        Assert.Equal(Admin.Id, before.GetProperty("approvedByAdminId").GetGuid());
        Assert.Equal(1250m, before.GetProperty("platformNetworkCost").GetDecimal());
        Assert.NotEqual(default, before.GetProperty("dispatchStartedAt").GetDateTime());
        Assert.Equal("REVERT", audit.GetProperty("evidence").GetProperty("hash").GetProperty("result").GetString());
        Assert.Equal(tx.Id, audit.GetProperty("transactionId").GetGuid());
        Assert.Single(await AuditValuesAsync(AuditAction.OUTBOUND_ROW_RETRY_PROPOSED));
    }

    [Fact]
    public async Task An_Ethereum_Row_That_Reverts_Twice_Is_Replaced_By_Its_Last_Hash()
    {
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.ETHEREUM);
        await ReopenAsync(payout.Id);
        await SendAndRevertAsync();
        var second = (await ReloadRowAsync(payout.Id)).TxHash!;
        Assert.NotEqual(payout.TxHash, second);

        await ReopenAsync(payout.Id);
        await DispatchAsync();
        await ConfirmAsync();

        Assert.Equal(second, Chain.Requests[^1].ReplacesRevertedTxHash);
        Assert.Single(Chain.Succeeded);
        Assert.Equal(BlockchainTransactionStatus.CONFIRMED, (await ReloadRowAsync(payout.Id)).Status);
    }

    [Fact]
    public async Task A_Reopened_Ethereum_Row_The_Service_Has_Another_Signature_For_Stays_Unknown()
    {
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.ETHEREUM);
        await ReopenAsync(payout.Id);
        Chain.BroadcastRefusal = new(
            TransferBroadcastStatus.InvalidRequest, null, "REVERTED_HASH_MISMATCH", "the id has another hash");
        await DispatchAsync();
        Chain.BroadcastRefusal = null;

        var row = await ReloadRowAsync(payout.Id);
        Assert.NotNull(row.DispatchStartedAt); // something is signed under this id
        await AssertRefusedAsync(
            row.Status == BlockchainTransactionStatus.FAILED ? RetryError.RowMayHaveLeft : RetryError.RowNotFailed,
            row, () => ProposeAsync(row.Id));
        await DispatchAsync();
        Assert.Empty(Chain.Succeeded);
    }

    [Fact]
    public async Task A_Reopened_Ethereum_Row_The_Service_Refused_To_Sign_Can_Be_Opened_Again()
    {
        // The journal still holds only the reverted transaction, which the row no longer shows.
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.ETHEREUM);
        await ReopenAsync(payout.Id);
        await PatchAsync(payout, b =>
        {
            b.Status = BlockchainTransactionStatus.FAILED;
            b.ErrorMessage = "TOKEN_PAUSED: refused before signing";
        });

        await ReopenAsync(payout.Id);
        await DispatchAsync();

        Assert.Equal(payout.TxHash, Chain.Requests[^1].ReplacesRevertedTxHash);
        Assert.Single(Chain.Succeeded);
    }

    /// <summary>
    /// Bulgu 1'in uçtan uca yolu (⚠ PARA): cevap kayboldu, günlük eski yedekten döndü.
    /// Servis artık "bekle" yerine JOURNAL_BEHIND_CHAIN der (Replacement.test.ts); damga
    /// kalır, bu yüzden ne iade açılır ne araç satırı yeniden açar.
    /// </summary>
    [Fact]
    public async Task A_Lost_Answer_And_A_Lost_Journal_Open_Neither_The_Refund_Nor_The_Row()
    {
        var (tx, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.ETHEREUM);
        await ReopenAsync(payout.Id);
        Chain.BroadcastRefusal = new(TransferBroadcastStatus.TransientFailure, null, "TRANSPORT_FAILURE", "no answer");
        await DispatchAsync();
        Chain.BroadcastRefusal = new(
            TransferBroadcastStatus.TransientFailure, null, "JOURNAL_BEHIND_CHAIN", "nothing signed until an operator acknowledges");
        Clock.Advance(TimeSpan.FromHours(1));
        await DispatchAsync();

        var row = await ReloadRowAsync(payout.Id);
        Assert.StartsWith("JOURNAL_BEHIND_CHAIN", row.ErrorMessage);
        Assert.Equal(BlockchainTransactionStatus.PENDING, row.Status);
        Assert.NotNull(row.DispatchStartedAt);
        await AssertRefusedAsync(RetryError.RowNotFailed, row, () => ProposeAsync(row.Id));
        var dispute = await SeedEscalatedDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.PayoutBlocksRefund,
            (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        Assert.Empty(Chain.Succeeded);
    }

    public static TheoryData<string, int, int, int> IncompleteJournals() => new()
    {
        // what is off | latest | pending | missing (the journal's next nonce is 5)
        { "latest", 6, 5, 0 },
        { "pending", 5, 6, 0 },
        { "missing", 5, 5, 1 },
        { "an old backup", 9, 9, 4 },
    };

    /// <summary>
    /// Doğrulama tur 1, bulgu 1 (⚠ PARA): satır bir kez açıldı, servis yeni işlemi
    /// (H1) imzaladı ve cevabı kayboldu; günlük eski yedekten döndü ve yalnız geri
    /// dönmüş H0'ı gösteriyor. H1 ödemiş olabilir, eksik nonce bunu söyler.
    /// </summary>
    [Theory]
    [MemberData(nameof(IncompleteJournals))]
    public async Task A_Reopened_Row_Without_A_Hash_Needs_A_Journal_That_Knows_Every_Nonce(
        string what, int latest, int pending, int missing)
    {
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.ETHEREUM);
        await ReopenAsync(payout.Id);
        await PatchAsync(payout, b =>
        {
            b.Status = BlockchainTransactionStatus.FAILED;
            b.ErrorMessage = "TOKEN_CONTRACT_UNSAFE: refused before signing";
        });
        payout = await ReloadRowAsync(payout.Id);
        var known = new SigningRecord([Chain.Transfers.Single().Hash], false, true);
        var incomplete = new SigningRecordResult(known, 5, latest, pending, missing);

        Chain.JournalOverride = incomplete;
        await AssertRefusedAsync(
            RetryError.SignerRecordConflict, payout, () => ProposeAsync(payout.Id), label: "request, " + what);

        // The same row and record with every nonce accounted for is accepted.
        Chain.JournalOverride = new SigningRecordResult(known, 5, 5, 5, 0);
        var retry = await ProposeAsync(payout.Id);
        Assert.Null(retry.Error);

        Chain.JournalOverride = incomplete;
        await AssertRefusedAsync(
            RetryError.SignerRecordConflict, payout, () => ApproveRetryAsync(retry.Value!.Id), label: "approval, " + what);
        Chain.JournalOverride = new SigningRecordResult(known, 5, 5, 5, 0);
        Assert.Null((await ApproveRetryAsync(retry.Value!.Id)).Error);
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task A_Row_The_Service_Never_Signed_Is_Opened_On_The_Search_Or_The_Journal_Alone(
        BlockchainNetwork network)
    {
        var row = await SeedFailedAsync(network, BlockchainTransactionType.SELLER_PAYOUT);
        Clock.Advance(TimeSpan.FromMinutes(20));

        await ReopenAsync(row.Id);

        Assert.Equal(BlockchainTransactionStatus.PENDING, (await ReloadRowAsync(row.Id)).Status);
        Assert.Null((await ReadAsync(c => c.Set<OutboundRowRetry>().SingleAsync())).PreviousTxHash);
    }

    // =================================================================
    // Two people
    // =================================================================

    [Fact]
    public async Task The_Admin_Who_Asked_Cannot_Approve()
    {
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.TRON);
        var retry = (await ProposeAsync(payout.Id)).Value!;
        Clock.Advance(TimeSpan.FromMinutes(12));

        await AssertRefusedAsync(RetryError.SelfApproval, payout, () => ApproveRetryAsync(retry.Id, Admin.Id));

        Assert.Null((await ApproveRetryAsync(retry.Id)).Error);
        Assert.Equal(RetryError.RetryNotOpen, (await ApproveRetryAsync(retry.Id)).Error);
    }

    [Fact]
    public async Task One_Open_Request_Per_Row_And_A_Withdrawn_One_Makes_Room()
    {
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.TRON);
        var first = (await ProposeAsync(payout.Id)).Value!;
        await AssertRefusedAsync(RetryError.RetryAlreadyProposed, payout,
            () => ProposeAsync(payout.Id, SecondAdmin.Id), audited: false);

        await using (var ctx = CreateContext())
        {
            Assert.Equal(RetryError.Validation,
                (await Tool(ctx).RejectAsync(Admin.Id, first.Id, " ", null, CancellationToken.None)).Error);
            var rejected = await Tool(ctx).RejectAsync(Admin.Id, first.Id, "Kontrat hâlâ duruyor.", null, CancellationToken.None);
            Assert.Equal(OutboundRowRetryStatus.REJECTED, rejected.Value!.Status);
        }
        Assert.Single(await AuditValuesAsync(AuditAction.OUTBOUND_ROW_RETRY_REJECTED));
        Assert.Equal(RetryError.RetryNotOpen, (await ApproveRetryAsync(first.Id)).Error);
        Assert.Null((await ProposeAsync(payout.Id)).Error);
        Assert.Equal(BlockchainTransactionStatus.FAILED, (await ReloadRowAsync(payout.Id)).Status);
    }

    [Fact]
    public async Task A_Reason_Is_Required_And_Unknown_Ids_Are_Not_Found()
    {
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.TRON);
        await using var ctx = CreateContext();
        Assert.Equal(RetryError.Validation,
            (await Tool(ctx).ProposeAsync(Admin.Id, payout.Id, "kısa", null, CancellationToken.None)).Error);
        Assert.Equal(RetryError.RowNotFound, (await ProposeAsync(Guid.NewGuid())).Error);
        Assert.Equal(RetryError.RetryNotFound, (await ApproveRetryAsync(Guid.NewGuid())).Error);
        Assert.Equal(RetryError.RetryNotFound,
            (await Tool(ctx).RejectAsync(Admin.Id, Guid.NewGuid(), "not", null, CancellationToken.None)).Error);
    }

    // =================================================================
    // What the records refuse
    // =================================================================

    [Theory]
    [InlineData(BlockchainTransactionStatus.PENDING)]
    [InlineData(BlockchainTransactionStatus.DETECTED)]
    [InlineData(BlockchainTransactionStatus.CONFIRMED)]
    public async Task Only_A_Failed_Row(BlockchainTransactionStatus status)
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var row = await SeedPayoutAsync(tx, r =>
        {
            r.Status = status;
            if (status == BlockchainTransactionStatus.PENDING) return;
            r.TxHash = Hash(BlockchainNetwork.TRON);
            if (status != BlockchainTransactionStatus.CONFIRMED) return;
            r.ConfirmedAt = Start.UtcDateTime;
            r.ConfirmationCount = 20;
        });
        await AssertRefusedAsync(RetryError.RowNotFailed, row, () => ProposeAsync(row.Id));
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON, true)]
    [InlineData(BlockchainNetwork.TRON, false)]
    [InlineData(BlockchainNetwork.ETHEREUM, true)]
    [InlineData(BlockchainNetwork.ETHEREUM, false)]
    public async Task A_Row_Whose_Outcome_Is_Unknown_Is_Refused(BlockchainNetwork network, bool stamped)
    {
        var row = await SeedFailedAsync(network, BlockchainTransactionType.SELLER_PAYOUT, r =>
        {
            if (stamped) r.DispatchStartedAt = Start.UtcDateTime;
            else r.ErrorMessage = "POST_RESTORE_DUPLICATE: zincirde gönderildi";
        });
        Clock.Advance(TimeSpan.FromHours(3));
        await AssertRefusedAsync(RetryError.RowMayHaveLeft, row, () => ProposeAsync(row.Id));
    }

    [Fact]
    public async Task A_Payout_Closed_For_A_Refund_Is_Refused_And_Not_Listed()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedPayoutAsync(tx);
        var dispute = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);

        await AssertRefusedAsync(RetryError.PayoutSuperseded, payout, () => ProposeAsync(payout.Id));
        await using var ctx = CreateContext();
        Assert.Empty(await Tool(ctx).ListCandidatesAsync(null, CancellationToken.None));
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task Payout_And_Refund_Rule_Each_Other_Out(BlockchainNetwork network)
    {
        // The payout reverted, then the transaction went the refund way.
        var (tx, payout) = await SeedRevertedPayoutAsync(network);
        var dispute = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await AssertRefusedAsync(RetryError.RefundStarted, payout, () => ProposeAsync(payout.Id));

        // The other way round: a failed refund next to a payout that may have left.
        var other = await SeedDeliveredAsync(network, TransactionStatus.CANCELLED_ADMIN);
        await SeedPayoutAsync(other, r => r.DispatchStartedAt = Start.UtcDateTime);
        var refund = await SeedRefundAsync(other, FailRow(network));
        await AssertRefusedAsync(RetryError.PayoutMayHaveLeft, refund, () => ProposeAsync(refund.Id));
    }

    [Fact]
    public async Task An_Inbound_Row_And_A_Row_With_A_Live_Closure_Are_Refused()
    {
        var (tx, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.TRON);
        var payment = (await FindRowAsync(tx, BlockchainTransactionType.BUYER_PAYMENT))!;
        await AssertRefusedAsync(RetryError.RowNotOutbound, payment, () => ProposeAsync(payment.Id));

        await using (var ctx = CreateContext())
        {
            ctx.Set<OutboundRowClosure>().Add(new OutboundRowClosure
            {
                Id = Guid.NewGuid(),
                BlockchainTransactionId = payout.Id,
                Network = BlockchainNetwork.TRON,
                TxHash = Hash(BlockchainNetwork.TRON),
                Reason = "T179 test closure",
                ProposedByAdminId = Admin.Id,
                CreatedAt = Start.UtcDateTime,
                UpdatedAt = Start.UtcDateTime,
            });
            await ctx.SaveChangesAsync();
        }
        await AssertRefusedAsync(RetryError.ClosureAlreadyProposed, payout, () => ProposeAsync(payout.Id));
    }

    [Fact]
    public async Task A_Row_Whose_Token_Or_Sender_Is_Unknown_Is_Refused()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN);
        var row = await SeedRefundAsync(tx, r =>
        {
            FailRow(BlockchainNetwork.TRON)(r);
            r.Type = BlockchainTransactionType.WRONG_TOKEN_REFUND;
            r.ActualTokenAddress = SellerWallet; // not a stablecoin contract
        });
        await AssertRefusedAsync(RetryError.RowTransferUnresolved, row, () => ProposeAsync(row.Id));

        // The row does not name its sender and no payment says which deposit it was.
        var other = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN);
        var orphan = await SeedRefundAsync(other, r =>
        {
            FailRow(BlockchainNetwork.TRON)(r);
            r.Type = BlockchainTransactionType.EXCESS_REFUND;
            r.FromAddress = "";
        });
        await using (var ctx = CreateContext())
        {
            await ctx.Set<BlockchainTransaction>()
                .Where(b => b.TransactionId == other.Id && b.Type == BlockchainTransactionType.BUYER_PAYMENT)
                .ExecuteDeleteAsync();
        }
        await AssertRefusedAsync(RetryError.RowTransferUnresolved, orphan, () => ProposeAsync(orphan.Id));
    }

    /// <summary>The evidence for an assumed sender is always clean: the other wallet may have paid.</summary>
    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Payout_Without_A_Sender_Is_Refused_Once_The_Network_Had_Another_Hot_Wallet(
        BlockchainNetwork network)
    {
        var row = await SeedFailedAsync(network, BlockchainTransactionType.SELLER_PAYOUT);
        Clock.Advance(TimeSpan.FromMinutes(20));
        var older = await SeedDeliveredAsync(network);
        var sweep = (await FindRowAsync(older, BlockchainTransactionType.SWEEP))!;
        await PatchAsync(sweep, b => b.ToAddress = network == BlockchainNetwork.TRON ? TronBuyer : EvmBuyer);
        await AssertRefusedAsync(RetryError.RowTransferUnresolved, row, () => ProposeAsync(row.Id));

        // Recorded on the row, it is no longer a guess.
        await PatchAsync(row, b => b.FromAddress = HotWallet(network));
        Assert.Null((await ProposeAsync(row.Id)).Error);
    }

    /// <summary>A restored row repeats an older payment, so the search begins with the transaction (05 §12.10).</summary>
    [Theory]
    [InlineData("SETTLED_NOT_SENT: DEPLOY_RUNBOOK R. Was: POST_RESTORE_DUPLICATE: inceleniyor", true)]
    [InlineData("INVALID_REQUEST: refused", false)]
    public async Task A_Row_Written_Again_By_A_Restore_Is_Searched_From_The_Start_Of_Its_Transaction(
        string note, bool restored)
    {
        var row = await SeedFailedAsync(
            BlockchainNetwork.TRON, BlockchainTransactionType.SELLER_PAYOUT, r => r.ErrorMessage = note);
        var opened = row.CreatedAt.AddDays(-3);
        await ReadAsync(c => c.Set<Transaction>().Where(t => t.Id == row.TransactionId)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.CreatedAt, opened)));
        Chain.Put(BlockchainNetwork.TRON, TronHot, row.ToAddress, row.Amount, at: row.CreatedAt.AddHours(-5));
        Clock.Advance(TimeSpan.FromMinutes(20));

        if (restored) await AssertRefusedAsync(RetryError.UnmatchedTransferFound, row, () => ProposeAsync(row.Id));
        else Assert.Null((await ProposeAsync(row.Id)).Error);
        Assert.Equal((restored ? opened : row.CreatedAt).AddHours(-1), Assert.Single(Chain.Searches).Since);
    }

    [Fact]
    public async Task A_Sweep_Is_Refused_Once_Its_Deposit_Pays_The_Refund()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var sweep = await FailSweepAsync(tx);
        var dispute = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await AssertRefusedAsync(RetryError.RowNoLongerDue, sweep, () => ProposeAsync(sweep.Id));
    }

    [Theory]
    [InlineData(null, false)]                                              // still on the deposit
    [InlineData(BlockchainTransactionStatus.PENDING, true)]                // another one is on its way
    [InlineData(BlockchainTransactionStatus.CONFIRMED, true)]              // another one brought it
    public async Task Withheld_Fees_Are_Collected_Once(BlockchainTransactionStatus? other, bool refused)
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var deposit = await ReadAsync(c => c.Set<PaymentAddress>().SingleAsync(p => p.TransactionId == tx.Id));
        await SeedRefundAsync(tx, r =>
        {
            r.Type = BlockchainTransactionType.EXCESS_REFUND;
            r.FromAddress = deposit.Address;
            r.TxHash = Hash(BlockchainNetwork.TRON);
            r.Status = BlockchainTransactionStatus.CONFIRMED;
            r.ConfirmedAt = Start.UtcDateTime;
            r.ConfirmationCount = 20;
        });
        void Collection(BlockchainTransaction r)
        {
            r.Type = BlockchainTransactionType.REFUND_FEE_SWEEP;
            r.PaymentAddressId = deposit.Id;
            r.FromAddress = deposit.Address;
            r.ToAddress = TronHot;
            r.Amount = 0.5m;
            r.RefundFeeRecovered = 0.5m;
            r.GasFee = null;
        }
        var row = await SeedRefundAsync(tx, r => { Collection(r); r.Status = BlockchainTransactionStatus.FAILED; });
        if (other is { } status)
        {
            await SeedRefundAsync(tx, r =>
            {
                Collection(r);
                r.Status = status;
                if (status != BlockchainTransactionStatus.CONFIRMED) return;
                r.TxHash = Hash(BlockchainNetwork.TRON);
                r.ConfirmedAt = Start.UtcDateTime;
                r.ConfirmationCount = 20;
            });
        }
        Clock.Advance(TimeSpan.FromMinutes(20));

        if (refused) await AssertRefusedAsync(RetryError.RowNoLongerDue, row, () => ProposeAsync(row.Id));
        else Assert.Null((await ProposeAsync(row.Id)).Error);
    }

    // =================================================================
    // What the row's own hash must show
    // =================================================================

    private static readonly (string Answer, RetryError Expected)[] HashAnswers =
    [
        ("status:Confirmed", RetryError.HashSucceeded),
        ("status:Pending", RetryError.HashNotFinal),
        ("status:Rejected", RetryError.HashNotFound),
        ("status:Unverified", RetryError.HashNotReverted),
        ("status:Unavailable", RetryError.ChainUnavailable),
        ("result:UNKNOWN", RetryError.HashNotReverted),
        ("result:NO_TRANSFER_LOG", RetryError.HashNotReverted),
        ("result:", RetryError.HashNotReverted),
        ("otherHash", RetryError.HashNotReverted),
        ("verify:Match", RetryError.HashSucceeded),
        ("verify:NoMatchingTransfer", RetryError.HashNotReverted),
        ("verify:NotFound", RetryError.HashNotFound),
        ("verify:Unavailable", RetryError.ChainUnavailable),
        ("verify:NotSupported", RetryError.ChainUnavailable),
    ];

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task Anything_But_A_Final_Revert_Refuses_At_The_Request_And_At_The_Approval(BlockchainNetwork network)
    {
        var (_, waiting) = await SeedRevertedPayoutAsync(network);
        var (_, fresh) = await SeedRevertedPayoutAsync(network);
        var retry = (await ProposeAsync(waiting.Id)).Value!;
        Clock.Advance(TimeSpan.FromMinutes(12));
        foreach (var (answer, expected) in HashAnswers)
        {
            Answer(network, answer);
            var audited = expected != RetryError.ChainUnavailable;
            await AssertRefusedAsync(expected, waiting, () => ApproveRetryAsync(retry.Id), audited, answer);
            await AssertRefusedAsync(expected, fresh, () => ProposeAsync(fresh.Id), audited, answer);
        }
        // The same two rows pass once the chain says it clearly.
        (Chain.StatusOverride, Chain.VerifyOverride) = (null, null);
        Assert.Null((await ApproveRetryAsync(retry.Id)).Error);
        Assert.Null((await ProposeAsync(fresh.Id)).Error);
    }

    private void Answer(BlockchainNetwork network, string answer)
    {
        (Chain.StatusOverride, Chain.VerifyOverride) = (null, null);
        var (kind, value) = (answer.Split(':')[0], answer.Split(':').ElementAtOrDefault(1));
        Chain.StatusOverride = kind switch
        {
            "status" => _ => new TransferStatusResult(Enum.Parse<TransferStatusOutcome>(value!), 100, 25, "REVERT", null),
            "result" => _ => new TransferStatusResult(
                TransferStatusOutcome.Failed, 100, 25, value!.Length == 0 ? null : value, null),
            "otherHash" => _ => new TransferStatusResult(
                TransferStatusOutcome.Failed, 100, 25, "REVERT", null, TxHash: Hash(network)),
            _ => null,
        };
        if (kind == "verify") Chain.VerifyOverride = Enum.Parse<TransferVerifyOutcome>(value!);
    }

    // =================================================================
    // TRON: the attempt nobody wrote down
    // =================================================================

    public static TheoryData<BlockchainTransactionType, bool> TronRows() => new()
    {
        { BlockchainTransactionType.SELLER_PAYOUT, true },
        { BlockchainTransactionType.SELLER_PAYOUT, false },
        { BlockchainTransactionType.BUYER_REFUND, true },
        { BlockchainTransactionType.EXCESS_REFUND, false },
        { BlockchainTransactionType.WRONG_TOKEN_REFUND, false },
        { BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, true },
        { BlockchainTransactionType.LATE_PAYMENT_REFUND, false },
        { BlockchainTransactionType.SWEEP, false },
    };

    /// <summary>
    /// The first attempt left, its answer was lost; the second reverted and its
    /// hash is on the row. The records alone would call this row unsent.
    /// </summary>
    [Theory]
    [MemberData(nameof(TronRows))]
    public async Task A_Tron_Row_Whose_Earlier_Attempt_Left_Is_Refused(BlockchainTransactionType type, bool withHash)
    {
        var row = await SeedFailedAsync(BlockchainNetwork.TRON, type, withHash ? FailRow(BlockchainNetwork.TRON) : null);
        if (withHash)
        {
            await PutRevertedAsync(row);
            // The stamp is the second attempt's; the first one left before it.
            await PatchAsync(row, b => b.DispatchStartedAt = b.CreatedAt.AddMinutes(5));
            row = await ReloadRowAsync(row.Id);
        }
        var from = await SenderAsync(row);
        var token = type == BlockchainTransactionType.WRONG_TOKEN_REFUND ? StablecoinType.USDC : StablecoinType.USDT;
        // The row's own token says USDT for a wrong-token refund: the search must not follow it.
        Assert.Equal(StablecoinType.USDT, row.Token);
        Clock.Advance(TimeSpan.FromMinutes(20));
        var candidates = await ReadAsync(c => Tool(c).ListCandidatesAsync(BlockchainNetwork.TRON, CancellationToken.None));
        Assert.Null(Assert.Single(candidates).BlockedBy); // the records see nothing wrong

        var lost = Chain.Put(BlockchainNetwork.TRON, from, row.ToAddress, row.Amount, token, at: row.CreatedAt.AddSeconds(30));

        await AssertRefusedAsync(RetryError.UnmatchedTransferFound, row, () => ProposeAsync(row.Id));
        var search = Chain.Searches[^1];
        Assert.Equal((token, from, row.ToAddress, row.Amount), (search.Token, search.From, search.To, search.Amount));
        Assert.True(search.Since <= row.CreatedAt.AddMinutes(-30)); // room for a clock that is off
        Assert.Contains(lost.Hash, (await AuditValuesAsync(AuditAction.OUTBOUND_ROW_RETRY_REFUSED))[^1]
            .GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("row:CONFIRMED", true)]
    [InlineData("row:DETECTED", true)]
    [InlineData("row:FAILED", false)]
    [InlineData("cold", true)]
    public async Task A_Transfer_Another_Record_Owns_Does_Not_Count(string owner, bool accepted)
    {
        var (tx, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.TRON);
        var twin = Chain.Put(BlockchainNetwork.TRON, TronHot, payout.ToAddress, payout.Amount);
        if (owner == "cold")
        {
            await using var ctx = CreateContext();
            ctx.Set<ColdWalletTransfer>().Add(new ColdWalletTransfer
            {
                Network = BlockchainNetwork.TRON,
                Amount = payout.Amount,
                Token = StablecoinType.USDT,
                FromAddress = TronHot,
                ToAddress = payout.ToAddress,
                TxHash = twin.Hash,
                InitiatedByAdminId = Admin.Id,
                CreatedAt = Start.UtcDateTime,
            });
            await ctx.SaveChangesAsync();
        }
        else
        {
            var other = await SeedDeliveredAsync(BlockchainNetwork.TRON);
            await SeedPayoutAsync(other, r =>
            {
                r.Status = Enum.Parse<BlockchainTransactionStatus>(owner.Split(':')[1]);
                r.TxHash = twin.Hash;
                if (r.Status != BlockchainTransactionStatus.CONFIRMED) return;
                r.ConfirmedAt = Start.UtcDateTime;
                r.ConfirmationCount = 20;
            });
        }

        if (accepted) Assert.Null((await ProposeAsync(payout.Id)).Error);
        else await AssertRefusedAsync(RetryError.UnmatchedTransferFound, payout, () => ProposeAsync(payout.Id));
    }

    [Fact]
    public async Task Without_A_Complete_And_Late_Enough_Search_Tron_Is_Refused()
    {
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.TRON);
        Chain.SearchUnavailable = true;
        await AssertRefusedAsync(RetryError.ChainUnavailable, payout, () => ProposeAsync(payout.Id), audited: false);
        Chain.SearchUnavailable = false;

        // The chain is final only up to 9 minutes after the attempt.
        Chain.CompleteUntil = payout.DispatchStartedAt!.Value.AddMinutes(9);
        await AssertRefusedAsync(RetryError.EvidenceTooEarly, payout, () => ProposeAsync(payout.Id));
        Chain.CompleteUntil = null;

        // The approval counts from the request, whatever the stamps say.
        var retry = (await ProposeAsync(payout.Id)).Value!;
        Clock.Advance(TimeSpan.FromMinutes(10));
        await AssertRefusedAsync(RetryError.EvidenceTooEarly, payout, () => ApproveRetryAsync(retry.Id));
        Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null((await ApproveRetryAsync(retry.Id)).Error);
    }

    [Fact]
    public async Task A_Transfer_That_Turns_Up_Between_Request_And_Approval_Refuses_The_Approval()
    {
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.TRON);
        var retry = (await ProposeAsync(payout.Id)).Value!;
        Clock.Advance(TimeSpan.FromMinutes(12));
        Chain.Put(BlockchainNetwork.TRON, TronHot, payout.ToAddress, payout.Amount);
        await AssertRefusedAsync(RetryError.UnmatchedTransferFound, payout, () => ApproveRetryAsync(retry.Id));
    }

    // =================================================================
    // Ethereum: what the signing journal must show
    // =================================================================

    public static TheoryData<string, bool, RetryError?> Journals() => new()
    {
        // record | row has a hash | expected
        { "own", true, null },
        // The hash itself is final and reverted, but an earlier or later
        // signature of the same row may be what the journal lost.
        { "own-incomplete:latest", true, RetryError.SignerRecordConflict },
        { "own-incomplete:pending", true, RetryError.SignerRecordConflict },
        { "own-incomplete:missing", true, RetryError.SignerRecordConflict },
        { "none", true, RetryError.SignerRecordConflict },
        { "none-incomplete:missing", true, RetryError.SignerRecordConflict },
        { "none", false, null },
        { "none-incomplete:latest", false, RetryError.SignerRecordConflict },
        { "none-incomplete:pending", false, RetryError.SignerRecordConflict },
        { "none-incomplete:missing", false, RetryError.SignerRecordConflict },
        { "other-hash", true, RetryError.SignerRecordConflict },
        { "other-hash", false, RetryError.SignerRecordConflict },
        { "nonce-conflict", true, RetryError.SignerRecordConflict },
        { "not-reverted", true, RetryError.SignerRecordConflict },
        { "unavailable", true, RetryError.ChainUnavailable },
        { "unavailable", false, RetryError.ChainUnavailable },
    };

    [Theory]
    [MemberData(nameof(Journals))]
    public async Task The_Ethereum_Journal_Must_Agree(string journal, bool rowHasHash, RetryError? expected)
    {
        BlockchainTransaction row;
        if (rowHasHash) (_, row) = await SeedRevertedPayoutAsync(BlockchainNetwork.ETHEREUM);
        else row = await SeedFailedAsync(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.SELLER_PAYOUT);
        var own = row.TxHash ?? Hash(BlockchainNetwork.ETHEREUM);
        Chain.JournalUnavailable = journal == "unavailable";
        Chain.JournalOverride = journal switch
        {
            "none" => new SigningRecordResult(null, 5, 5, 5, 0),
            "own" => new SigningRecordResult(new SigningRecord([own], false, true), 5, 5, 5, 0),
            "own-incomplete:latest" => new SigningRecordResult(new SigningRecord([own], false, true), 5, 6, 5, 0),
            "own-incomplete:pending" => new SigningRecordResult(new SigningRecord([own], false, true), 5, 5, 6, 0),
            "own-incomplete:missing" => new SigningRecordResult(new SigningRecord([own], false, true), 5, 5, 5, 1),
            "none-incomplete:latest" => new SigningRecordResult(null, 5, 6, 5, 0),
            "none-incomplete:pending" => new SigningRecordResult(null, 5, 5, 6, 0),
            "none-incomplete:missing" => new SigningRecordResult(null, 5, 5, 5, 1),
            "other-hash" => new SigningRecordResult(
                new SigningRecord([Hash(BlockchainNetwork.ETHEREUM)], false, true), 5, 5, 5, 0),
            "nonce-conflict" => new SigningRecordResult(new SigningRecord([own], true, true), 5, 5, 5, 0),
            "not-reverted" => new SigningRecordResult(new SigningRecord([own], false, false), 5, 5, 5, 0),
            _ => null,
        };

        if (expected is null) Assert.Null((await ProposeAsync(row.Id)).Error);
        else
        {
            await AssertRefusedAsync(expected.Value, row, () => ProposeAsync(row.Id),
                audited: expected != RetryError.ChainUnavailable);
        }
        Assert.Empty(Chain.Searches); // no TRON search on Ethereum
    }

    // =================================================================
    // Between the request and the approval
    // =================================================================

    [Fact]
    public async Task A_Row_That_Changed_Since_The_Request_Is_Not_Opened()
    {
        foreach (var what in new[] { "error", "hash", "stamp", "retries", "amount", "recipient", "status" })
        {
            var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.ETHEREUM);
            var retry = (await ProposeAsync(payout.Id)).Value!;
            await PatchAsync(payout, b => Change(b, what));
            var changed = await ReloadRowAsync(payout.Id);
            await AssertRefusedAsync(RetryError.RowChanged, changed, () => ApproveRetryAsync(retry.Id), label: what);
        }

        static void Change(BlockchainTransaction b, string what)
        {
            switch (what)
            {
                case "error": b.ErrorMessage = "başka bir not"; break;
                case "hash": b.TxHash = Hash(BlockchainNetwork.ETHEREUM); break;
                case "stamp": b.DispatchStartedAt = Start.UtcDateTime.AddSeconds(1); break;
                case "retries": b.RetryCount = 3; break;
                case "amount": b.Amount = 49m; break;
                case "recipient": b.ToAddress = EvmBuyer; break;
                default: b.Status = BlockchainTransactionStatus.PENDING; break;
            }
        }
    }

    [Fact]
    public async Task The_Approval_Reads_The_Records_Again()
    {
        var (tx, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.ETHEREUM);
        var retry = (await ProposeAsync(payout.Id)).Value!;
        var dispute = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await AssertRefusedAsync(RetryError.RefundStarted, payout, () => ApproveRetryAsync(retry.Id));
    }

    // =================================================================
    // An open row is an ordinary row: T172t, T177, the approval, the limit
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task A_Reopened_Payout_Waits_For_A_Hold_A_Dispute_And_The_Sanctions_List(BlockchainNetwork network)
    {
        var (tx, payout) = await SeedRevertedPayoutAsync(network);
        Assert.Equal(ApplyHoldOk, (await HoldAsync(tx)).Status.ToString());
        await ReopenAsync(payout.Id); // the tool does not mind; the dispatcher does
        var requests = Chain.Requests.Count;

        await DispatchAsync();
        await ReleaseHoldAsync(tx);
        await InsertListingAsync(network, payout.ToAddress);
        await DispatchAsync();
        Assert.Equal(requests, Chain.Requests.Count);

        await ReadAsync(c => c.Set<Skinora.Platform.Domain.Entities.SanctionedAddress>()
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.IsActive, false)));
        var dispute = await OpenDisputeAsync(tx);
        await DispatchAsync();
        Assert.Equal(requests, Chain.Requests.Count);
        Assert.Equal(BlockchainTransactionStatus.PENDING, (await ReloadRowAsync(payout.Id)).Status);

        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(dispute, DisputeResolutionOutcome.SELLER_FAVOR)).Status);
        await DispatchAsync();
        Assert.Single(Chain.Succeeded);
    }

    private const string ApplyHoldOk = "Applied";

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task A_Reopened_Payout_Of_A_Transaction_That_Turns_To_Refund_Is_Closed_And_Only_The_Refund_Leaves(
        BlockchainNetwork network)
    {
        var (tx, payout) = await SeedRevertedPayoutAsync(network);
        await ReopenAsync(payout.Id);
        var dispute = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await RunRefundConsumerAsync(tx);
        await DispatchAsync();
        await DispatchAsync();

        var only = Assert.Single(Chain.Succeeded);
        Assert.Equal(tx.BuyerRefundAddress, only.To, ignoreCase: true);
        await AssertRefusedAsync(RetryError.PayoutSuperseded, payout, () => ProposeAsync(payout.Id));
    }

    [Fact]
    public async Task A_Reopened_Payout_Needs_The_Send_Approval_Again()
    {
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.TRON);
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "false");
        await PatchAsync(payout, b =>
        {
            b.ApprovedAt = Start.UtcDateTime;
            b.ApprovedByAdminId = Admin.Id;
        });
        await ReopenAsync(payout.Id);

        await DispatchAsync();
        Assert.Empty(Chain.Succeeded);
        Assert.Null((await ApproveAsync(payout.Id)).Error);
        await DispatchAsync();
        Assert.Single(Chain.Succeeded);
    }

    [Fact]
    public async Task A_Reopened_Deposit_Refund_Is_Weighed_Against_The_Daily_Limit_Again()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        // T220 — the limit weighs refunds that leave the deposit: this one was never swept.
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN, swept: false);
        var refund = await SeedRefundAsync(tx);
        await SendAndRevertAsync();
        Assert.NotNull((await ReloadRowAsync(refund.Id)).DepositRefundCountedAt);
        Clock.Advance(TimeSpan.FromMinutes(20));
        // Meanwhile other refunds used the limit (100): 60 + 50.5 does not fit.
        var other = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN);
        await SeedRefundAsync(other, r =>
        {
            r.Amount = 60m;
            r.TxHash = Hash(BlockchainNetwork.TRON);
            r.Status = BlockchainTransactionStatus.CONFIRMED;
            r.ConfirmedAt = Clock.GetUtcNow().UtcDateTime;
            r.ConfirmationCount = 20;
            r.DepositRefundCountedAt = Clock.GetUtcNow().UtcDateTime;
        });

        await ReopenAsync(refund.Id);
        Assert.Null((await ReloadRowAsync(refund.Id)).DepositRefundCountedAt);
        await DispatchAsync();

        Assert.Empty(Chain.Succeeded);
        Assert.NotNull((await ReloadRowAsync(refund.Id)).DepositRefundLimitHeldAt);
    }

    /// <summary>Bulgu 6: the release (AD42) was for the attempt that reverted; it does not carry the next one past the limit.</summary>
    [Fact]
    public async Task A_Reopened_Deposit_Refund_Needs_A_New_Release_Past_The_Daily_Limit()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        // T220 — the limit weighs refunds that leave the deposit: this one was never swept.
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN, swept: false);
        var refund = await SeedRefundAsync(tx, r =>
        {
            r.Amount = 120m; // above the limit (100) by itself
            r.DepositRefundLimitHeldAt = Start.UtcDateTime;
            r.DepositRefundLimitReleasedAt = Start.UtcDateTime;
            r.DepositRefundLimitReleasedByAdminId = Admin.Id;
        });
        await SendAndRevertAsync();
        Assert.NotNull((await ReloadRowAsync(refund.Id)).TxHash); // the release did let the first attempt out
        Clock.Advance(TimeSpan.FromMinutes(20));

        await ReopenAsync(refund.Id);
        var open = await ReloadRowAsync(refund.Id);
        Assert.Null(open.DepositRefundLimitReleasedAt);
        Assert.Null(open.DepositRefundLimitReleasedByAdminId);
        await DispatchAsync();

        Assert.Empty(Chain.Succeeded);
        Assert.NotNull((await ReloadRowAsync(refund.Id)).DepositRefundLimitHeldAt);
    }

    // =================================================================
    // Lists
    // =================================================================

    [Fact]
    public async Task The_Lists_Name_The_Obstacle_And_Carry_The_Evidence()
    {
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.TRON);
        var stuck = await SeedFailedAsync(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.SELLER_PAYOUT,
            r => r.DispatchStartedAt = Start.UtcDateTime);
        await ProposeAsync(payout.Id);

        await using var ctx = CreateContext();
        var candidates = await Tool(ctx).ListCandidatesAsync(null, CancellationToken.None);
        Assert.Equal(2, candidates.Count);
        var ready = candidates.Single(c => c.BlockchainTransactionId == payout.Id);
        Assert.True(ready.HasOpenRetry);
        Assert.Null(ready.BlockedBy);
        var blocked = candidates.Single(c => c.BlockchainTransactionId == stuck.Id);
        Assert.False(blocked.HasOpenRetry);
        Assert.Equal("ROW_MAY_HAVE_LEFT", blocked.BlockedBy);
        Assert.Equal(stuck.Id,
            Assert.Single(await Tool(ctx).ListCandidatesAsync(BlockchainNetwork.ETHEREUM, CancellationToken.None))
                .BlockchainTransactionId);

        var retry = Assert.Single(await Tool(ctx).ListAsync(
            OutboundRowRetryStatus.PROPOSED, BlockchainNetwork.TRON, CancellationToken.None));
        Assert.Equal(payout.Id, retry.BlockchainTransactionId);
        Assert.Equal(0, retry.ProposalEvidence.GetProperty("search").GetProperty("ownedTransfers").GetInt32());
        Assert.Null(retry.DecisionEvidence);
        Assert.Empty(await Tool(ctx).ListAsync(OutboundRowRetryStatus.APPROVED, null, CancellationToken.None));
    }

    // ---------------------------------------------------------------- seeds

    private Task PatchAsync(BlockchainTransaction row, Action<BlockchainTransaction> set) => ReadAsync(async c =>
    {
        set(await c.Set<BlockchainTransaction>().SingleAsync(b => b.Id == row.Id));
        return await c.SaveChangesAsync();
    });

    private static Action<BlockchainTransaction> FailRow(BlockchainNetwork network) => r =>
    {
        r.Status = BlockchainTransactionStatus.FAILED;
        r.TxHash = Hash(network);
        r.ErrorMessage = "TRANSFER_REVERTED";
    };

    /// <summary>A FAILED row no attempt stamp speaks for (a refused send, a sweep, or a row from before T172t).</summary>
    private async Task<BlockchainTransaction> SeedFailedAsync(
        BlockchainNetwork network, BlockchainTransactionType type, Action<BlockchainTransaction>? customise = null)
    {
        void Set(BlockchainTransaction r)
        {
            r.Status = BlockchainTransactionStatus.FAILED;
            r.ErrorMessage = "INVALID_REQUEST: refused";
            customise?.Invoke(r);
        }
        if (type == BlockchainTransactionType.SWEEP)
        {
            var swept = await SeedDeliveredAsync(network);
            var sweep = await FailSweepAsync(swept);
            return sweep;
        }
        var tx = await SeedDeliveredAsync(network, type == BlockchainTransactionType.BUYER_REFUND
            ? TransactionStatus.CANCELLED_ADMIN
            : TransactionStatus.ITEM_DELIVERED);
        return await SeedRowAsync(tx, type, Set);
    }

    private async Task<BlockchainTransaction> FailSweepAsync(Transaction tx)
    {
        var sweep = (await FindRowAsync(tx, BlockchainTransactionType.SWEEP))!;
        await PatchAsync(sweep, b =>
        {
            b.Status = BlockchainTransactionStatus.FAILED;
            b.TxHash = null;
            b.ConfirmedAt = null;
            b.ConfirmationCount = 0;
            b.ErrorMessage = "TRANSPORT_FAILURE";
        });
        return await ReloadRowAsync(sweep.Id);
    }

    /// <summary>Puts the row's own hash on the chain as a reverted transaction.</summary>
    private Task PutRevertedAsync(BlockchainTransaction row)
    {
        Chain.StatusOverride = hash => hash == row.TxHash
            ? new TransferStatusResult(TransferStatusOutcome.Failed, 100, 25, "REVERT", null)
            : null;
        Chain.VerifyOverride = TransferVerifyOutcome.Reverted;
        return Task.CompletedTask;
    }

    private async Task<string> SenderAsync(BlockchainTransaction row) =>
        row.Type == BlockchainTransactionType.SELLER_PAYOUT
            ? TronHot
            : (await ReadAsync(c => c.Set<PaymentAddress>().SingleAsync(p => p.TransactionId == row.TransactionId))).Address;
}
