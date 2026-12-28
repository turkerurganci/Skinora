using Microsoft.EntityFrameworkCore;
using Moq;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T176 (⚠ PARA), O2 — gerçek SQL Server'da aynı anda iki veritabanı işlemi:
/// adımın iki kez çalışması, webhook ile tutma kaldırma, webhook ile süre
/// dolması. Hiçbirinde iki iade ya da iki alarm olmaz ve ödeme kaybolmaz.
/// Araya girme noktaları sabittir; koruma kaldırılınca test kırmızı olur.
/// </summary>
public class PaymentOutcomeRaceTests : PaymentOutcomeScenario
{
    private const decimal Partial = 20m;

    [Fact]
    public async Task Two_Steps_At_Once_Raise_One_Alarm()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await SeedUndecidedAsync(deposit, BelowThreshold);
        Fees.OnEstimate = Meet(2, TimeSpan.FromSeconds(30));
        // Kararı verilen ama commit edilmeyen tur, öbürünün de buraya gelmesini
        // bekler. Kilit varken öbürü gelemez; kilit yoksa ikisi de alarm verir.
        OnBlockedAlert = Meet(2, TimeSpan.FromSeconds(3));

        var runs = await Task.WhenAll(RunStepAsync(deposit.TransactionId), RunStepAsync(deposit.TransactionId));

        Assert.Equal(1, runs.Sum(r => r.Decided));
        Assert.Equal(PaymentOutcome.REFUND_BLOCKED, await OutcomeAsync(payment));
        Assert.Equal(1, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
    }

    [Fact]
    public async Task Two_Steps_At_Once_Open_One_Refund_Per_Payment()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var partial = await SeedUndecidedAsync(deposit, Partial);
        var over = await SeedUndecidedAsync(deposit, 60m);
        var second = await SeedUndecidedAsync(deposit, Expected);
        Fees.OnEstimate = Meet(2, TimeSpan.FromSeconds(30));

        var runs = await Task.WhenAll(RunStepAsync(deposit.TransactionId), RunStepAsync(deposit.TransactionId));

