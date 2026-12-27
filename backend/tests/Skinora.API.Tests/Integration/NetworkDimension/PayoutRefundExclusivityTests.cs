using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Moq;
using Skinora.API.Outbox;
using Skinora.API.Services;
using Skinora.API.Services.OutboundApprovals;
using Skinora.Disputes.Application.Admin;
using Skinora.Disputes.Application.Disputes;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Xunit.Abstractions;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T172t (⚠ PARA) — an unsent payout stops for a dispute, a hold and a refund;
/// a refund stops for a payout that left or may have left
/// (<see cref="PayoutRefundExclusivity"/>). Real services on the migrated SQL
/// Server schema, on both networks.
/// </summary>
/// <remarks>
/// The first two tests are the reproduction (commit 524b2c08) with the
/// expectation turned round: on the unchanged code the payout left with the
/// dispute open, and the payout and the refund were both sent.
/// </remarks>
public sealed class PayoutRefundExclusivityTests(ITestOutputHelper output) : PayoutRefundScenario
{
    private const string Superseded = PayoutRefundExclusivity.SupersededPayoutCode;

    // =================================================================
    // The reproduction, turned round
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task A_Dispute_Stops_The_Waiting_Payout_And_Only_The_Refund_Leaves(BlockchainNetwork network)
    {
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);
        await DispatchAsync();
        var disputeId = await OpenDisputeAsync(tx);

        var approval = await ApproveAsync(payout.Id);
        Assert.Equal(ApprovalError.TransactionBlocked, approval.Error);
        await DispatchAsync();
        Assert.Empty(Chain.Sent);

        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await RunRefundConsumerAsync(tx);
        var refund = await FindRowAsync(tx, BlockchainTransactionType.BUYER_REFUND);
        Assert.Null((await ApproveAsync(refund!.Id)).Error);
        await DispatchAsync();
        await DispatchAsync();

