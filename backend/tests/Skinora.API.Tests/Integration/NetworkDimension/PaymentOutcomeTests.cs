using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Skinora.Notifications.Application.EventHandlers;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Notifications;
using Skinora.Shared.Outbox;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T176 (⚠ PARA) — 05 §12.7 hâl tablosu P2P'de: kesinleşen her ödeme satırı
/// kalıcı bir sonuç alır, sonucu olan satır bir daha işlenmez. Zamana bakan
/// hâller T199'dadır.
/// </summary>
public class PaymentOutcomeTests : PaymentOutcomeScenario
{
    private const decimal Partial = 20m;

    // ---------------- hâl tablosu ----------------

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Full_Payment_Is_Accepted_And_Asks_No_Refund_Fee(BlockchainNetwork network)
    {
        var deposit = await SeedAwaitingPaymentAsync(network);

        var payment = await PayAsync(deposit, Expected);

        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(payment));
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
        Assert.Equal(0, Fees.Calls);
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task The_Second_Of_Two_Full_Payments_Goes_Back_Whole(BlockchainNetwork network)
    {
        var deposit = await SeedAwaitingPaymentAsync(network);

        var first = await PayAsync(deposit, Expected);
        var second = await PayAsync(deposit, Expected);

        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(first));
        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(second));
        var refund = Assert.Single(await RefundsAsync(deposit.TransactionId));
        Assert.Equal((BlockchainTransactionType.EXCESS_REFUND, 50.5m, (Guid?)second),
            (refund.Type, refund.Amount, refund.RefundSourcePaymentId));
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
    }

    [Fact]
    public async Task A_Partial_Payment_Goes_Back_And_The_Full_One_After_It_Is_Accepted()
    {
        var deposit = await SeedAwaitingPaymentAsync();

        var partial = await PayAsync(deposit, Partial);
        var full = await PayAsync(deposit, Expected);

        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(partial));
        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(full));
        var refund = Assert.Single(await RefundsAsync(deposit.TransactionId));
        Assert.Equal((BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 19.5m, (Guid?)partial),
            (refund.Type, refund.Amount, refund.RefundSourcePaymentId));
    }

    [Fact]
    public async Task A_Payment_Below_The_Refund_Minimum_Is_Blocked_Once_And_Does_Not_Stop_The_Full_One()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var small = await PayAsync(deposit, BelowThreshold);
        var full = await PayAsync(deposit, Expected);

        Assert.Equal(PaymentOutcome.REFUND_BLOCKED, await OutcomeAsync(small));
        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(full));
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
        Assert.Equal(1, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
    }

    [Fact]
    public async Task A_Blocked_Payment_Is_Never_Weighed_Again_And_Does_Not_Stop_The_Cancel()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var hash = await DetectAsync(deposit, BelowThreshold);
        await ConfirmAsync(deposit, hash);

        // Aynı bildirim yeniden, adım yeniden, tarama iki tur, bir gün sonra bir daha.
        Assert.Equal(BlockchainWebhookResult.Idempotent, await ConfirmAsync(deposit, hash));
        await RunStepAsync(deposit.TransactionId);
        await ScanAsync();
        await ScanAsync();
        await CancelByAdminAsync(deposit.TransactionId);
        Clock.Advance(TimeSpan.FromHours(25));
        await ScanAsync();
        await ReportLateAsync(deposit, hash, BelowThreshold);

        Assert.Equal(PaymentOutcome.REFUND_BLOCKED, await OutcomeAsync(await RowIdAsync(hash)));
        Assert.Equal(1, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
        Assert.Single(await EventsAsync<RefundBlockedAdminAlertEvent>(deposit.TransactionId));
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
        Assert.Equal(TransactionStatus.CANCELLED_ADMIN, (await TransactionAsync(deposit.TransactionId)).Status);
    }

    [Theory]
    [InlineData(60, 1, 0)]
    [InlineData(52.2, 0, 1)]
    public async Task The_Excess_Of_One_Transfer_Goes_Back_Or_Raises_One_Alarm(double paid, int refunds, int alarms)
    {
        var deposit = await SeedAwaitingPaymentAsync();

        var payment = await PayAsync(deposit, (decimal)paid);

        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(payment));
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
        var rows = await RefundsAsync(deposit.TransactionId);
        Assert.Equal(refunds, rows.Count);
        Assert.All(rows, r => Assert.Equal(
            (BlockchainTransactionType.EXCESS_REFUND, 8.5m, (Guid?)payment), (r.Type, r.Amount, r.RefundSourcePaymentId)));
        Assert.Equal(alarms, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
    }

    [Fact]
    public async Task A_Payment_Without_A_Refund_Address_Is_Blocked_With_One_Alarm()
    {
        var deposit = await SeedAwaitingPaymentAsync(customise: t => t.BuyerRefundAddress = null);

        var payment = await PayAsync(deposit, Partial);
        await ScanAsync();

        Assert.Equal(PaymentOutcome.REFUND_BLOCKED, await OutcomeAsync(payment));
        Assert.Equal(1, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
    }

    // ---------------- tutma ----------------

    [Fact]
    public async Task During_A_Hold_No_Payment_Is_Decided_And_The_Release_Decides_Them_In_Order()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await HoldAsync(deposit.TransactionId);
        // Önce görülen ödeme sonra kesinleşir: sırayı kayıt anı belirler.
        var firstHash = await DetectAsync(deposit, 60m);
        var second = await PayAsync(deposit, Expected);
        var partial = await PayAsync(deposit, Partial);
        await ConfirmAsync(deposit, firstHash);
        var first = await RowIdAsync(firstHash);
        await ScanAsync();

        foreach (var id in new[] { first, second, partial }) Assert.Null(await OutcomeAsync(id));
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
        Assert.Equal(0, await CountAuditAsync(AuditAction.REFUND_BLOCKED));

        var released = await ReleaseAsync(deposit.TransactionId);

        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, released.Body!.Status);
        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(first));
        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(second));
        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(partial));
        Assert.Equal(
            new[] { (first, 8.5m), (second, 50.5m), (partial, 19.5m) }.Order(),
            (await RefundsAsync(deposit.TransactionId)).Select(r => (r.RefundSourcePaymentId!.Value, r.Amount)).Order());
    }

    [Fact]
    public async Task A_Second_Payment_During_A_Hold_Of_A_Paid_Transaction_Waits_For_The_Release()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await PayAsync(deposit, Expected);
        await HoldAsync(deposit.TransactionId);
        var second = await PayAsync(deposit, Expected);
        Assert.Null(await OutcomeAsync(second));
        Assert.Empty(await RefundsAsync(deposit.TransactionId));

        await ReleaseAsync(deposit.TransactionId);

        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(second));
        Assert.Equal(second, Assert.Single(await RefundsAsync(deposit.TransactionId)).RefundSourcePaymentId);
    }

    [Fact]
    public async Task A_Wrong_Token_Is_Refunded_During_A_Hold_As_Before()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await HoldAsync(deposit.TransactionId);
        var hash = Hash(deposit.Network);
        await using (var ctx = CreateContext())
        {
            Assert.Equal(BlockchainWebhookResult.Applied, await Webhooks(ctx).HandleWrongTokenIncomingAsync(
                Envelope(deposit, new WrongTokenIncomingData
                {
                    PaymentAddressId = deposit.Id,
                    TransactionId = deposit.TransactionId,
                    TxHash = hash,
                    EventIndex = 0,
                    FromAddress = Sender(deposit),
                    ToAddress = deposit.Address,
                    ActualContractAddress = KnownStablecoinContracts.Usdc,
                    ActualTokenSymbol = "USDC",
                    Amount = Wire(Partial),
                }), "t176", CancellationToken.None));
        }

        var refund = Assert.Single(await RefundsAsync(deposit.TransactionId));
        Assert.Equal((BlockchainTransactionType.WRONG_TOKEN_REFUND, (Guid?)await RowIdAsync(hash)),
            (refund.Type, refund.RefundSourcePaymentId));
        // Yanlış token satırı ödeme değildir: sonuç almaz, yeniden de işlenmez.
        Assert.Null(await OutcomeAsync(refund.RefundSourcePaymentId!.Value));
        await ReleaseAsync(deposit.TransactionId);
        Assert.Single(await RefundsAsync(deposit.TransactionId));
    }

    // ---------------- yönetici iptali ----------------

    [Fact]
    public async Task An_Ordinary_Cancel_Refunds_The_Accepted_Payment_Once_With_The_Same_Amount_As_Before()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var accepted = await PayAsync(deposit, 60m);
        var second = await PayAsync(deposit, Expected);

        var outcome = await CancelByAdminAsync(deposit.TransactionId);
        await DeliverRefundRequestsAsync(deposit.TransactionId);
        await DeliverRefundRequestsAsync(deposit.TransactionId);
        await ScanAsync();

        Assert.True(outcome.Body!.PaymentRefunded);
        Assert.Equal(
            new[]
            {
                (BlockchainTransactionType.BUYER_REFUND, accepted, 50.5m),
                (BlockchainTransactionType.EXCESS_REFUND, accepted, 8.5m),
                (BlockchainTransactionType.EXCESS_REFUND, second, 50.5m),
            }.Order(),
            (await RefundsAsync(deposit.TransactionId))
                .Select(r => (r.Type, r.RefundSourcePaymentId!.Value, r.Amount)).Order());
    }

    [Fact]
    public async Task A_Cancel_After_A_Hold_Refunds_Accepted_And_Undecided_Payments_Row_By_Row()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var accepted = await PayAsync(deposit, Expected);
        await HoldAsync(deposit.TransactionId);
        var second = await PayAsync(deposit, Partial);
        var small = await PayAsync(deposit, BelowThreshold);

        var outcome = await ReleaseAsync(deposit.TransactionId, EmergencyHoldReleaseAction.CANCEL);
        await DeliverRefundRequestsAsync(deposit.TransactionId);

        Assert.True(outcome.Body!.PaymentRefunded);
        Assert.Equal(PaymentOutcome.REFUND_BLOCKED, await OutcomeAsync(small));
        Assert.Equal(1, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
        Assert.Equal(
            new[]
            {
                (BlockchainTransactionType.BUYER_REFUND, accepted, 50.5m),
                (BlockchainTransactionType.LATE_PAYMENT_REFUND, second, 19.5m),
            }.Order(),
            (await RefundsAsync(deposit.TransactionId))
                .Select(r => (r.Type, r.RefundSourcePaymentId!.Value, r.Amount)).Order());
    }

    [Fact]
    public async Task An_Undecided_Payment_Is_Refunded_When_A_Transaction_Waiting_For_Payment_Is_Cancelled()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await SeedUndecidedAsync(deposit, Expected);

        var outcome = await CancelByAdminAsync(deposit.TransactionId);

        Assert.True(outcome.Body!.PaymentRefunded);
        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(payment));
        var refund = Assert.Single(await RefundsAsync(deposit.TransactionId));
        Assert.Equal((BlockchainTransactionType.LATE_PAYMENT_REFUND, 50.5m), (refund.Type, refund.Amount));
    }

    [Fact]
    public async Task A_Cancel_Of_An_Unpaid_Transaction_Still_Reports_No_Refund()
    {
        var deposit = await SeedAwaitingPaymentAsync();

        var outcome = await CancelByAdminAsync(deposit.TransactionId);

        Assert.False(outcome.Body!.PaymentRefunded);
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
    }

    [Fact]
    public async Task The_Scan_Finishes_What_A_Crash_After_The_Cancel_Left_Behind()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await SeedUndecidedAsync(deposit, Expected);
        await using (var ctx = CreateContext())
        {
            await Admins(ctx, withStep: false).CancelAsync(
                Admin.Id, deposit.TransactionId, new AdminCancelTransactionRequest("Yönetici iptali denemesi."),
                null, CancellationToken.None);
        }
        Assert.Null(await OutcomeAsync(payment));

        await ScanAsync();
        await ScanAsync();

        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(payment));
        Assert.Single(await RefundsAsync(deposit.TransactionId));
    }

    // ---------------- süre dolması ----------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_Undecided_Payment_Is_Decided_Before_The_Payment_Window_Closes(bool scanner)
    {
        var paid = await SeedAwaitingPaymentAsync();
        await SeedUndecidedAsync(paid, Expected);
        var partly = await SeedAwaitingPaymentAsync();
        await SeedUndecidedAsync(partly, Partial);
        Clock.Advance(TimeSpan.FromHours(2));

        if (scanner)
        {
            await ScanAsync();
        }
        else
        {
            await RunPaymentTimeoutAsync(paid.TransactionId);
            await RunPaymentTimeoutAsync(partly.TransactionId);
        }

        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(paid.TransactionId)).Status);
        Assert.Empty(await RefundsAsync(paid.TransactionId));
        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, (await TransactionAsync(partly.TransactionId)).Status);
        Assert.Equal(19.5m, Assert.Single(await RefundsAsync(partly.TransactionId)).Amount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Transaction_Whose_Payment_Cannot_Be_Decided_Is_Not_Cancelled_As_Unpaid(bool scanner)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await SeedUndecidedAsync(deposit, Expected);
        Clock.Advance(TimeSpan.FromHours(2));

        await using (var ctx = CreateContext())
        {
            if (scanner) await Scanner(ctx, withStep: false).ScanAndRescheduleAsync();
            else await Timeouts(ctx, withStep: false).ExecutePaymentTimeoutAsync(deposit.TransactionId);
        }

        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, (await TransactionAsync(deposit.TransactionId)).Status);
    }

    // ---------------- geç bildirim ----------------

    [Theory]
    [InlineData(51, 1, 0)]
    [InlineData(1.2, 0, 1)]
    public async Task A_Late_Report_Is_Decided_Once_Whether_Or_Not_The_Row_Was_Seen_Before(
        double amount, int refunds, int alarms)
    {
        foreach (var seenBefore in new[] { true, false })
        {
            var deposit = await SeedAwaitingPaymentAsync();
            var hash = seenBefore ? await DetectAsync(deposit, (decimal)amount) : Hash(deposit.Network);
            await CancelByAdminAsync(deposit.TransactionId);
            var alarmsBefore = await CountAuditAsync(AuditAction.REFUND_BLOCKED);

            Assert.Equal(BlockchainWebhookResult.Applied, await ReportLateAsync(deposit, hash, (decimal)amount));
            Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportLateAsync(deposit, hash, (decimal)amount));

            Assert.Equal(refunds, (await RefundsAsync(deposit.TransactionId)).Count);
            Assert.Equal(alarms, await CountAuditAsync(AuditAction.REFUND_BLOCKED) - alarmsBefore);
            Assert.Equal(
                refunds == 1 ? PaymentOutcome.REFUND_QUEUED : PaymentOutcome.REFUND_BLOCKED,
                await OutcomeAsync(await RowIdAsync(hash)));
        }
    }

    // ---------------- kaynağı bilinmeyen eski iade ----------------

    [Fact]
    public async Task A_Transaction_With_A_Refund_Of_Unknown_Source_Opens_No_Refund_On_Its_Own()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var accepted = await PayAsync(deposit, Expected);
        await PayAsync(deposit, Expected);
        await using (var ctx = CreateContext())
        {
            await ctx.Set<BlockchainTransaction>()
                .Where(b => b.TransactionId == deposit.TransactionId && b.Type == BlockchainTransactionType.EXCESS_REFUND)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.RefundSourcePaymentId, (Guid?)null));
        }

        var third = await PayAsync(deposit, Expected);
        await CancelByAdminAsync(deposit.TransactionId);
        await DeliverRefundRequestsAsync(deposit.TransactionId);

        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(accepted));
        Assert.Equal(PaymentOutcome.REFUND_BLOCKED, await OutcomeAsync(third));
        Assert.Single(await RefundsAsync(deposit.TransactionId));
        Assert.Equal(
            [RefundBlockedReason.RefundSourceUnknown, RefundBlockedReason.RefundSourceUnknown],
            (await EventsAsync<RefundBlockedAdminAlertEvent>(deposit.TransactionId)).Select(e => e.Reason));
    }

    // ---------------- geçişten sonra eski sürüm çalıştıysa ----------------

    [Theory]
    [InlineData(TransactionStatus.PAYMENT_RECEIVED)]
    [InlineData(TransactionStatus.CANCELLED_ADMIN)]
    public async Task A_Payment_The_Old_Version_Accepted_After_The_Migration_Is_Not_Refunded_As_A_Second_One(
        TransactionStatus status)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        // Tutma yüzünden işlenmemiş ilk ödeme, sonra eski sürümün kabul ettiği ikincisi: ikisinin de sonucu boş.
        var lost = await SeedUndecidedAsync(deposit, Expected);
        var accepted = await SeedUndecidedAsync(deposit, 60m);
        var paidAt = Clock.GetUtcNow().UtcDateTime;
        await using (var ctx = CreateContext())
        {
            await ctx.Set<Transaction>().Where(t => t.Id == deposit.TransactionId).ExecuteUpdateAsync(u => u
                .SetProperty(t => t.Status, status)
                .SetProperty(t => t.PaymentReceivedAt, paidAt)
                .SetProperty(t => t.CancelledAt, status == TransactionStatus.CANCELLED_ADMIN ? paidAt : null)
                .SetProperty(t => t.CancelledBy, status == TransactionStatus.CANCELLED_ADMIN ? CancelledByType.ADMIN : null)
                .SetProperty(t => t.CancelReason, status == TransactionStatus.CANCELLED_ADMIN ? "Eski sürümün iptali." : null));
        }
        Clock.Advance(TimeSpan.FromMinutes(1));

        await ScanAsync();
        await ScanAsync();

        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(accepted));
        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(lost));
        Assert.Equal(lost, Assert.Single(await RefundsAsync(deposit.TransactionId)).RefundSourcePaymentId);
        Assert.Equal(status, (await TransactionAsync(deposit.TransactionId)).Status);
    }

    // ---------------- ağ ücreti kilitten önce ----------------

    [Fact]
    public async Task The_Refund_Fee_Is_Asked_While_The_Transaction_Row_Is_Not_Locked()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var asked = 0;
        Fees.OnEstimate = async () =>
        {
            asked++;
            await using var other = CreateContext();
            other.Database.SetCommandTimeout(3);
            Assert.Equal(1, await other.Set<Transaction>().Where(t => t.Id == deposit.TransactionId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.UpdatedAt, t => t.UpdatedAt)));
        };

        await PayAsync(deposit, Partial);
        await PayAsync(deposit, 60m);

        Assert.Equal(2, asked);
        Assert.Equal(2, (await RefundsAsync(deposit.TransactionId)).Count);
    }

    [Fact]
    public async Task A_Refund_That_Turns_Out_Necessary_Under_The_Lock_Goes_Back_For_The_Fee()
    {
        // Tam ödeme: ücret sorulmaz. Kilitten hemen önce işlem iptal olur, ödeme artık iade edilmelidir.
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await SeedUndecidedAsync(deposit, Expected);
        await using var ctx = CreateContext();
        var validation = new InterposedValidation(Validation(ctx), async () =>
        {
            await using var other = CreateContext();
            await Admins(other, withStep: false).CancelAsync(
                Admin.Id, deposit.TransactionId, new AdminCancelTransactionRequest("Yönetici iptali denemesi."),
                null, CancellationToken.None);
        });

        var run = await new PaymentOutcomeProcessor(ctx, validation, NullLogger<PaymentOutcomeProcessor>.Instance)
            .ProcessTransactionAsync(deposit.TransactionId, "t176", CancellationToken.None);

        Assert.Equal(new PaymentOutcomeRun(1, 0), run);
        Assert.Equal([AmountValidationOutcome.RefundFeeRequired, AmountValidationOutcome.LatePaymentRefundQueued],
            validation.Outcomes);
        // İkinci tur ücreti koşulsuz sorar: iade gerektiği kilit altında görüldü.
        Assert.Equal([true, false], validation.OnlyIfRefundExpected);
        Assert.Equal(1, Fees.Calls);
        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(payment));
        Assert.Equal(TransactionStatus.CANCELLED_ADMIN, (await TransactionAsync(deposit.TransactionId)).Status);
        Assert.Single(await RefundsAsync(deposit.TransactionId));
    }

    // ---------------- kabul edilmiş ödeme satırı yoksa ----------------

    [Fact]
    public async Task P2P_Refund_Without_An_Accepted_Payment_Keeps_Todays_Amount_And_Raises_A_Money_Alarm()
    {
        var request = await SeedPaidWithoutPaymentRowAsync();

        await using (var ctx = CreateContext())
            await RefundConsumer(ctx).Handle(request, CancellationToken.None);
        var alarms = await RaiseAlarmsAsync(request);

        var refund = Assert.Single(await RefundsAsync(request.TransactionId));
        Assert.Equal((BlockchainTransactionType.BUYER_REFUND, 50.5m, (Guid?)null),
            (refund.Type, refund.Amount, refund.RefundSourcePaymentId));
        Assert.Equal(["notifications.refund-without-accepted-payment-admin"], alarms.Kinds);
        var notification = Assert.Single(alarms.Requests);
        Assert.Equal((Admin.Id, NotificationType.ADMIN_PAYMENT_FAILURE, "REFUND_WITHOUT_ACCEPTED_PAYMENT"),
            (notification.UserId, notification.Type, notification.Parameters["ErrorCode"]));
        // Alarm iade tüketicisinin "iade engellendi" yolundan gitmez.
        Assert.Equal(0, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
    }

    [Fact]
    public async Task Marketplace_Refund_Without_An_Accepted_Payment_Is_Not_Opened_And_Raises_A_Money_Alarm()
    {
        var request = await SeedPaidWithoutPaymentRowAsync();

        await using (var ctx = CreateContext())
            await RefundConsumer(ctx).HandleAsync(request, requiresAcceptedPayment: true, CancellationToken.None);
        var alarms = await RaiseAlarmsAsync(request);

        Assert.Empty(await RefundsAsync(request.TransactionId));
        Assert.Single(alarms.Kinds);
        Assert.Single(alarms.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Refund_With_An_Accepted_Payment_Raises_No_Alarm_In_Either_Channel(bool requiresAcceptedPayment)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await PayAsync(deposit, Expected);
        await CancelByAdminAsync(deposit.TransactionId);
        var request = Assert.Single(await EventsAsync<PaymentRefundToBuyerRequestedEvent>(deposit.TransactionId));

        await using (var ctx = CreateContext())
            await RefundConsumer(ctx).HandleAsync(request, requiresAcceptedPayment, CancellationToken.None);
        var alarms = await RaiseAlarmsAsync(request);

        Assert.Equal(payment, Assert.Single(await RefundsAsync(deposit.TransactionId)).RefundSourcePaymentId);
        Assert.Empty(alarms.Kinds);
        Assert.Empty(alarms.Requests);
    }

    private async Task<PaymentRefundToBuyerRequestedEvent> SeedPaidWithoutPaymentRowAsync()
    {
        var deposit = await SeedAwaitingPaymentAsync(
            status: TransactionStatus.PAYMENT_RECEIVED,
            customise: t => t.PaymentReceivedAt = Start.UtcDateTime);
        await CancelByAdminAsync(deposit.TransactionId);
        return Assert.Single(await EventsAsync<PaymentRefundToBuyerRequestedEvent>(deposit.TransactionId));
    }

    private sealed record RaisedAlarms(List<string> Kinds, List<NotificationRequest> Requests);

    private async Task<RaisedAlarms> RaiseAlarmsAsync(PaymentRefundToBuyerRequestedEvent request)
    {
        var raised = new RaisedAlarms([], []);
        var observer = new Mock<IAdminMoneyAlarmObserver>();
        observer.Setup(o => o.Raised(It.IsAny<string>())).Callback<string>(raised.Kinds.Add);
        var dispatcher = new Mock<INotificationDispatcher>();
        dispatcher.Setup(d => d.DispatchAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<NotificationRequest, CancellationToken>((r, _) => raised.Requests.Add(r));
        var admins = new Mock<IAdminRecipientResolver>();
        admins.Setup(a => a.GetAdminUserIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Admin.Id]);
        await using var ctx = CreateContext();
        await new RefundWithoutAcceptedPaymentAdminNotificationConsumer(
                ctx, dispatcher.Object, Mock.Of<IProcessedEventStore>(), admins.Object, observer.Object,
                NullLogger<RefundWithoutAcceptedPaymentAdminNotificationConsumer>.Instance)
            .Handle(request, CancellationToken.None);
        return raised;
    }

    /// <summary>Gerçek doğrulama; ilk ücret sorusu bittikten sonra, kilitten önce araya girer.</summary>
    private sealed class InterposedValidation(IAmountValidationService inner, Func<Task> afterFirstQuote)
        : IAmountValidationService
    {
        private Func<Task>? _afterFirstQuote = afterFirstQuote;

        public List<AmountValidationOutcome> Outcomes { get; } = [];

        public List<bool> OnlyIfRefundExpected { get; } = [];

        public async Task<decimal?> QuoteRefundFeeAsync(
            BlockchainTransaction payment, bool onlyIfRefundExpected, CancellationToken cancellationToken)
        {
            OnlyIfRefundExpected.Add(onlyIfRefundExpected);
            var quote = await inner.QuoteRefundFeeAsync(payment, onlyIfRefundExpected, cancellationToken);
            if (Interlocked.Exchange(ref _afterFirstQuote, null) is { } interpose) await interpose();
            return quote;
        }

        public async Task<PaymentDecision> DecidePaymentAsync(
            BlockchainTransaction payment, decimal? preparedRefundFee, string correlationId,
            CancellationToken cancellationToken)
        {
            var decision = await inner.DecidePaymentAsync(payment, preparedRefundFee, correlationId, cancellationToken);
            Outcomes.Add(decision.Outcome);
            return decision;
        }

        public void DeleteEndedJobs(Guid transactionId, IReadOnlyList<string> jobIds) =>
            inner.DeleteEndedJobs(transactionId, jobIds);

        public Task RaiseUndecidedPaymentAlertAsync(BlockchainTransaction payment, CancellationToken cancellationToken) =>
            inner.RaiseUndecidedPaymentAlertAsync(payment, cancellationToken);

        public Task<AmountValidationOutcome> ValidateConfirmedBuyerPaymentAsync(
            BlockchainTransaction confirmedPayment, string correlationId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AmountValidationOutcome> ValidateWrongTokenIncomingAsync(
            BlockchainTransaction wrongTokenIncoming, string correlationId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AmountValidationOutcome> ValidateLatePaymentDetectedAsync(
            BlockchainTransaction latePayment, string correlationId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