        Assert.Equal(3, runs.Sum(r => r.Decided));
        Assert.All(runs, r => Assert.Equal(0, r.Undecided));
        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(over));
        Assert.Equal(
            new[] { (partial, 19.5m), (over, 8.5m), (second, 50.5m) }.Order(),
            (await RefundsAsync(deposit.TransactionId)).Select(r => (r.RefundSourcePaymentId!.Value, r.Amount)).Order());
        Assert.Equal(1, await CountHistoryAsync(deposit.TransactionId, TransactionStatus.PAYMENT_RECEIVED));
    }

    [Fact]
    public async Task The_Database_Refuses_A_Second_Refund_Of_The_Same_Payment()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await PayAsync(deposit, Partial);
        var first = Assert.Single(await RefundsAsync(deposit.TransactionId));

        await using var ctx = CreateContext();
        var copy = await ctx.Set<BlockchainTransaction>().AsNoTracking().SingleAsync(b => b.Id == first.Id);
        copy.Id = Guid.NewGuid();
        ctx.Set<BlockchainTransaction>().Add(copy);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        Assert.Contains("UQ_BlockchainTransactions_RefundSourcePaymentId_Type", ex.InnerException!.Message);
    }

    [Theory]
    [InlineData(60, PaymentOutcome.ACCEPTED, 8.5, TransactionStatus.PAYMENT_RECEIVED)]
    [InlineData(20, PaymentOutcome.REFUND_QUEUED, 19.5, TransactionStatus.SELLER_CONFIRMED)]
    public async Task A_Hold_Committed_Between_The_Webhooks_Read_And_Its_Lock_Stops_The_Decision(
        double paid, PaymentOutcome afterRelease, double refunded, TransactionStatus status)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        Fees.OnEstimate = Once(() => HoldAsync(deposit.TransactionId));

        var payment = await PayAsync(deposit, (decimal)paid);

        Assert.Null(await OutcomeAsync(payment));
        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, (await TransactionAsync(deposit.TransactionId)).Status);
        Assert.Empty(await RefundsAsync(deposit.TransactionId));

        await ReleaseAsync(deposit.TransactionId);
        Assert.Equal(afterRelease, await OutcomeAsync(payment));
        Assert.Equal((decimal)refunded, Assert.Single(await RefundsAsync(deposit.TransactionId)).Amount);
        Assert.Equal(status, (await TransactionAsync(deposit.TransactionId)).Status);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(60)]
    public async Task The_Step_Reads_The_Deposit_Address_Only_Before_The_Lock(double paid)
    {
        // Süre dolması ve iptal önce depozit adresini, sonra işlemi yazar. Adım kilit
        // altında adresi okursa ikisi birbirini bekler; burada okuma zaman aşımına düşer.
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await SeedUndecidedAsync(deposit, (decimal)paid);
        await using var writer = CreateContext();
        await using var writing = await writer.Database.BeginTransactionAsync();
        Fees.OnEstimate = Once(() => writer.Set<PaymentAddress>().Where(p => p.Id == deposit.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.MonitoringStatus, p => p.MonitoringStatus)));

        await using var ctx = CreateContext();
        ctx.Database.SetCommandTimeout(5);
        var run = await Step(ctx).ProcessTransactionAsync(deposit.TransactionId, "t176", CancellationToken.None);

        Assert.Equal(new PaymentOutcomeRun(1, 0), run);
        await writing.RollbackAsync();
        Assert.NotNull(await OutcomeAsync(payment));
    }

    [Fact]
    public async Task A_Step_That_Loses_A_Deadlock_Tries_Again_And_Raises_One_Alarm()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var payment = await SeedUndecidedAsync(deposit, BelowThreshold);
        await using var other = CreateContext();
        await using var otherTx = await other.Database.BeginTransactionAsync();
        // SQL Server kurban olarak adımı seçsin.
        await other.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY HIGH");
        var blocked = Task.CompletedTask;
        OnBlockedAlert = Once(async () =>
        {
            // Adım işlemi kilitledi. Öteki: önce ödeme satırı, sonra işlem (ters sıra).
            await other.Set<BlockchainTransaction>().Where(b => b.Id == payment)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.RetryCount, b => b.RetryCount));
            blocked = Task.Run(async () =>
            {
                await other.Set<Transaction>().Where(t => t.Id == deposit.TransactionId)
                    .ExecuteUpdateAsync(u => u.SetProperty(t => t.UpdatedAt, t => t.UpdatedAt));
                await otherTx.CommitAsync();
            });
            await Task.Delay(500);
        });

        var run = await RunStepAsync(deposit.TransactionId);
        await blocked;

        Assert.Equal(new PaymentOutcomeRun(1, 0), run);
        Assert.Equal(PaymentOutcome.REFUND_BLOCKED, await OutcomeAsync(payment));
        Assert.Equal(1, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
    }

    [Fact]
    public async Task A_Webhook_And_A_Hold_Release_At_Once_Decide_The_Payment_Once()
    {
        for (var round = 0; round < 8; round++)
        {
            var deposit = await SeedAwaitingPaymentAsync();
            await HoldAsync(deposit.TransactionId);
            var hash = await DetectAsync(deposit, 60m);

            var confirm = Task.Run(() => ConfirmAsync(deposit, hash));
            var release = Task.Run(() => TryReleaseAsync(deposit.TransactionId));
            await Task.WhenAll(confirm, release);
            // Satır değiştiği için geri çevrilen kaldırma yeniden istenir (409).
            if (!await release) await ReleaseAsync(deposit.TransactionId);

            Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(await RowIdAsync(hash)));
            Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
            Assert.Single(await RefundsAsync(deposit.TransactionId));
            Assert.Equal(1, await CountHistoryAsync(deposit.TransactionId, TransactionStatus.PAYMENT_RECEIVED));
        }
    }

    [Theory]
    [InlineData(20, 19.5, 0)]
    [InlineData(1.2, 0, 1)]
    public async Task A_Timeout_Between_The_Webhooks_Read_And_Its_Lock_Leaves_One_Refund_Or_One_Alarm(
        double paid, double refunded, int alarms)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var hash = await DetectAsync(deposit, (decimal)paid);
        Clock.Advance(TimeSpan.FromHours(2));
        Fees.OnEstimate = Once(() => RunPaymentTimeoutAsync(deposit.TransactionId));

        await ConfirmAsync(deposit, hash);

        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, (await TransactionAsync(deposit.TransactionId)).Status);
        Assert.Equal((decimal)refunded, (await RefundsAsync(deposit.TransactionId)).Sum(r => r.Amount));
        Assert.Equal(alarms, await CountAuditAsync(AuditAction.REFUND_BLOCKED));
    }

    [Fact]
    public async Task A_Payment_Accepted_While_The_Timeout_Is_Being_Written_Wins()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var hash = await DetectAsync(deposit, Expected);
        Clock.Advance(TimeSpan.FromHours(2));

        await using (var ctx = CreateContext())
        {
            var real = SideEffects(ctx);
            var interposed = new Mock<ITimeoutSideEffectPublisher>();
            interposed
                .Setup(p => p.PublishAsync(It.IsAny<Transaction>(), It.IsAny<TransactionStatus>(), It.IsAny<CancellationToken>()))
                .Returns(async (Transaction t, TransactionStatus from, CancellationToken ct) =>
                {
                    await ConfirmAsync(deposit, hash);
                    await real.PublishAsync(t, from, ct);
                });
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
                () => Timeouts(ctx, interposed.Object).ExecutePaymentTimeoutAsync(deposit.TransactionId));
        }
        await RunPaymentTimeoutAsync(deposit.TransactionId);

        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(await RowIdAsync(hash)));
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
    }

    [Fact]
    public async Task A_Webhook_And_A_Timeout_At_Once_Never_Lose_The_Payment()
    {
        for (var round = 0; round < 20; round++)
        {
            var deposit = await SeedAwaitingPaymentAsync(
                customise: t => t.PaymentDeadline = Clock.GetUtcNow().UtcDateTime.AddMinutes(-1));
            var hash = await DetectAsync(deposit, Expected);

            var confirm = Task.Run(() => ConfirmAsync(deposit, hash));
            var timeout = Task.Run(async () =>
            {
                try { await RunPaymentTimeoutAsync(deposit.TransactionId); }
                catch (DbUpdateConcurrencyException) { /* Hangfire yeniden dener. */ }
            });
            await Task.WhenAll(confirm, timeout);
            await RunPaymentTimeoutAsync(deposit.TransactionId);

            var status = (await TransactionAsync(deposit.TransactionId)).Status;
            var refunds = await RefundsAsync(deposit.TransactionId);
            var outcome = await OutcomeAsync(await RowIdAsync(hash));
            if (status == TransactionStatus.PAYMENT_RECEIVED)
            {
                Assert.Equal(PaymentOutcome.ACCEPTED, outcome);
                Assert.Empty(refunds);
            }
            else
            {
                Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, status);
                Assert.Equal(PaymentOutcome.REFUND_QUEUED, outcome);
                Assert.Equal(50.5m, Assert.Single(refunds).Amount);
            }
        }
    }

    private async Task<bool> TryReleaseAsync(Guid transactionId)
    {
        await using var ctx = CreateContext();
        var outcome = await Admins(ctx).ReleaseEmergencyHoldAsync(
            Admin.Id, transactionId,
            new ReleaseEmergencyHoldRequest(EmergencyHoldReleaseAction.RESUME, "İnceleme bitti."),
            null, CancellationToken.None);
        if (outcome.Status == ReleaseEmergencyHoldStatus.Released) return true;
        Assert.Equal(AdminTransactionErrorCodes.TransactionChangedConcurrently, outcome.ErrorCode);
        return false;
    }

    private async Task<int> CountHistoryAsync(Guid transactionId, TransactionStatus to)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<TransactionHistory>().CountAsync(h => h.TransactionId == transactionId && h.NewStatus == to);
    }

    /// <summary>İlk <paramref name="count"/> çağrı birbirini bekler (en çok <paramref name="patience"/>); sonrakiler geçer.</summary>
    private static Func<Task> Meet(int count, TimeSpan patience)
    {
        var arrived = 0;
        var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return async () =>
        {
            if (Interlocked.Increment(ref arrived) >= count) all.TrySetResult();
            await Task.WhenAny(all.Task, Task.Delay(patience));
        };
    }

    private static Func<Task> Once(Func<Task> action)
    {
        Func<Task>? pending = action;
        return () => Interlocked.Exchange(ref pending, null) is { } first ? first() : Task.CompletedTask;
    }
}