        Assert.Equal(refund.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task An_Already_Approved_Payout_Is_Closed_By_The_Buyer_Ruling_And_Audited(BlockchainNetwork network)
    {
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);
        Assert.Null((await ApproveAsync(payout.Id)).Error); // onay itirazdan önce verilmiş
        var disputeId = await OpenDisputeAsync(tx);

        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).Status);

        // Closed in the ruling's own commit, before any dispatcher run.
        var closed = await ReloadRowAsync(payout.Id);
        Assert.Equal(BlockchainTransactionStatus.FAILED, closed.Status);
        Assert.StartsWith(Superseded, closed.ErrorMessage);
        Assert.Null(closed.TxHash);
        await using (var ctx = CreateContext())
        {
            var audit = await ctx.Set<AuditLog>().AsNoTracking()
                .SingleAsync(a => a.Action == AuditAction.SELLER_PAYOUT_CLOSED_FOR_REFUND);
            Assert.Equal(Admin.Id, audit.ActorId);
            Assert.Equal(ActorType.ADMIN, audit.ActorType);
            Assert.Equal(payout.Id.ToString("D"), audit.EntityId);
            Assert.Contains($"\"network\":\"{network}\"", audit.NewValue);
            Assert.Contains("\"amount\":\"49.5\"", audit.NewValue);
        }

        await RunRefundConsumerAsync(tx);
        var refund = await FindRowAsync(tx, BlockchainTransactionType.BUYER_REFUND);
        Assert.Null((await ApproveAsync(refund!.Id)).Error);
        await DispatchAsync();
        Assert.Equal(refund.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
        Assert.Equal(1, await CountAuditAsync(AuditAction.SELLER_PAYOUT_CLOSED_FOR_REFUND));
    }

    // =================================================================
    // Waiting: nothing spent, resumes by itself
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM, true)]
    [InlineData(BlockchainNetwork.TRON, true)]
    [InlineData(BlockchainNetwork.ETHEREUM, false)]
    [InlineData(BlockchainNetwork.TRON, false)]
    public async Task An_Approved_Payout_Waits_For_The_Dispute_And_Leaves_By_Itself_After_A_Seller_Ruling(
        BlockchainNetwork network, bool approvalGate)
    {
        // Both ways a payout may leave: admin approval, or the gate open.
        if (!approvalGate) await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);
        if (approvalGate) Assert.Null((await ApproveAsync(payout.Id)).Error);
        var disputeId = await OpenDisputeAsync(tx);

        await DispatchAsync();
        await DispatchAsync();
        Assert.Empty(Chain.Sent);
        await AssertUntouchedAsync(payout);

        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.SELLER_FAVOR)).Status);
        await DispatchAsync();
        Assert.Equal(payout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task An_Approved_Payout_Waits_For_The_Hold_And_Leaves_By_Itself_After_The_Release(BlockchainNetwork network)
    {
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);
        Assert.Null((await ApproveAsync(payout.Id)).Error);
        Assert.Equal(ApplyEmergencyHoldStatus.Applied, (await HoldAsync(tx)).Status);

        await DispatchAsync();
        Assert.Empty(Chain.Sent);
        await AssertUntouchedAsync(payout);

        await ReleaseHoldAsync(tx);
        await DispatchAsync();
        Assert.Equal(payout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
    }

    [Fact]
    public async Task Blocked_Payouts_Do_Not_Starve_The_Batch()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        for (var i = 0; i < OutgoingTransferDispatchJob.BatchSize; i++)
        {
            var held = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
            await SeedPayoutAsync(held);
            await SeedEscalatedDisputeAsync(held);
        }
        var free = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedPayoutAsync(free);

        await DispatchAsync();

        Assert.Equal(payout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
    }

    /// <summary>The claim decides on its own, whatever the candidate query let through.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Hold_Or_Dispute_Landing_Mid_Run_Stops_The_Very_Next_Row(bool hold)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var first = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var firstPayout = await SeedPayoutAsync(first);
        var second = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var secondPayout = await SeedPayoutAsync(second);
        Chain.OnBroadcast = async _ =>
        {
            if (hold) await HoldAsync(second);
            else await OpenDisputeAsync(second);
        };

        await DispatchAsync();

        Assert.Equal(firstPayout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
        await AssertUntouchedAsync(secondPayout);
    }

    [Fact]
    public async Task Other_Refund_Types_Of_A_Held_And_Disputed_Transaction_Still_Leave()
    {
        // Unchanged behaviour: an excess refund is not the escrowed total.
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        await SeedEscalatedDisputeAsync(tx);
        await HoldAsync(tx);
        var excess = await SeedRefundAsync(tx, r => r.Type = BlockchainTransactionType.EXCESS_REFUND);

        await DispatchAsync();

        Assert.Equal(excess.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
        Assert.Null((await ReloadRowAsync(excess.Id)).DispatchStartedAt);
    }

    // =================================================================
    // The approval says why (AD40 / AD41)
    // =================================================================

    [Fact]
    public async Task The_Approval_List_And_The_Approval_Name_The_Same_Reason()
    {
        var disputed = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var disputedRow = await SeedPayoutAsync(disputed);
        await SeedEscalatedDisputeAsync(disputed);
        var held = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var heldRow = await SeedPayoutAsync(held);
        await HoldAsync(held);
        var refunded = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM, TransactionStatus.REFUNDED);
        var refundedRow = await SeedPayoutAsync(refunded);
        var paid = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.REFUNDED);
        await SeedPayoutAsync(paid, r => { r.Status = BlockchainTransactionStatus.DETECTED; r.TxHash = Hash(BlockchainNetwork.TRON); });
        var refundRow = await SeedRefundAsync(paid);
        var free = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var freeRow = await SeedPayoutAsync(free);

        var expected = new Dictionary<Guid, OutboundBlockReason?>
        {
            [disputedRow.Id] = OutboundBlockReason.ACTIVE_DISPUTE,
            [heldRow.Id] = OutboundBlockReason.TRANSACTION_ON_HOLD,
            [refundedRow.Id] = OutboundBlockReason.REFUND_STARTED,
            [refundRow.Id] = OutboundBlockReason.PAYOUT_MAY_HAVE_LEFT,
            [freeRow.Id] = null,
        };
        await using (var ctx = CreateContext())
        {
            var queue = await Approvals(ctx).ListPendingAsync(CancellationToken.None);
            Assert.Equal(expected, queue.Rows.ToDictionary(r => r.BlockchainTransactionId, r => r.BlockReason));
        }

        foreach (var (rowId, reason) in expected)
        {
            var result = await ApproveAsync(rowId);
            Assert.Equal(reason, result.BlockReason);
            Assert.Equal(reason is null ? null : ApprovalError.TransactionBlocked, result.Error);
            Assert.Equal(reason is null, (await ReloadRowAsync(rowId)).ApprovedAt is not null);
        }
        Assert.Equal(1, await CountAuditAsync(AuditAction.OUTBOUND_TRANSFER_APPROVED));
    }

    // =================================================================
    // The other way round: the payout left, or may have left
    // =================================================================

    /// <summary>Looped inside one test per network: every case would otherwise migrate its own database.</summary>
    private static readonly string[] SentOrUnknownStates =
        ["DETECTED", "CONFIRMED", "PENDING_STARTED", "PENDING_WITH_HASH", "FAILED_UNKNOWN", "FAILED_POST_RESTORE"];

    private static void PutIn(BlockchainTransaction row, string state)
    {
        switch (state)
        {
            case "DETECTED":
                row.Status = BlockchainTransactionStatus.DETECTED;
                row.TxHash = Hash(row.Network);
                break;
            case "CONFIRMED":
                row.Status = BlockchainTransactionStatus.CONFIRMED;
                row.TxHash = Hash(row.Network);
                row.ConfirmationCount = 20;
                row.ConfirmedAt = Start.UtcDateTime;
                break;
            case "PENDING_STARTED":
                row.DispatchStartedAt = Start.UtcDateTime;
                row.RetryCount = 1;
                break;
            case "PENDING_WITH_HASH":
                row.TxHash = Hash(row.Network);
                break;
            case "FAILED_UNKNOWN":
                row.Status = BlockchainTransactionStatus.FAILED;
                row.DispatchStartedAt = Start.UtcDateTime;
                break;
            case "FAILED_POST_RESTORE":
                row.Status = BlockchainTransactionStatus.FAILED;
                row.ErrorMessage = "POST_RESTORE_DUPLICATE: elle kapatıldı";
                break;
            case "FAILED_REVERTED":
                row.Status = BlockchainTransactionStatus.FAILED;
                row.TxHash = Hash(row.Network);
                row.DispatchStartedAt = Start.UtcDateTime;
                break;
            case "FAILED_REFUSED":
                row.Status = BlockchainTransactionStatus.FAILED;
                row.ErrorMessage = "TRANSFER_SIMULATION_REVERTED: nothing signed";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, null);
        }
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task A_Buyer_Ruling_Is_Refused_When_The_Payout_Left_Or_May_Have_Left(BlockchainNetwork network)
    {
        foreach (var state in SentOrUnknownStates)
        {
            var tx = await SeedDeliveredAsync(network);
            var payout = await SeedPayoutAsync(tx, r => PutIn(r, state));
            var disputeId = await OpenDisputeAsync(tx);

            var ruling = await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR);

            Assert.Equal((state, AdminResolveDisputeStatus.PayoutBlocksRefund), (state, ruling.Status));
            Assert.Equal(DisputeErrorCodes.PayoutMayHaveLeft, ruling.ErrorCode);
            var after = await ReloadAsync(tx);
            Assert.Equal(TransactionStatus.ITEM_DELIVERED, after.Status);
            Assert.True(after.HasActiveDispute);
            Assert.Equal(payout.Status, (await ReloadRowAsync(payout.Id)).Status);
            Assert.Equal(0, await CountAuditAsync(AuditAction.SELLER_PAYOUT_CLOSED_FOR_REFUND));

            // The other ruling stays open.
            Assert.Equal(AdminResolveDisputeStatus.Resolved,
                (await RuleAsync(disputeId, DisputeResolutionOutcome.SELLER_FAVOR)).Status);
        }
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task A_Refund_Is_Neither_Queued_Nor_Sent_When_The_Payout_Left_Or_May_Have_Left(BlockchainNetwork network)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var alerts = 0;
        foreach (var state in SentOrUnknownStates)
        {
            var tx = await SeedDeliveredAsync(network, TransactionStatus.REFUNDED);
            await SeedPayoutAsync(tx, r => PutIn(r, state));

            await RunRefundConsumerAsync(tx);
            Assert.True(await FindRowAsync(tx, BlockchainTransactionType.BUYER_REFUND) is null, state);
            Assert.Equal(++alerts, await CountAuditAsync(AuditAction.REFUND_BLOCKED));

            // A row that got there some other way is not sent either.
            var refund = await SeedRefundAsync(tx);
            await DispatchAsync();
            await DispatchAsync();
            Assert.Empty(Chain.Sent);
            await AssertUntouchedAsync(refund);

            // And the claim refuses on its own, without the candidate query.
            await using var ctx = CreateContext();
            var claim = await PayoutRefundExclusivity.ClaimAsync(
                ctx, new ActiveDisputeReader(ctx), refund.Id, tx.Id, BlockchainTransactionType.BUYER_REFUND,
                Start.UtcDateTime, CancellationToken.None);
            Assert.Equal((state, false), (state, claim.Granted));
            Assert.Equal(OutboundBlockReason.PAYOUT_MAY_HAVE_LEFT, claim.Block);
        }
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM, "FAILED_REVERTED")]
    [InlineData(BlockchainNetwork.TRON, "FAILED_REVERTED")]
    [InlineData(BlockchainNetwork.ETHEREUM, "FAILED_REFUSED")]
    [InlineData(BlockchainNetwork.TRON, "FAILED_REFUSED")]
    public async Task A_Payout_That_Certainly_Did_Not_Leave_Does_Not_Stop_The_Refund(
        BlockchainNetwork network, string payoutState)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx, r => PutIn(r, payoutState));
        var disputeId = await OpenDisputeAsync(tx);

        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await RunRefundConsumerAsync(tx);
        await DispatchAsync();

        var refund = await FindRowAsync(tx, BlockchainTransactionType.BUYER_REFUND);
        Assert.Equal(refund!.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
        Assert.NotEqual(payout.Id, refund.Id);
    }

    [Fact]
    public async Task While_Sending_Is_Paused_A_Queued_Payout_Makes_The_Buyer_Ruling_Undecidable()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedPayoutAsync(tx);
        var disputeId = await OpenDisputeAsync(tx);
        await SetSettingAsync(OutboundDispatchPause.PausedKey, "true");

        var ruling = await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR);

        Assert.Equal(AdminResolveDisputeStatus.PayoutBlocksRefund, ruling.Status);
        Assert.Equal(DisputeErrorCodes.OutboundDispatchPaused, ruling.ErrorCode);
        await AssertUntouchedAsync(payout);
    }

    [Fact]
    public async Task While_Sending_Is_Paused_No_Payout_Is_Closed()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM, TransactionStatus.REFUNDED);
        var payout = await SeedPayoutAsync(tx);
        await SetSettingAsync(OutboundDispatchPause.PausedKey, "true");

        await DispatchAsync();
        await AssertUntouchedAsync(payout);

        await SetSettingAsync(OutboundDispatchPause.PausedKey, "false");
        await DispatchAsync();
        Assert.StartsWith(Superseded, (await ReloadRowAsync(payout.Id)).ErrorMessage);
    }

    // =================================================================
    // Closing: every way into the refund path
    // =================================================================

    [Fact]
    public async Task The_Dispatcher_Closes_An_Unsent_Payout_Left_On_The_Refund_Path()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        foreach (var status in TransactionStatusSets.Cancelled)
        {
            var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, status);
            var payout = await SeedPayoutAsync(tx);

            await DispatchAsync();

            Assert.Empty(Chain.Sent);
            var closed = await ReloadRowAsync(payout.Id);
            Assert.Equal((status, BlockchainTransactionStatus.FAILED), (status, closed.Status));
            Assert.StartsWith(Superseded, closed.ErrorMessage);
            await using var ctx = CreateContext();
            var audit = await ctx.Set<AuditLog>().AsNoTracking().SingleAsync(a =>
                a.Action == AuditAction.SELLER_PAYOUT_CLOSED_FOR_REFUND && a.EntityId == payout.Id.ToString());
            Assert.Equal(ActorType.SYSTEM, audit.ActorType);
        }
    }

    /// <summary>The refund path is more than a status: a reversed delivery, or a refund row that already exists.</summary>
    [Fact]
    public async Task The_Dispatcher_Closes_The_Payout_Of_A_Reversed_Or_Already_Refunded_Delivery()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var reversed = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var reversedPayout = await SeedPayoutAsync(reversed);
        await using (var ctx = CreateContext())
        {
            await ctx.Set<Transaction>().Where(t => t.Id == reversed.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.DeliveryReversedAt, Start.UtcDateTime));
        }
        var refunded = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var refundedPayout = await SeedPayoutAsync(refunded);
        var refund = await SeedRefundAsync(refunded);

        await DispatchAsync();

        Assert.Equal(refund.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
        foreach (var payout in new[] { reversedPayout, refundedPayout })
        {
            var closed = await ReloadRowAsync(payout.Id);
            Assert.Equal(BlockchainTransactionStatus.FAILED, closed.Status);
            Assert.StartsWith(Superseded, closed.ErrorMessage);
        }
    }

    /// <summary>
    /// The closure tool binds a hash without the transaction's lock. When that
    /// lands after the ruling's first check, the second one (at the commit) has
    /// to see it, and nothing of the ruling may stay.
    /// </summary>
    [Fact]
    public async Task A_Payout_Found_On_Chain_While_The_Buyer_Ruling_Is_Written_Undoes_The_Ruling()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedPayoutAsync(tx);
        var disputeId = await SeedEscalatedDisputeAsync(tx);
        var outbox = new Mock<IOutboxService>();
        outbox.Setup(o => o.PublishAsync(It.IsAny<IDomainEvent>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await using var tool = CreateContext();
                await tool.Set<BlockchainTransaction>().Where(b => b.Id == payout.Id && b.TxHash == null)
                    .ExecuteUpdateAsync(u => u
                        .SetProperty(b => b.TxHash, Hash(BlockchainNetwork.ETHEREUM))
                        .SetProperty(b => b.Status, BlockchainTransactionStatus.DETECTED));
            });

        await using (var ctx = CreateContext())
        {
            var outcome = await new AdminDisputeService(ctx, outbox.Object, new AuditLogger(ctx, Clock), Clock)
                .ResolveAsync(Admin.Id, disputeId,
                    new AdminResolveDisputeRequest(DisputeResolutionOutcome.BUYER_FAVOR, "Not.", OverrideReason),
                    null, CancellationToken.None);
            Assert.Equal(DisputeErrorCodes.PayoutMayHaveLeft, outcome.ErrorCode);
        }

        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await ReloadAsync(tx)).Status);
        Assert.Equal(BlockchainTransactionStatus.DETECTED, (await ReloadRowAsync(payout.Id)).Status);
        Assert.Equal(0, await CountAuditAsync(AuditAction.DISPUTE_RESOLVED));
    }

    [Fact]
    public async Task The_Refund_Claim_Closes_The_Unsent_Payout_Before_The_Refund_Is_Sent()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM, TransactionStatus.REFUNDED);
        var payout = await SeedPayoutAsync(tx);
        var refund = await SeedRefundAsync(tx);

        await using var ctx = CreateContext();
        var claim = await PayoutRefundExclusivity.ClaimAsync(
            ctx, new ActiveDisputeReader(ctx), refund.Id, tx.Id, BlockchainTransactionType.BUYER_REFUND, Start.UtcDateTime,
            CancellationToken.None);

        Assert.True(claim.Granted);
        Assert.True(claim.PayoutClosed);
        Assert.StartsWith(Superseded, (await ReloadRowAsync(payout.Id)).ErrorMessage);
        Assert.Equal(Start.UtcDateTime, (await ReloadRowAsync(refund.Id)).DispatchStartedAt);
    }

    [Fact]
    public async Task The_Payout_Claim_Refuses_And_Closes_On_The_Refund_Path()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM, TransactionStatus.REFUNDED);
        var payout = await SeedPayoutAsync(tx);

        await using var ctx = CreateContext();
        var claim = await PayoutRefundExclusivity.ClaimAsync(
            ctx, new ActiveDisputeReader(ctx), payout.Id, tx.Id, BlockchainTransactionType.SELLER_PAYOUT, Start.UtcDateTime,
            CancellationToken.None);

        Assert.False(claim.Granted);
        Assert.True(claim.PayoutClosed);
        Assert.Equal(OutboundBlockReason.REFUND_STARTED, claim.Block);
    }

    [Fact]
    public async Task A_Refund_Of_A_Held_Transaction_Waits()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        await HoldAsync(tx);
        var refund = await SeedRefundAsync(tx);

        await DispatchAsync();

        Assert.Empty(Chain.Sent);
        await AssertUntouchedAsync(refund);
    }

    // =================================================================
    // DispatchStartedAt: what the signer's answer leaves behind
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task An_Unknown_Answer_Keeps_The_Stamp_And_The_Buyer_Ruling_Is_Refused(BlockchainNetwork network)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);
        Chain.Answer = _ => new(TransferBroadcastStatus.TransientFailure, null, "TRANSPORT_ERROR", "timeout");

        await DispatchAsync();

        var row = await ReloadRowAsync(payout.Id);
        // Ethereum's service knows the id and is asked again; TRON's is not.
        Assert.Equal(
            network == BlockchainNetwork.TRON ? BlockchainTransactionStatus.FAILED : BlockchainTransactionStatus.PENDING,
            row.Status);
        Assert.NotNull(row.DispatchStartedAt);
        var disputeId = await OpenDisputeAsync(tx);
        Assert.Equal(DisputeErrorCodes.PayoutMayHaveLeft,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).ErrorCode);
    }

    [Fact]
    public async Task A_Crash_During_The_Send_Leaves_The_Stamp()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var payout = await SeedPayoutAsync(tx);
        Chain.OnBroadcast = _ => throw new InvalidOperationException("process died");

        await Assert.ThrowsAsync<InvalidOperationException>(DispatchAsync);

        Assert.NotNull((await ReloadRowAsync(payout.Id)).DispatchStartedAt);
        var disputeId = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.PayoutBlocksRefund,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM, TransferBroadcastStatus.Deferred, "FEE_ABOVE_CAP", false, true)]
    [InlineData(BlockchainNetwork.TRON, TransferBroadcastStatus.Deferred, "DEFERRED", false, true)]
    [InlineData(BlockchainNetwork.ETHEREUM, TransferBroadcastStatus.InvalidRequest, "TRANSFER_SIMULATION_REVERTED", false, true)]
    [InlineData(BlockchainNetwork.TRON, TransferBroadcastStatus.InvalidRequest, "HOT_WALLET_NOT_CONFIGURED", false, true)]
    // The Ethereum service says something IS signed under this id.
    [InlineData(BlockchainNetwork.ETHEREUM, TransferBroadcastStatus.InvalidRequest, "IDEMPOTENCY_CONFLICT", false, false)]
    [InlineData(BlockchainNetwork.ETHEREUM, TransferBroadcastStatus.InvalidRequest, "TRANSFER_NONCE_CONFLICT", false, false)]
    // After an attempt with an unknown outcome: only the Ethereum journal can
    // tell. TRON is not even asked.
    [InlineData(BlockchainNetwork.ETHEREUM, TransferBroadcastStatus.Deferred, "FEE_ABOVE_CAP", true, true)]
    [InlineData(BlockchainNetwork.TRON, TransferBroadcastStatus.Deferred, "DEFERRED", true, false)]
    [InlineData(BlockchainNetwork.ETHEREUM, TransferBroadcastStatus.InvalidRequest, "TRANSFER_SIMULATION_REVERTED", true, false)]
    [InlineData(BlockchainNetwork.TRON, TransferBroadcastStatus.InvalidRequest, "HOT_WALLET_NOT_CONFIGURED", true, false)]
    public async Task Only_A_Definite_Not_Signed_Answer_Clears_The_Stamp(
        BlockchainNetwork network, TransferBroadcastStatus status, string code, bool earlierUnknownAttempt, bool cleared)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx, r =>
        {
            if (earlierUnknownAttempt) r.DispatchStartedAt = Start.UtcDateTime.AddHours(-1);
        });
        Chain.Answer = _ => new(status, null, code, "nothing signed");

        await DispatchAsync();

        Assert.Equal(network == BlockchainNetwork.TRON && earlierUnknownAttempt ? 0 : 1, Chain.Sent.Count);
        Assert.Equal(cleared, (await ReloadRowAsync(payout.Id)).DispatchStartedAt is null);
        var disputeId = await OpenDisputeAsync(tx);
        Assert.Equal(
            cleared ? AdminResolveDisputeStatus.Resolved : AdminResolveDisputeStatus.PayoutBlocksRefund,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
    }

    // =================================================================
    // An earlier attempt with an unknown outcome outlives a later known one
    // =================================================================

    public enum FirstAttempt { TimedOut, Crashed, None }

    /// <summary>
    /// The first attempt of <paramref name="row"/> ends without an answer (or
    /// there is none); whatever is sent after that gets a hash and is reverted
    /// on chain. On TRON nothing is sent after an unknown attempt.
    /// </summary>
    private async Task SendAndRevertAsync(BlockchainTransaction row, FirstAttempt first)
    {
        if (first == FirstAttempt.TimedOut)
        {
            Chain.Answer = _ => new(TransferBroadcastStatus.TransientFailure, null, "TRANSPORT_FAILURE", "timeout");
            await DispatchAsync();
            Chain.Answer = null;
        }
        else if (first == FirstAttempt.Crashed)
        {
            Chain.OnBroadcast = _ => throw new InvalidOperationException("process died");
            await Assert.ThrowsAsync<InvalidOperationException>(DispatchAsync);
            Chain.OnBroadcast = null;
        }
        Clock.Advance(TimeSpan.FromMinutes(2));
        await DispatchAsync();
        await RevertBroadcastsOnChainAsync();

        var reverted = await ReloadRowAsync(row.Id);
        Assert.Equal(BlockchainTransactionStatus.FAILED, reverted.Status);
        if (row.Network == BlockchainNetwork.TRON && first != FirstAttempt.None)
        {
            Assert.Null(reverted.TxHash);
            Assert.NotNull(reverted.DispatchStartedAt);
            Assert.Equal(row.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
            await using var ctx = CreateContext();
            Assert.Equal(1, await ctx.Set<OutboxMessage>().CountAsync(m =>
                m.EventType.Contains(nameof(TransferDispatchFailedEvent)) && m.Payload.Contains(row.Id.ToString())));
            return;
        }
        Assert.NotNull(reverted.TxHash);
        // The retry counter cannot tell a crash from a single attempt.
        Assert.Equal(first == FirstAttempt.TimedOut ? 1 : 0, reverted.RetryCount);
        Assert.Equal(first == FirstAttempt.None ? 1 : 2, Chain.Sent.Count);
    }

    /// <summary>
    /// TRON signs a new transfer on every attempt, so there is no second one; the
    /// first may be on chain. (With the retry the second one was reverted and the
    /// refund left as well — the reproduction, commit 539e461d.)
    /// </summary>
    [Theory]
    [InlineData(FirstAttempt.TimedOut)]
    [InlineData(FirstAttempt.Crashed)]
    public async Task A_Tron_Payout_With_An_Unknown_Attempt_Is_Not_Sent_Again_And_Rules_Out_The_Refund(FirstAttempt first)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        await SendAndRevertAsync(await SeedPayoutAsync(tx), first);
        var sent = Chain.Sent.Count;

        var disputeId = await OpenDisputeAsync(tx);
        Assert.Equal(DisputeErrorCodes.PayoutMayHaveLeft,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).ErrorCode);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await ReloadAsync(tx)).Status);

        // Any other source of the refund event queues nothing and alerts.
        await RunRefundConsumerAsync(tx);
        Assert.Null(await FindRowAsync(tx, BlockchainTransactionType.BUYER_REFUND));
        Assert.Equal(1, await CountAuditAsync(AuditAction.REFUND_BLOCKED));

        // A refund row that got there some other way is held, with the reason on it.
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "false");
        var refund = await SeedRefundAsync(tx);
        await using (var ctx = CreateContext())
        {
            var queue = await Approvals(ctx).ListPendingAsync(CancellationToken.None);
            Assert.Equal(OutboundBlockReason.PAYOUT_MAY_HAVE_LEFT, Assert.Single(queue.Rows).BlockReason);
        }
        Assert.Equal(OutboundBlockReason.PAYOUT_MAY_HAVE_LEFT, (await ApproveAsync(refund.Id)).BlockReason);
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        await DispatchAsync();
        Assert.Equal(sent, Chain.Sent.Count);
        await AssertUntouchedAsync(refund);
    }

    /// <summary>
    /// One attempt, reverted: nothing else can be on chain. On Ethereum neither
    /// after an unknown attempt: the same id is the same signed transfer.
    /// </summary>
    [Theory]
    [InlineData(BlockchainNetwork.TRON, FirstAttempt.None)]
    [InlineData(BlockchainNetwork.ETHEREUM, FirstAttempt.None)]
    [InlineData(BlockchainNetwork.ETHEREUM, FirstAttempt.TimedOut)]
    [InlineData(BlockchainNetwork.ETHEREUM, FirstAttempt.Crashed)]
    public async Task A_Reverted_Payout_Whose_Every_Attempt_Is_Known_Lets_The_Refund_Leave(
        BlockchainNetwork network, FirstAttempt first)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(network);
        await SendAndRevertAsync(await SeedPayoutAsync(tx), first);

        var disputeId = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await RunRefundConsumerAsync(tx);
        await DispatchAsync();

        var refund = await FindRowAsync(tx, BlockchainTransactionType.BUYER_REFUND);
        Assert.Equal(refund!.Id, Chain.Sent[^1].BlockchainTransactionId);
    }

    /// <summary>The other direction: a refund row of any outcome keeps the payout from leaving.</summary>
    [Theory]
    [InlineData(FirstAttempt.TimedOut)]
    [InlineData(FirstAttempt.Crashed)]
    public async Task A_Tron_Refund_With_An_Unknown_Attempt_Is_Not_Sent_Again_And_Keeps_The_Payout_From_Leaving(FirstAttempt first)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        await SendAndRevertAsync(await SeedRefundAsync(tx), first);
        var sent = Chain.Sent.Count;

        var payout = await SeedPayoutAsync(tx);
        await DispatchAsync();
        await DispatchAsync();

        Assert.Equal(sent, Chain.Sent.Count);
        Assert.StartsWith(Superseded, (await ReloadRowAsync(payout.Id)).ErrorMessage);
    }

    /// <summary>
    /// The closure tool may find the transfer on chain while the answer is still
    /// awaited; an unknown answer must not overwrite the hash it bound.
    /// </summary>
    [Fact]
    public async Task An_Unknown_Answer_Does_Not_Overwrite_A_Hash_Bound_Meanwhile()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var payout = await SeedPayoutAsync(await SeedDeliveredAsync(BlockchainNetwork.TRON));
        Chain.OnBroadcast = async _ =>
        {
            await using var tool = CreateContext();
            await tool.Set<BlockchainTransaction>().Where(b => b.Id == payout.Id)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(b => b.TxHash, Hash(BlockchainNetwork.TRON))
                    .SetProperty(b => b.Status, BlockchainTransactionStatus.DETECTED));
        };
        Chain.Answer = _ => new(TransferBroadcastStatus.TransientFailure, null, "TRANSPORT_FAILURE", "timeout");

        await DispatchAsync();

        var row = await ReloadRowAsync(payout.Id);
        Assert.Equal(BlockchainTransactionStatus.DETECTED, row.Status);
        Assert.NotNull(row.TxHash);
        await using var ctx = CreateContext();
        Assert.False(await ctx.Set<OutboxMessage>().AnyAsync(m =>
            m.EventType.Contains(nameof(TransferDispatchFailedEvent))));
    }

    /// <summary>
    /// The queued event says in a field of its own that the outcome is unknown;
    /// one queued before the field existed still reads, as an ordinary failure.
    /// </summary>
    [Fact]
    public async Task The_Queued_Alarm_Carries_The_Unknown_Outcome_And_An_Older_One_Still_Reads()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        await SeedPayoutAsync(await SeedDeliveredAsync(BlockchainNetwork.TRON));
        Chain.Answer = _ => new(TransferBroadcastStatus.TransientFailure, null, "TRANSPORT_FAILURE", "timeout");
        await DispatchAsync();

        await using var ctx = CreateContext();
        var payload = (await ctx.Set<OutboxMessage>().SingleAsync(m =>
            m.EventType.Contains(nameof(TransferDispatchFailedEvent)))).Payload;
        Assert.True(Read(payload).OutcomeUnknown);

        var older = JsonNode.Parse(payload)!.AsObject();
        var field = Assert.Single(older, p =>
            string.Equals(p.Key, nameof(TransferDispatchFailedEvent.OutcomeUnknown), StringComparison.OrdinalIgnoreCase)).Key;
        Assert.True(older.Remove(field));
        var read = Read(older.ToJsonString());
        Assert.False(read.OutcomeUnknown);
        Assert.Equal("TRANSPORT_FAILURE", read.LastErrorCode);

        static TransferDispatchFailedEvent Read(string json) =>
            JsonSerializer.Deserialize<TransferDispatchFailedEvent>(json, OutboxService.PayloadSerializerOptions)!;
    }

    // =================================================================
    // Races
    // =================================================================

    /// <summary>
    /// Two runs at once (the job lock was lost): this run has already picked both
    /// rows when the other run stamps and sends the second one. It must not send
    /// that row as well — on TRON a second send is a second transfer.
    /// </summary>
    [Theory]
    [InlineData(BlockchainTransactionType.SELLER_PAYOUT)]
    [InlineData(BlockchainTransactionType.LATE_PAYMENT_REFUND)]
    public async Task A_Row_Another_Run_Has_Just_Taken_Is_Not_Sent_Again(BlockchainTransactionType type)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var rows = new List<BlockchainTransaction>();
        for (var i = 0; i < 2; i++)
        {
            var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
            rows.Add(type == BlockchainTransactionType.SELLER_PAYOUT
                ? await SeedPayoutAsync(tx)
                // Small enough for both to pass the daily limit of deposit refunds.
                : await SeedRefundAsync(tx, r => (r.Type, r.Amount) = (type, 10m)));
        }
        var otherRunsStamp = Start.UtcDateTime.AddSeconds(-5);
        Chain.OnBroadcast = async request =>
        {
            await using var otherRun = CreateContext();
            await otherRun.Set<BlockchainTransaction>()
                .Where(b => b.Type == type && b.Id != request.BlockchainTransactionId && b.DispatchStartedAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.DispatchStartedAt, otherRunsStamp));
        };

        await DispatchAsync();

        var sent = Assert.Single(Chain.Sent).BlockchainTransactionId;
        var taken = await ReloadRowAsync(Assert.Single(rows, r => r.Id != sent).Id);
        Assert.Equal(BlockchainTransactionStatus.PENDING, taken.Status);
        Assert.Equal(otherRunsStamp, taken.DispatchStartedAt);
        Assert.Null(taken.TxHash);
        Assert.Equal(0, taken.RetryCount);
    }

    [Fact]
    public async Task The_Stamp_Is_Committed_Before_The_Request_Leaves()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedPayoutAsync(tx);
        AdminResolveDisputeOutcome? ruling = null;
        // The signer has the request; the backend has no answer yet. (An open
        // dispute row alone stops the send, so the dispute arrives now too.)
        Chain.OnBroadcast = async _ =>
            ruling = await RuleAsync(await OpenDisputeAsync(tx), DisputeResolutionOutcome.BUYER_FAVOR);

        await DispatchAsync();

        Assert.Equal(AdminResolveDisputeStatus.PayoutBlocksRefund, ruling!.Status);
        Assert.Equal(BlockchainTransactionStatus.DETECTED, (await ReloadRowAsync(payout.Id)).Status);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await ReloadAsync(tx)).Status);
    }

    [Fact]
    public async Task A_Dispute_That_Read_The_Transaction_Before_The_Send_Is_Refused_And_Can_Be_Opened_Again()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        await SeedPayoutAsync(tx);

        await using (var ctx = CreateContext())
        {
            var outcome = await Disputes(ctx, duringAutoCheck: DispatchAsync).OpenAsync(
                Buyer.Id, tx.Id, new OpenDisputeRequest(DisputeType.WRONG_ITEM), CancellationToken.None);
            Assert.Equal(OpenDisputeStatus.ConcurrentModification, outcome.Status);
            Assert.Equal(DisputeErrorCodes.TransactionChangedConcurrently, outcome.ErrorCode);
        }
        Assert.Single(Chain.Sent);
        Assert.False((await ReloadAsync(tx)).HasActiveDispute);

        var disputeId = await OpenDisputeAsync(tx);
        Assert.Equal(DisputeErrorCodes.PayoutMayHaveLeft,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).ErrorCode);
    }

    [Fact]
    public async Task A_Send_Waits_For_An_Uncommitted_Dispute_And_Then_Sees_It()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var payout = await SeedPayoutAsync(tx);

        await using var writer = CreateContext();
        await using var dbTx = await writer.Database.BeginTransactionAsync();
        await writer.Set<Transaction>().Where(t => t.Id == tx.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.HasActiveDispute, true));

        var claim = Task.Run(async () =>
        {
            await using var ctx = CreateContext();
            return await PayoutRefundExclusivity.ClaimAsync(
                ctx, new ActiveDisputeReader(ctx), payout.Id, tx.Id, BlockchainTransactionType.SELLER_PAYOUT,
                Start.UtcDateTime, CancellationToken.None);
        });
        Assert.NotSame(claim, await Task.WhenAny(claim, Task.Delay(TimeSpan.FromSeconds(2))));

        await dbTx.CommitAsync();
        var result = await claim;
        Assert.False(result.Granted);
        Assert.Equal(OutboundBlockReason.ACTIVE_DISPUTE, result.Block);
        Assert.Null((await ReloadRowAsync(payout.Id)).DispatchStartedAt);
    }

    [Fact]
    public async Task A_Hold_That_Read_The_Transaction_Before_The_Send_Is_Refused_And_Writes_Nothing()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        await SeedPayoutAsync(tx);

        // Both contexts read the row, then the payout is sent.
        await using var single = CreateContext();
        await using var bulk = CreateContext();
        await single.Set<Transaction>().SingleAsync(t => t.Id == tx.Id);
        await bulk.Set<Transaction>().SingleAsync(t => t.Id == tx.Id);
        await DispatchAsync();
        Assert.Single(Chain.Sent);

        var one = await Holds(single).ApplyEmergencyHoldAsync(
            Admin.Id, tx.Id, new ApplyEmergencyHoldRequest("İnceleme için donduruldu."), null, CancellationToken.None);
        Assert.Equal(ApplyEmergencyHoldStatus.ConcurrentModification, one.Status);
        Assert.Equal(AdminTransactionErrorCodes.TransactionChangedConcurrently, one.ErrorCode);
        var all = await Holds(bulk).HoldAllUserTransactionsAsync(
            Admin.Id, Seller.Id, new HoldUserTransactionsRequest("İnceleme için donduruldu."), null, CancellationToken.None);
        Assert.Equal(HoldUserTransactionsStatus.ConcurrentModification, all.Status);
        Assert.Equal(AdminTransactionErrorCodes.TransactionChangedConcurrently, all.ErrorCode);

        Assert.False((await ReloadAsync(tx)).IsOnHold);
        Assert.Equal(0, await CountAuditAsync(AuditAction.EMERGENCY_HOLD_APPLIED));
    }

    public enum Rival { Dispute, Hold, BuyerRuling }

    /// <summary>
    /// The real thing: the send and its rival start together, many times over.
    /// Exactly one of them wins, and the money never leaves twice.
    /// </summary>
    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM, Rival.Dispute)]
    [InlineData(BlockchainNetwork.TRON, Rival.Dispute)]
    [InlineData(BlockchainNetwork.ETHEREUM, Rival.Hold)]
    [InlineData(BlockchainNetwork.TRON, Rival.Hold)]
    [InlineData(BlockchainNetwork.ETHEREUM, Rival.BuyerRuling)]
    [InlineData(BlockchainNetwork.TRON, Rival.BuyerRuling)]
    public async Task Send_And_Rival_At_The_Same_Moment_Only_One_Happens(BlockchainNetwork network, Rival rival)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        const int rounds = 25;
        int sentFirst = 0, rivalFirst = 0, refused = 0;

        for (var round = 0; round < rounds; round++)
        {
            var tx = await SeedDeliveredAsync(network);
            var payout = await SeedPayoutAsync(tx);
            using var start = new Barrier(2);

            var send = Task.Run(async () =>
            {
                start.SignalAndWait();
                await DispatchAsync();
            });
            var other = Task.Run(async () =>
            {
                await using var ctx = CreateContext();
                // Spread the rival over the send's critical section.
                start.SignalAndWait();
                await Task.Delay(round % 8);
                return rival switch
                {
                    Rival.Dispute => (await Disputes(ctx).OpenAsync(Buyer.Id, tx.Id,
                        new OpenDisputeRequest(DisputeType.WRONG_ITEM), CancellationToken.None)).ErrorCode,
                    Rival.Hold => (await Holds(ctx).ApplyEmergencyHoldAsync(Admin.Id, tx.Id,
                        new ApplyEmergencyHoldRequest("İnceleme için donduruldu."), null, CancellationToken.None)).ErrorCode,
                    _ => await OpenAndRuleForTheBuyerAsync(tx),
                };
            });
            await send;
            var rivalError = await other;

            var sent = Chain.Sent.Any(s => s.BlockchainTransactionId == payout.Id);
            var row = await ReloadRowAsync(payout.Id);
            var after = await ReloadAsync(tx);
            if (sent) sentFirst++; else rivalFirst++;
            if (rivalError is not null) refused++;

            if (rival == Rival.BuyerRuling)
            {
                // Never both, never neither.
                Assert.NotEqual(sent, after.Status == TransactionStatus.REFUNDED);
                Assert.Equal(sent, rivalError is not null);
                Assert.Equal(sent ? BlockchainTransactionStatus.DETECTED : BlockchainTransactionStatus.FAILED, row.Status);
            }
            else if (!sent)
            {
                // The rival came first: it is recorded and the payout is untouched.
                Assert.Null(rivalError);
                Assert.True(after.IsOnHold || after.HasActiveDispute);
                await AssertUntouchedAsync(payout);
            }
            else
            {
                // Sent first. A rival that had read the row before is refused; one
                // that read it afterwards is recorded on a transaction whose
                // payout is known to have started — a refund is ruled out.
                Assert.Equal(rivalError is null, after.IsOnHold || after.HasActiveDispute);
                Assert.NotNull(row.DispatchStartedAt);
            }

            // What is left in the queue must not add a second transfer.
            await RunRefundConsumerIfRefundedAsync(tx);
            await DispatchAsync();
            await using var check = CreateContext();
            var left = await check.Set<BlockchainTransaction>().Where(b => b.TransactionId == tx.Id
                    && (b.Type == BlockchainTransactionType.SELLER_PAYOUT || b.Type == BlockchainTransactionType.BUYER_REFUND))
                .Where(PayoutRefundExclusivity.MayHaveLeft).CountAsync();
            Assert.True(left <= 1, $"round {round}: {left} transfers left");
        }

        output.WriteLine($"{network} / {rival}: sent first {sentFirst}, rival first {rivalFirst}, refused rivals {refused}");
    }

    /// <summary>A dispute and its buyer-favour ruling back to back; the error of the first that is refused.</summary>
    private async Task<string?> OpenAndRuleForTheBuyerAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        var opened = await Disputes(ctx).OpenAsync(
            Buyer.Id, tx.Id, new OpenDisputeRequest(DisputeType.WRONG_ITEM), CancellationToken.None);
        return opened.ErrorCode
            ?? (await RuleAsync(opened.Body!.Id, DisputeResolutionOutcome.BUYER_FAVOR)).ErrorCode;
    }

    private async Task RunRefundConsumerIfRefundedAsync(Transaction tx)
    {
        if ((await ReloadAsync(tx)).Status == TransactionStatus.REFUNDED) await RunRefundConsumerAsync(tx);
    }

    /// <summary>PENDING, no retry spent, no hash, never handed to the signer, due at once.</summary>
    private async Task AssertUntouchedAsync(BlockchainTransaction row)
    {
        var now = await ReloadRowAsync(row.Id);
        Assert.Equal(BlockchainTransactionStatus.PENDING, now.Status);
        Assert.Equal(0, now.RetryCount);
        Assert.Null(now.TxHash);
        Assert.Null(now.NextAttemptAt);
        Assert.Null(now.ErrorMessage);
        Assert.Null(now.DispatchStartedAt);
    }
}
