using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Enums;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T176 (⚠ PARA) — backlog <c>HeldPaymentNeverReprocessed</c>'in yeniden
/// üretimi: yönetici tutması sırasında kesinleşen ödeme kaybolmaz, "görüldü"
/// satırı varken gelen geç ödeme bildirimi boşa düşmez. Değiştirilmemiş kodda
/// dördü de kırmızıdır.
/// </summary>
public class HeldPaymentReprocessingTests : PaymentOutcomeScenario
{
    [Fact]
    public async Task Payment_Confirmed_During_A_Hold_Advances_The_Transaction_When_The_Hold_Is_Lifted()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await HoldAsync(deposit.TransactionId);
        await PayAsync(deposit, Expected);
        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, (await TransactionAsync(deposit.TransactionId)).Status);

        await ReleaseAsync(deposit.TransactionId);

        var tx = await TransactionAsync(deposit.TransactionId);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, tx.Status);
        Assert.NotNull(tx.DeliveryDeadline);
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
    }

    [Fact]
    public async Task Payment_Confirmed_During_A_Hold_Does_Not_End_In_A_Timeout_Without_A_Refund()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await HoldAsync(deposit.TransactionId);
        await PayAsync(deposit, Expected);
        await ReleaseAsync(deposit.TransactionId);

        Clock.Advance(TimeSpan.FromDays(2));
        await RunPaymentTimeoutAsync(deposit.TransactionId);

        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
    }

    [Fact]
    public async Task Payment_Confirmed_During_A_Hold_Is_Refunded_When_The_Admin_Cancels()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await HoldAsync(deposit.TransactionId);
        await PayAsync(deposit, Expected);

        await ReleaseAsync(deposit.TransactionId, EmergencyHoldReleaseAction.CANCEL);
        await DeliverRefundRequestsAsync(deposit.TransactionId);

        Assert.Equal(TransactionStatus.CANCELLED_ADMIN, (await TransactionAsync(deposit.TransactionId)).Status);
        var refund = Assert.Single(await RefundsAsync(deposit.TransactionId));
        Assert.Equal(50.5m, refund.Amount);
    }

    [Fact]
    public async Task Late_Payment_Report_For_A_Detected_Row_Confirms_And_Refunds_It()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var hash = await DetectAsync(deposit, Expected);
        Clock.Advance(TimeSpan.FromHours(2));
        await RunPaymentTimeoutAsync(deposit.TransactionId);
        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, (await TransactionAsync(deposit.TransactionId)).Status);

        await ReportLateAsync(deposit, hash, Expected);

        await using var ctx = CreateContext();
        var payment = await ctx.Set<BlockchainTransaction>().AsNoTracking().SingleAsync(b => b.TxHash == hash);
        Assert.Equal(BlockchainTransactionStatus.CONFIRMED, payment.Status);
        var refund = Assert.Single(await RefundsAsync(deposit.TransactionId));
        Assert.Equal(BlockchainTransactionType.LATE_PAYMENT_REFUND, refund.Type);
        Assert.Equal(50.5m, refund.Amount);
    }
}
