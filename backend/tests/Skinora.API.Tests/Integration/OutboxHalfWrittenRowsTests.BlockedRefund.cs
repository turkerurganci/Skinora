using Microsoft.EntityFrameworkCore;
using Skinora.Notifications.Domain.Entities;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// ⚠ PARA — a refund that was refused once stays refused for its event. The
/// refusal is saved with its alarm; when a later consumer of the same event
/// fails, the retry skips it: no second alarm, and no refund opened after an
/// admin has been told. The consumers, the alarm service and the audit log are
/// production's; the network fee and the threshold decision are the test's.
/// </summary>
public sealed partial class OutboxHalfWrittenRowsTests
{
    /// <summary>The three branches that raise "refund blocked" and open no refund.</summary>
    public enum Refusal
    {
        PayoutMayHaveLeft,
        RefundSourceUnknown,
        BelowMinimumThreshold,
    }

    public static TheoryData<Refusal> Refusals => new(Enum.GetValues<Refusal>());

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_Refused_Refund_Alarms_Once_When_A_Later_Consumer_Fails(Refusal refusal)
    {
        await using var host = NewHost();
        var refund = await SeedRefusedRefundAsync(host, refusal);
        await host.PublishAsync(refund);
        FailLaterConsumer(host);

        await host.PollAsync();
        await AssertFailedOnceAsync(refund);
        await PollAgainAsync(host);

        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(refund)).Status);
        await AssertRefusedOnceAsync(refund, refusal);
        Assert.DoesNotContain(await RowsAsync(), r => r.UserId == _otherUser.Id); // T227: no refund, no notice
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_Refused_Refund_Is_Not_Opened_By_The_Retry_After_The_Reason_Is_Gone(Refusal refusal)
    {
        await using var host = NewHost();
        var refund = await SeedRefusedRefundAsync(host, refusal);
        await host.PublishAsync(refund);
        FailLaterConsumer(host);

        await host.PollAsync();
        await AssertFailedOnceAsync(refund);
        await RemoveReasonAsync(host, refund, refusal);
        await PollAgainAsync(host);

        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(refund)).Status);
        Assert.Equal(0, await RefundRowsAsync(refund));
        await AssertRefusedOnceAsync(refund, refusal);
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_New_Refund_Event_Of_The_Same_Transaction_Is_Decided_Afresh(Refusal refusal)
    {
        await using var host = NewHost();
        var refused = await SeedRefusedRefundAsync(host, refusal);
        await host.PublishAsync(refused);
        await host.PollAsync();
        Assert.Equal((1, 0), (await AuditsAsync(refused), await RefundRowsAsync(refused)));

        // Still refused: its own alarm.
        await host.PublishAsync(refused with { EventId = Guid.NewGuid() });
        await host.PollAsync();
        Assert.Equal((2, 0), (await AuditsAsync(refused), await RefundRowsAsync(refused)));

        await RemoveReasonAsync(host, refused, refusal);
        await host.PublishAsync(refused with { EventId = Guid.NewGuid() });
        await host.PollAsync();
        Assert.Equal((2, 1), (await AuditsAsync(refused), await RefundRowsAsync(refused)));
    }

    [Theory]
    [InlineData(Refusal.PayoutMayHaveLeft, "ProcessedEvents")]
    [InlineData(Refusal.PayoutMayHaveLeft, "AuditLogs")]
    [InlineData(Refusal.RefundSourceUnknown, "ProcessedEvents")]
    [InlineData(Refusal.RefundSourceUnknown, "AuditLogs")]
    [InlineData(Refusal.BelowMinimumThreshold, "ProcessedEvents")]
    [InlineData(Refusal.BelowMinimumThreshold, "AuditLogs")]
    public async Task The_Alarm_And_The_Mark_Of_A_Refusal_Are_Written_Together_Or_Not_At_All(
        Refusal refusal, string refusedTable)
    {
        await using var host = NewHost();
        var refund = await SeedRefusedRefundAsync(host, refusal);
        await host.PublishAsync(refund);
        host.Faults.Fail($@"(INSERT INTO|MERGE) \[{refusedTable}\]", nth: 1);

        await host.PollAsync();

        await AssertFailedOnceAsync(refund);
        Assert.Equal((0, 0, 0), (await AuditsAsync(refund), await AlarmsAsync(refund), await MarksAsync(refund)));

        // Nobody was told, so the retry decides again.
        await RemoveReasonAsync(host, refund, refusal);
        await PollAgainAsync(host);
        Assert.Equal((0, 0), (await AuditsAsync(refund), await AlarmsAsync(refund)));
        Assert.Equal(1, await RefundRowsAsync(refund));
    }

    [Fact]
    public async Task Two_Dispatchers_Refusing_The_Same_Refund_Alarm_Once()
    {
        await using var first = NewHost();
        await using var second = NewHost();
        var refund = await SeedRefusedRefundAsync(first, Refusal.BelowMinimumThreshold);
        second.Refunds.Refuses = true;
        await first.PublishAsync(refund);
        // Both have looked for the mark and decided before either saves.
        var meeting = new Barrier(2);
        first.Refunds.OnDecide = second.Refunds.OnDecide = () =>
            Task.Run(() => Assert.True(meeting.SignalAndWait(TimeSpan.FromSeconds(30)), "the two dispatchers did not meet"));

        await Task.WhenAll(first.PollAsync(), second.PollAsync());

        Assert.Equal((1, 1), (first.Refunds.Decisions, second.Refunds.Decisions));
        first.Refunds.OnDecide = null;
        await PollAgainAsync(first);
        Assert.Equal(1, first.Refunds.Decisions);
        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(refund)).Status);
        await AssertRefusedOnceAsync(refund, Refusal.BelowMinimumThreshold);
        Assert.DoesNotContain(await RowsAsync(), r => r.UserId == _otherUser.Id); // T227: no refund, no notice
    }

    // ------------------------ no accepted payment ------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Refund_Without_An_Accepted_Payment_Is_Opened_Once_And_Alarms_Unless_Accepted_Meanwhile(bool acceptedMeanwhile)
    {
        // P2P refunds without an accepted payment row; the alarm is another consumer's, the event's
        // last one (RefundWithoutAcceptedPaymentAdminNotificationConsumer). The refund row is saved
        // before the failure: the retry opens no second one, and the alarm is still raised.
        // The buyer's notification is another event's (T227): RefundNotice.cs fails that one.
        await using var host = NewHost();
        var refund = await SeedRefundAsync(accepted: false);
        await host.PublishAsync(refund);
        host.Faults.Fail(PreferenceQuery, nth: 1, _secondAdmin.Id);

        await host.PollAsync();
        await AssertFailedOnceAsync(refund);
        Assert.Equal(1, await RefundRowsAsync(refund));
        Assert.Equal(0, await AdminNotificationsAsync(refund));

        if (acceptedMeanwhile) await AcceptPaymentAsync(refund);
        await PollAgainAsync(host);

        Assert.Equal(OutboxMessageStatus.PROCESSED, (await MessageAsync(refund)).Status);
        Assert.Equal(
            (1, acceptedMeanwhile ? 0 : 2),
            (await RefundRowsAsync(refund), await AdminNotificationsAsync(refund)));
        Assert.Equal(0, await AuditsAsync(refund));
        Assert.Single(await RowsAsync(), r => r.UserId == _otherUser.Id);
    }

    // ------------------------ helpers ------------------------

    /// <summary>
    /// The refusal's own mark is the event's first <c>ProcessedEvents</c> insert; the second is that
    /// of the consumer after it (RefundWithoutAcceptedPaymentAdminNotificationConsumer).
    /// </summary>
    private static void FailLaterConsumer(Host host) =>
        host.Faults.Fail(@"(INSERT INTO|MERGE) \[ProcessedEvents\]", nth: 2);

    /// <summary>The retry, and one more poll for an alarm the retry might have published.</summary>
    private static async Task PollAgainAsync(Host host)
    {
        host.PassBackoff();
        await host.PollAsync();
        await host.PollAsync();
    }

    private async Task AssertRefusedOnceAsync(PaymentRefundToBuyerRequestedEvent refund, Refusal refusal)
    {
        Assert.Equal((1, 1), (await AuditsAsync(refund), await AlarmsAsync(refund)));
        await using var context = CreateContext();
        var audit = await context.Set<AuditLog>().AsNoTracking().SingleAsync(a => a.Action == AuditAction.REFUND_BLOCKED);
        Assert.Contains(refusal.ToString(), audit.NewValue);
        Assert.Equal(
            new[] { _firstAdmin.Id, _secondAdmin.Id }.Order(),
            (await RowsAsync()).Where(r => r.Type == NotificationType.ADMIN_PAYMENT_FAILURE).Select(r => r.UserId).Order());
    }

    private async Task<int> AuditsAsync(PaymentRefundToBuyerRequestedEvent refund)
    {
        await using var context = CreateContext();
        var id = refund.TransactionId.ToString("D");
        return await context.Set<AuditLog>().CountAsync(a => a.Action == AuditAction.REFUND_BLOCKED && a.EntityId == id);
    }

    private async Task<int> AlarmsAsync(PaymentRefundToBuyerRequestedEvent refund)
    {
        await using var context = CreateContext();
        var id = refund.TransactionId.ToString("D");
        return await context.OutboxMessages.CountAsync(m =>
            m.EventType.Contains(nameof(RefundBlockedAdminAlertEvent)) && m.Payload.Contains(id));
    }

    private async Task<int> RefundRowsAsync(PaymentRefundToBuyerRequestedEvent refund)
    {
        await using var context = CreateContext();
        return await context.Set<BlockchainTransaction>().CountAsync(
            b => b.TransactionId == refund.TransactionId && b.Type == BlockchainTransactionType.BUYER_REFUND);
    }

    private async Task<int> AdminNotificationsAsync(PaymentRefundToBuyerRequestedEvent refund)
    {
        await using var context = CreateContext();
        return await context.Set<Notification>().CountAsync(
            n => n.TransactionId == refund.TransactionId && n.Type == NotificationType.ADMIN_PAYMENT_FAILURE);
    }

    private async Task<PaymentRefundToBuyerRequestedEvent> SeedRefusedRefundAsync(Host host, Refusal refusal)
    {
        var refund = await SeedRefundAsync(accepted: true);
        switch (refusal)
        {
            case Refusal.PayoutMayHaveLeft:
                await AddOutboundAsync(refund, BlockchainTransactionType.SELLER_PAYOUT, SellerWallet, "payout-555");
                break;
            case Refusal.RefundSourceUnknown:
                await AddOutboundAsync(refund, BlockchainTransactionType.EXCESS_REFUND, refund.BuyerRefundAddress, "excess-555");
                break;
            default:
                host.Refunds.Refuses = true;
                break;
        }

        return refund;
    }

    /// <summary>The payout turns out reverted, the old refund's payment is found, the network fee falls.</summary>
    private async Task RemoveReasonAsync(Host host, PaymentRefundToBuyerRequestedEvent refund, Refusal refusal)
    {
        await using var context = CreateContext();
        var rows = context.Set<BlockchainTransaction>().Where(b => b.TransactionId == refund.TransactionId);
        switch (refusal)
        {
            case Refusal.PayoutMayHaveLeft:
                Assert.Equal(1, await rows.Where(b => b.Type == BlockchainTransactionType.SELLER_PAYOUT)
                    .ExecuteUpdateAsync(u => u.SetProperty(b => b.Status, BlockchainTransactionStatus.FAILED)));
                break;
            case Refusal.RefundSourceUnknown:
                var payment = await rows.Where(b => b.Type == BlockchainTransactionType.BUYER_PAYMENT).Select(b => b.Id).SingleAsync();
                Assert.Equal(1, await rows.Where(b => b.Type == BlockchainTransactionType.EXCESS_REFUND)
                    .ExecuteUpdateAsync(u => u.SetProperty(b => b.RefundSourcePaymentId, payment)));
                break;
            default:
                host.Refunds.Refuses = false;
                break;
        }
    }

    private async Task AcceptPaymentAsync(PaymentRefundToBuyerRequestedEvent refund)
    {
        await using var context = CreateContext();
        Assert.Equal(1, await context.Set<BlockchainTransaction>()
            .Where(b => b.TransactionId == refund.TransactionId && b.Type == BlockchainTransactionType.BUYER_PAYMENT)
            .ExecuteUpdateAsync(u => u.SetProperty(b => b.PaymentOutcome, PaymentOutcome.ACCEPTED)));
    }

    /// <summary>A cancelled transaction whose confirmed payment is in its deposit, and the refund request it published.</summary>
    private async Task<PaymentRefundToBuyerRequestedEvent> SeedRefundAsync(bool accepted)
    {
        var transaction = NewTransaction(_user.Id, TransactionStatus.CANCELLED_ADMIN, BlockchainNetwork.TRON);
        transaction.BuyerId = _otherUser.Id;
        transaction.BuyerRefundAddress = "TJRabPrwbZy45sbavfcjinPJC18kjpRTv8";
        transaction.AcceptedAt = At.AddDays(-2);
        transaction.PaymentReceivedAt = At.AddDays(-1);
        transaction.CancelledBy = CancelledByType.ADMIN;
        transaction.CancelReason = "Test";
        transaction.CancelledAt = At;

        await using var context = CreateContext();
        var index = await context.Set<PaymentAddress>().CountAsync() + 1;
        context.Set<Transaction>().Add(transaction);
        var deposit = NewPaymentAddress(transaction.Id, BlockchainNetwork.TRON, $"TDeposit555{index:D23}", index);
        context.Set<PaymentAddress>().Add(deposit);
        var payment = NewInbound(transaction.Id, deposit.Id, BlockchainNetwork.TRON, $"payment-555-{index}");
        payment.ToAddress = deposit.Address;
        payment.Status = BlockchainTransactionStatus.CONFIRMED;
        payment.ConfirmationCount = 20;
        payment.BlockNumber = 1;
        payment.ConfirmedAt = At.AddDays(-1);
        payment.PaymentOutcome = accepted ? PaymentOutcome.ACCEPTED : null;
        context.Set<BlockchainTransaction>().Add(payment);
        await context.SaveChangesAsync();

        return new PaymentRefundToBuyerRequestedEvent(
            Guid.NewGuid(), transaction.Id, _otherUser.Id, transaction.BuyerRefundAddress, At);
    }

    private async Task AddOutboundAsync(
        PaymentRefundToBuyerRequestedEvent refund, BlockchainTransactionType type, string to, string txHash)
    {
        await using var context = CreateContext();
        context.Set<BlockchainTransaction>().Add(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = refund.TransactionId,
            Network = BlockchainNetwork.TRON,
            Type = type,
            TxHash = txHash,
            FromAddress = TronAddress,
            ToAddress = to,
            Amount = 1m,
            Token = StablecoinType.USDT,
            Status = BlockchainTransactionStatus.DETECTED,
            CreatedAt = At,
        });
        await context.SaveChangesAsync();
    }

    /// <summary>The fee and the threshold, as the test sets them.</summary>
    private sealed class TestRefundDecision : IRefundDecisionService, IChargedGasFeeResolver
    {
        private int _decisions;

        public bool Refuses { get; set; }
        public Func<Task>? OnDecide { get; set; }
        public int Decisions => _decisions;

        public async Task<RefundDecision> ResolveBuyerRefundAsync(
            BlockchainNetwork network, decimal totalPaid, decimal gasFee, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _decisions);
            var refuses = Refuses;
            if (OnDecide is { } callback) await callback();
            return new RefundDecision(
                refuses ? RefundOutcome.Block : RefundOutcome.Refund,
                NetRefund: totalPaid - gasFee, Threshold: 2 * gasFee, gasFee, totalPaid,
                refuses ? RefundBlockedReason.BelowMinimumThreshold : null);
        }

        public Task<RefundDecision> ResolveOverpaymentRefundAsync(
            BlockchainNetwork network, decimal expected, decimal received, decimal gasFee, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<decimal> ResolveSellerPayoutAsync(
            BlockchainNetwork network, decimal price, decimal commissionAmount, decimal gasFee, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        private static Task<ResolvedGasFee> Fee() => Task.FromResult(new ResolvedGasFee(0.5m, GasFeeSource.RuntimeEstimate));

        public Task<ResolvedGasFee> ResolveRefundFeeAsync(
            BlockchainNetwork network, string? fromDepositAddress, string toAddress, decimal amount,
            StablecoinType token, CancellationToken cancellationToken) => Fee();

        public Task<ResolvedGasFee> ResolveHotWalletRefundFeeAsync(
            BlockchainNetwork network, string toAddress, decimal amount, StablecoinType token,
            CancellationToken cancellationToken) => Fee();

        public Task<ResolvedGasFee> ResolvePayoutFeeAsync(
            BlockchainNetwork network, string toAddress, decimal amount, StablecoinType token,
            CancellationToken cancellationToken) => Fee();
    }
}
