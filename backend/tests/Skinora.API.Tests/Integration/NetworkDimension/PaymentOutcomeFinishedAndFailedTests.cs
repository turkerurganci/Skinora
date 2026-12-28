using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Skinora.API.Outbox;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T176 (⚠ PARA), doğrulama tur 1 bulguları — bitmiş işleme gelen ödeme, karar
/// verilemeyen ödemenin tek alarmı, iptal cevabının doğruluğu, yinelenen
/// webhook'un kararı ve yarışı kaybeden yönetici işleminin 409'u.
/// </summary>
public class PaymentOutcomeFinishedAndFailedTests : PaymentOutcomeScenario
{
    private const int RunsBeforeAlarm = PaymentOutcomeProcessor.FailedRunsBeforeAlarm;

    // ---------------- bitmiş işleme gelen ödeme (02 §4.4, 05 §12.7) ----------------

    [Theory]
    [CombinatorialStatuses]
    public async Task A_Payment_For_A_Finished_Transaction_Goes_Back_As_A_Late_Payment(
        TransactionStatus finished, BlockchainNetwork network)
    {
        var deposit = await SeedAwaitingPaymentAsync(network);
        var accepted = await PayAsync(deposit, Expected);
        var payout = await FinishAsync(deposit, finished);

        var hash = Hash(network);
        Assert.Equal(BlockchainWebhookResult.Applied, await ReportLateAsync(deposit, hash, Expected));
        var late = await RowIdAsync(hash);
        await ScanAsync();

        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(late));
        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(accepted));
        // Yalnız yeni gelen para döner: tek iade, onun tutarı ve alıcının iade adresi.
        var refund = Assert.Single(await RefundsAsync(deposit.TransactionId));
        Assert.Equal(
            (BlockchainTransactionType.LATE_PAYMENT_REFUND, 50.5m, (Guid?)late,
                network == BlockchainNetwork.TRON ? TronBuyer : EvmBuyer),
            (refund.Type, refund.Amount, refund.RefundSourcePaymentId, refund.ToAddress));
        Assert.Single(await EventsAsync<LatePaymentRefundRequestedEvent>(deposit.TransactionId));
        Assert.Empty(await EventsAsync<BuyerPaymentExcessRefundedEvent>(deposit.TransactionId));
        Assert.Equal(finished, (await TransactionAsync(deposit.TransactionId)).Status);

        // T172t: gitmiş satıcı ödemesi bu iadeyi durdurmaz, iade de ona dokunmaz.
        Assert.Null((await ApproveAsync(refund.Id)).Error);
        await DispatchAsync();
        Assert.Equal((refund.Id, 50.5m),
            Assert.Single(Chain.Sent.Select(s => (s.BlockchainTransactionId, s.Amount))));
        if (payout is { } id)
            Assert.Equal(BlockchainTransactionStatus.CONFIRMED, (await ReloadRowAsync(id)).Status);
    }

    /// <summary>İşlemi verilen bitmiş duruma getirir; tamamlanmışta satıcı ödemesi zincirde onaylıdır.</summary>
    private async Task<Guid?> FinishAsync(PaymentAddress deposit, TransactionStatus finished)
    {
        var now = Clock.GetUtcNow().UtcDateTime;
        var cancelled = TransactionStatusSets.Cancelled.Contains(finished);
        CancelledByType? cancelledBy = cancelled ? CancelledByType.ADMIN : null;
        var reason = cancelled ? "T176 bitmiş işlem" : null;
        DateTime? cancelledAt = cancelled ? now : null;
        await using (var ctx = CreateContext())
        {
            Assert.Equal(1, await ctx.Set<Transaction>().Where(t => t.Id == deposit.TransactionId)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(t => t.Status, finished)
                    .SetProperty(t => t.CancelledBy, cancelledBy)
                    .SetProperty(t => t.CancelReason, reason)
                    .SetProperty(t => t.CancelledAt, cancelledAt)));
        }
        Clock.Advance(TimeSpan.FromMinutes(1));
        if (finished != TransactionStatus.COMPLETED) return null;

        var payout = await SeedPayoutAsync(await TransactionAsync(deposit.TransactionId), p =>
        {
            p.TxHash = Hash(deposit.Network);
            p.FromAddress = Sender(deposit);
            p.Status = BlockchainTransactionStatus.CONFIRMED;
            p.ConfirmationCount = 20;
            p.BlockNumber = 200;
            p.ConfirmedAt = now;
        });
        return payout.Id;
    }

    private sealed class CombinatorialStatusesAttribute : Xunit.Sdk.DataAttribute
    {
        // TransactionStatusSets.Terminal değil, elle: küme daralırsa test de daralmasın.
        private static readonly TransactionStatus[] Finished =
        [
            TransactionStatus.COMPLETED, TransactionStatus.REFUNDED,
            TransactionStatus.CANCELLED_TIMEOUT, TransactionStatus.CANCELLED_SELLER,
            TransactionStatus.CANCELLED_BUYER, TransactionStatus.CANCELLED_ADMIN,
        ];

        public override IEnumerable<object[]> GetData(System.Reflection.MethodInfo testMethod) =>
            from status in Finished
            from network in new[] { BlockchainNetwork.TRON, BlockchainNetwork.ETHEREUM }
            select new object[] { status, network };
    }

    // ---------------- karar verilemeyen ödeme: tek alarm ----------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Payment_That_Stays_Undecidable_Raises_One_Alarm_And_Is_Still_Tried(bool feeFails)
    {
        var (deposit, payment) = await SeedUndecidableAsync(feeFails);

        for (var i = 1; i < RunsBeforeAlarm; i++) await ScanAsync();
        Assert.Equal(0, await CountAuditAsync(AuditAction.REFUND_BLOCKED));

        await ScanAsync();
        await AssertOneAlarmAsync(deposit);
        for (var i = 0; i < RunsBeforeAlarm + 2; i++) await ScanAsync();
        await AssertOneAlarmAsync(deposit);

        // Engel kalkınca aynı satır işlenir; alarm yinelenmez.
        Assert.Null(await OutcomeAsync(payment));
        await RemoveObstacleAsync(deposit);
        await ScanAsync();
        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(payment));
        Assert.Equal(19.5m, Assert.Single(await RefundsAsync(deposit.TransactionId)).Amount);
        await AssertOneAlarmAsync(deposit);
    }

    [Fact]
    public async Task Two_Runs_At_Once_On_The_Last_Try_Raise_One_Alarm()
    {
        var (deposit, payment) = await SeedUndecidableAsync(feeFails: false);
        await using (var ctx = CreateContext())
        {
            await ctx.Set<BlockchainTransaction>().Where(b => b.Id == payment)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.RetryCount, RunsBeforeAlarm - 1));
        }
        // Alarmı yazan tur commit etmeden bekler; öteki o sırada saymaya gelir.
        OnBlockedAlert = () => Task.Delay(1500);

        await Task.WhenAll(RunStepAsync(deposit.TransactionId), RunStepAsync(deposit.TransactionId));

        await AssertOneAlarmAsync(deposit);
    }

    [Theory]
    [InlineData(1205)]
    [InlineData(-2)]
    public async Task A_Passing_Failure_Raises_No_Alarm(int sqlError)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await SeedUndecidedAsync(deposit, 20m);
        // Bir turun bütün denemeleri düşer (1205'te tur kendi içinde de yeniden dener).
        Fees.OnEstimate = () => throw NewSqlException(sqlError);
        await ScanAsync();
        Assert.Null(await OutcomeAsync(payment));

        Fees.OnEstimate = null;
        await ScanAsync();

        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(payment));
        Assert.Equal(0, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
        Assert.Empty(await EventsAsync<RefundBlockedAdminAlertEvent>(deposit.TransactionId));
    }

    [Fact]
    public async Task A_Fee_Estimate_That_Times_Out_Counts_As_A_Failed_Run()
    {
        // HttpClient zaman aşımını TaskCanceledException olarak verir; çağıran iptal etmemiştir.
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await SeedUndecidedAsync(deposit, 20m);
        Fees.OnEstimate = () => throw new TaskCanceledException("Zaman aşımı.", new TimeoutException());

        for (var i = 1; i < RunsBeforeAlarm; i++) await ScanAsync();
        Assert.Equal(0, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
        for (var i = 0; i < 3; i++) await ScanAsync();

        await AssertOneAlarmAsync(deposit);
        Assert.Equal(RunsBeforeAlarm, (await ReloadRowAsync(payment)).RetryCount);
    }

    [Fact]
    public async Task A_Run_Cancelled_By_Its_Caller_Is_Not_Counted_As_Failed()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await SeedUndecidedAsync(deposit, 20m);
        using var caller = new CancellationTokenSource();
        Fees.OnEstimate = () =>
        {
            caller.Cancel();
            throw new OperationCanceledException(caller.Token);
        };

        await using var ctx = CreateContext();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Step(ctx).ProcessTransactionAsync(deposit.TransactionId, "t176", caller.Token));

        Assert.Equal(0, (await ReloadRowAsync(payment)).RetryCount);
        Assert.Null(await OutcomeAsync(payment));
    }

    [Fact]
    public async Task An_Alarm_That_Cannot_Be_Written_Takes_Its_Count_Back()
    {
        var (deposit, payment) = await SeedUndecidableAsync(feeFails: false);
        for (var i = 1; i < RunsBeforeAlarm; i++) await ScanAsync();

        // Sayaç ile alarm tek veritabanı işlemidir: alarm yazılamazsa sayaç da ilerlemez, alarm kaybolmaz.
        OnBlockedAlert = () => throw new InvalidOperationException("Alarm yazılamadı.");
        await ScanAsync();
        Assert.Equal(RunsBeforeAlarm - 1, (await ReloadRowAsync(payment)).RetryCount);
        Assert.Equal(0, await CountAuditAsync(AuditAction.REFUND_BLOCKED));

        OnBlockedAlert = null;
        await ScanAsync();
        await AssertOneAlarmAsync(deposit);
    }

    [Fact]
    public async Task A_Payment_Waiting_In_A_Hold_Is_Not_Counted_As_Failed()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await HoldAsync(deposit.TransactionId);
        var payment = await PayAsync(deposit, 20m);

        for (var i = 0; i < RunsBeforeAlarm + 1; i++) await ScanAsync();

        Assert.Equal(0, (await ReloadRowAsync(payment)).RetryCount);
        Assert.Equal(0, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
    }

    // ---------------- iptal cevabı ----------------

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_Cancel_Does_Not_Report_A_Refund_That_Was_Not_Opened(bool feeFails, bool fromHold)
    {
        var (deposit, payment) = await SeedUndecidableAsync(feeFails);

        Assert.False(await CancelAndReadAnswerAsync(deposit, fromHold));

        Assert.Null(await OutcomeAsync(payment));
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
        Assert.Contains("\"PaymentRefunded\":false", await CancelAuditAsync(deposit));
        Assert.Contains("\"HadUndecidedPayment\":true", await CancelAuditAsync(deposit));

        // Sonradan açılan iade kaybolmaz: engel kalkınca tarama açar.
        await RemoveObstacleAsync(deposit);
        await ScanAsync();
        Assert.Single(await RefundsAsync(deposit.TransactionId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Cancel_Does_Not_Report_A_Refund_When_The_Payment_Is_Below_The_Minimum(bool fromHold)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await SeedUndecidedAsync(deposit, BelowThreshold);

        Assert.False(await CancelAndReadAnswerAsync(deposit, fromHold));

        Assert.Empty(await RefundsAsync(deposit.TransactionId));
        Assert.Equal(1, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Cancel_Does_Not_Report_The_Refund_Of_An_Earlier_Rejected_Payment(bool fromHold)
    {
        // Eksik ödeme iptalden önce iade edildi; iptal yeni bir iade açmaz.
        var deposit = await SeedAwaitingPaymentAsync();
        await PayAsync(deposit, 20m);

        Assert.False(await CancelAndReadAnswerAsync(deposit, fromHold));

        Assert.Single(await RefundsAsync(deposit.TransactionId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Cancel_Does_Not_Report_A_Refund_Stopped_By_An_Older_One_Of_Unknown_Source(bool fromHold)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await PayAsync(deposit, Expected);
        await PayAsync(deposit, Expected);
        await using (var ctx = CreateContext())
        {
            await ctx.Set<BlockchainTransaction>()
                .Where(b => b.TransactionId == deposit.TransactionId && b.Type == BlockchainTransactionType.EXCESS_REFUND)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.RefundSourcePaymentId, (Guid?)null));
        }

        Assert.False(await CancelAndReadAnswerAsync(deposit, fromHold));

        await DeliverRefundRequestsAsync(deposit.TransactionId);
        Assert.Single(await RefundsAsync(deposit.TransactionId));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_Cancel_Does_Not_Report_A_Refund_Of_An_Accepted_Payment_Without_A_Target(
        bool buyerMissing, bool fromHold)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await PayAsync(deposit, Expected);
        await using (var ctx = CreateContext())
        {
            var row = ctx.Set<Transaction>().Where(t => t.Id == deposit.TransactionId);
            Assert.Equal(1, buyerMissing
                ? await row.ExecuteUpdateAsync(u => u.SetProperty(t => t.BuyerId, (Guid?)null))
                : await row.ExecuteUpdateAsync(u => u.SetProperty(t => t.BuyerRefundAddress, (string?)null)));
        }

        Assert.False(await CancelAndReadAnswerAsync(deposit, fromHold));

        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(payment));
        Assert.Contains("\"PaymentRefunded\":false", await CancelAuditAsync(deposit));
        Assert.Empty(await EventsAsync<PaymentRefundToBuyerRequestedEvent>(deposit.TransactionId));
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
    }

    // ---------------- yinelenen webhook ----------------

    [Fact]
    public async Task A_Replayed_Confirmation_Decides_A_Payment_Left_Without_A_Result()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await SeedUndecidedAsync(deposit, Expected);

        Assert.Equal(BlockchainWebhookResult.Idempotent,
            await ConfirmAsync(deposit, (await ReloadRowAsync(payment)).TxHash!));

        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(payment));
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
    }

    [Fact]
    public async Task A_Replayed_Late_Report_Decides_A_Payment_Left_Without_A_Result()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await CancelByAdminAsync(deposit.TransactionId);
        var payment = await SeedUndecidedAsync(deposit, Expected);

        Assert.Equal(BlockchainWebhookResult.Idempotent,
            await ReportLateAsync(deposit, (await ReloadRowAsync(payment)).TxHash!, Expected));

        Assert.Equal(PaymentOutcome.REFUND_QUEUED, await OutcomeAsync(payment));
        Assert.Single(await RefundsAsync(deposit.TransactionId));
    }

    // ---------------- yarışı kaybeden yönetici işlemi: 409 ----------------

    [Fact]
    public async Task A_Cancel_That_Loses_To_A_Payment_Answers_Conflict_And_Writes_Nothing()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var hash = await DetectAsync(deposit, Expected);
        await using var ctx = CreateContext();

        var outcome = await AdminsInterrupted(ctx, () => ConfirmAsync(deposit, hash)).CancelAsync(
            Admin.Id, deposit.TransactionId, new AdminCancelTransactionRequest("Yönetici iptali denemesi."),
            null, CancellationToken.None);

        Assert.Equal(
            (AdminCancelTransactionStatus.InvalidStateTransition, AdminTransactionErrorCodes.TransactionChangedConcurrently),
            (outcome.Status, outcome.ErrorCode));
        Assert.Null(outcome.Body);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(await RowIdAsync(hash)));
        Assert.Empty(await EventsAsync<TransactionCancelledEvent>(deposit.TransactionId));
        Assert.Equal(0, await CountAuditAsync(AuditAction.TRANSACTION_CANCELLED_ADMIN));
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
    }

    [Theory]
    [InlineData(EmergencyHoldReleaseAction.RESUME)]
    [InlineData(EmergencyHoldReleaseAction.CANCEL)]
    public async Task A_Release_That_Loses_To_Another_One_Answers_Conflict_And_Writes_Nothing(
        EmergencyHoldReleaseAction action)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await HoldAsync(deposit.TransactionId);
        var payment = await PayAsync(deposit, Expected);
        await using var ctx = CreateContext();

        // Öteki yönetici araya girer: tutma kalkar, bekleyen ödeme kabul edilir.
        var outcome = await AdminsInterrupted(ctx, () => ReleaseAsync(deposit.TransactionId)).ReleaseEmergencyHoldAsync(
            Admin.Id, deposit.TransactionId, new ReleaseEmergencyHoldRequest(action, "İnceleme bitti."),
            null, CancellationToken.None);

        Assert.Equal(
            (ReleaseEmergencyHoldStatus.NotOnHold, AdminTransactionErrorCodes.TransactionChangedConcurrently),
            (outcome.Status, outcome.ErrorCode));
        Assert.Null(outcome.Body);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(payment));
        Assert.Equal(1, await CountAuditAsync(AuditAction.EMERGENCY_HOLD_RELEASED));
        Assert.Empty(await EventsAsync<TransactionCancelledEvent>(deposit.TransactionId));
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
    }

    // ---------------- yardımcılar ----------------

    /// <summary>Karar verilemeyen eksik ödeme: ya ücret çözücü hata verir ya da depozit adresi kaydı silinmiştir.</summary>
    private async Task<(PaymentAddress Deposit, Guid Payment)> SeedUndecidableAsync(bool feeFails)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await SeedUndecidedAsync(deposit, 20m);
        if (feeFails) Fees.OnEstimate = () => throw new InvalidOperationException("Ücret tahmini alınamadı.");
        else await SetAddressDeletedAsync(deposit, true);
        return (deposit, payment);
    }

    private async Task RemoveObstacleAsync(PaymentAddress deposit)
    {
        Fees.OnEstimate = null;
        await SetAddressDeletedAsync(deposit, false);
    }

    private async Task SetAddressDeletedAsync(PaymentAddress deposit, bool deleted)
    {
        await using var ctx = CreateContext();
        DateTime? deletedAt = deleted ? Clock.GetUtcNow().UtcDateTime : null;
        Assert.Equal(1, await ctx.Set<PaymentAddress>().IgnoreQueryFilters().Where(p => p.Id == deposit.Id)
            .ExecuteUpdateAsync(u => u
                .SetProperty(p => p.IsDeleted, deleted)
                .SetProperty(p => p.DeletedAt, deletedAt)));
    }

    private async Task AssertOneAlarmAsync(PaymentAddress deposit)
    {
        Assert.Equal(1, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
        var alarm = Assert.Single(await EventsAsync<RefundBlockedAdminAlertEvent>(deposit.TransactionId));
        Assert.Equal((RefundBlockedReason.PaymentUndecided, 20m), (alarm.Reason, alarm.TotalPaid));
    }

    private async Task<bool> CancelAndReadAnswerAsync(PaymentAddress deposit, bool fromHold)
    {
        if (!fromHold) return (await CancelByAdminAsync(deposit.TransactionId)).Body!.PaymentRefunded;
        await HoldAsync(deposit.TransactionId);
        var outcome = await ReleaseAsync(deposit.TransactionId, EmergencyHoldReleaseAction.CANCEL);
        return outcome.Body!.PaymentRefunded!.Value;
    }

    private async Task<string> CancelAuditAsync(PaymentAddress deposit)
    {
        await using var ctx = CreateContext();
        var id = deposit.TransactionId.ToString();
        return (await ctx.Set<AuditLog>().AsNoTracking()
            .SingleAsync(a => a.Action == AuditAction.TRANSACTION_CANCELLED_ADMIN && a.EntityId == id)).NewValue!;
    }

    /// <summary>Yönetici servisi; işlemi okuduktan sonra, kaydetmeden önce <paramref name="interrupt"/> çalışır.</summary>
    private AdminTransactionService AdminsInterrupted(AppDbContext ctx, Func<Task> interrupt) =>
        new(
            ctx, new InterruptedOutbox(new OutboxService(ctx), interrupt), new AuditLogger(ctx, Clock), Scheduling(ctx),
            new TimeoutFreezeService(ctx, Mock.Of<IBackgroundJobScheduler>(), Scheduling(ctx), Clock),
            PostCancel(ctx), Clock, Step(ctx));

    private sealed class InterruptedOutbox(IOutboxService inner, Func<Task> interrupt) : IOutboxService
    {
        private Func<Task>? _interrupt = interrupt;

        public async Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _interrupt, null) is { } first) await first();
            await inner.PublishAsync(domainEvent, cancellationToken);
        }
    }

    /// <summary>Sürücünün hatası dışarıdan kurulamaz; geçici hatanın türü gerçek olsun diye yansımayla kurulur.</summary>
    private static SqlException NewSqlException(int number)
    {
        const System.Reflection.BindingFlags hidden =
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Static;
        var constructor = typeof(SqlError).GetConstructors(hidden).OrderBy(c => c.GetParameters().Length).First();
        var arguments = constructor.GetParameters().Select((p, i) =>
            i == 0 ? number
            : p.ParameterType == typeof(string) ? "t176"
            : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType)
            : null).ToArray();
        var errors = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true)!;
        typeof(SqlErrorCollection).GetMethod("Add", hidden)!.Invoke(errors, [constructor.Invoke(arguments)]);
        var create = typeof(SqlException).GetMethods(hidden)
            .First(m => m.Name == "CreateException" && m.GetParameters().Length == 2);
        return (SqlException)create.Invoke(null, [errors, "15.0"])!;
    }
}
