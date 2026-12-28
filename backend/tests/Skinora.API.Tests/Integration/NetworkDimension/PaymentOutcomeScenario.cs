using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Skinora.API.Outbox;
using Skinora.Platform.Application.Audit;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PostCancel;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T176 (⚠ PARA) — ortak sahne: ödeme bekleyen (<c>SELLER_CONFIRMED</c>) bir
/// işlem ve gerçek webhook, tutma, iptal ve süre dolması servisleri, migration
/// uygulanmış SQL Server şemasında. Ağ ücreti sabit 0,5 USDT'dir; iade eşiği
/// ücretin 2 katıdır.
/// </summary>
public abstract class PaymentOutcomeScenario : PayoutRefundScenario
{
    protected const decimal Expected = 51m;

    /// <summary>Net iade eşiğin (1,0) altında kalır: 1,2 − 0,5 = 0,7.</summary>
    protected const decimal BelowThreshold = 1.2m;

    private int _depositSeq = 500;

    protected readonly CountingGasFee Fees = new();

    protected async Task<PaymentAddress> SeedAwaitingPaymentAsync(
        BlockchainNetwork network = BlockchainNetwork.TRON,
        TransactionStatus status = TransactionStatus.SELLER_CONFIRMED,
        Action<Transaction>? customise = null)
    {
        await using var ctx = CreateContext();
        var now = Start.UtcDateTime;
        var seq = ++_depositSeq;
        var tx = NewTransaction(Seller.Id, status, network);
        tx.BuyerId = Buyer.Id;
        tx.TargetBuyerSteamId = Buyer.SteamId;
        tx.BuyerRefundAddress = network == BlockchainNetwork.TRON ? TronBuyer : EvmBuyer;
        tx.SellerPayoutAddress = network == BlockchainNetwork.TRON ? SellerWallet : EvmLower2;
        tx.AcceptedAt = now.AddMinutes(-20);
        tx.SellerReadyConfirmedAt = now.AddMinutes(-10);
        tx.PaymentDeadline = now.AddHours(1);
        customise?.Invoke(tx);
        ctx.Set<Transaction>().Add(tx);
        await ctx.SaveChangesAsync();

        var deposit = NewPaymentAddress(
            tx.Id, network,
            network == BlockchainNetwork.TRON
                ? $"TDepositT176{seq:D22}"
                : "0x" + seq.ToString("x", CultureInfo.InvariantCulture).PadLeft(40, 'e'),
            seq);
        ctx.Set<PaymentAddress>().Add(deposit);
        await ctx.SaveChangesAsync();
        return deposit;
    }

    // ---------------- the real services ----------------

    protected AmountValidationService Validation(AppDbContext ctx) =>
        new(
            ctx, Fees,
            new RefundDecisionService(new GasFeeSettingsProvider(ctx), new BlockchainNetworkSettingsProvider(ctx)),
            new RefundBlockedAlertService(new AuditLogger(ctx, Clock), new OutboxService(ctx), Clock),
            new OutboxService(ctx), Scheduling(ctx), Clock, Contracts,
            NullLogger<AmountValidationService>.Instance);

    protected BlockchainWebhookHandler Webhooks(AppDbContext ctx) =>
        new(ctx, Validation(ctx), Clock, NullLogger<BlockchainWebhookHandler>.Instance);

    protected AdminTransactionService Admins(AppDbContext ctx) =>
        new(
            ctx, new OutboxService(ctx), new AuditLogger(ctx, Clock), Scheduling(ctx),
            new TimeoutFreezeService(ctx, Mock.Of<IBackgroundJobScheduler>(), Scheduling(ctx), Clock),
            PostCancel(ctx), Clock);

    protected TimeoutExecutor Timeouts(AppDbContext ctx) =>
        new(
            ctx, Clock,
            new TimeoutSideEffectPublisher(
                new OutboxService(ctx), Clock, NullLogger<TimeoutSideEffectPublisher>.Instance),
            PostCancel(ctx), Mock.Of<ITransactionReputationRefresher>(),
            NullLogger<TimeoutExecutor>.Instance);

    protected TimeoutSchedulingService Scheduling(AppDbContext ctx) =>
        new(ctx, Mock.Of<IBackgroundJobScheduler>(), Clock);

    protected static PostCancelMonitorStarter PostCancel(AppDbContext ctx) =>
        new(ctx, new OutboxService(ctx), Contracts, NullLogger<PostCancelMonitorStarter>.Instance);

    // ---------------- one-line steps ----------------

    protected async Task<string> DetectAsync(PaymentAddress deposit, decimal amount)
    {
        var hash = Hash(deposit.Network);
        await using var ctx = CreateContext();
        Assert.Equal(BlockchainWebhookResult.Applied, await Webhooks(ctx).HandlePaymentDetectedAsync(
            Envelope(deposit, new PaymentDetectedData
            {
                PaymentAddressId = deposit.Id,
                TransactionId = deposit.TransactionId,
                TxHash = hash,
                EventIndex = 0,
                FromAddress = Sender(deposit),
                ToAddress = deposit.Address,
                TokenSymbol = "USDT",
                Amount = Wire(amount),
            }), "t176", CancellationToken.None));
        // Her ödemenin kaydı bir öncekinden sonradır (sıra CreatedAt'e bakar).
        Clock.Advance(TimeSpan.FromSeconds(1));
        return hash;
    }

    protected async Task<BlockchainWebhookResult> ConfirmAsync(PaymentAddress deposit, string hash)
    {
        await using var ctx = CreateContext();
        return await ConfirmAsync(Webhooks(ctx), deposit, hash);
    }

    protected static Task<BlockchainWebhookResult> ConfirmAsync(
        BlockchainWebhookHandler handler, PaymentAddress deposit, string hash) =>
        handler.HandlePaymentConfirmedAsync(
            Envelope(deposit, new PaymentConfirmedData
            {
                PaymentAddressId = deposit.Id,
                TransactionId = deposit.TransactionId,
                TxHash = hash,
                EventIndex = 0,
                BlockNumber = 100,
                ConfirmationCount = 20,
            }), "t176", CancellationToken.None);

    /// <summary>Görüldü + kesinleşti; satırın kimliğini döner.</summary>
    protected async Task<Guid> PayAsync(PaymentAddress deposit, decimal amount)
    {
        var hash = await DetectAsync(deposit, amount);
        Assert.Equal(BlockchainWebhookResult.Applied, await ConfirmAsync(deposit, hash));
        return await RowIdAsync(hash);
    }

    protected async Task<BlockchainWebhookResult> ReportLateAsync(PaymentAddress deposit, string hash, decimal amount)
    {
        await using var ctx = CreateContext();
        return await Webhooks(ctx).HandleLatePaymentDetectedAsync(
            Envelope(deposit, new LatePaymentDetectedData
            {
                PaymentAddressId = deposit.Id,
                TransactionId = deposit.TransactionId,
                TxHash = hash,
                EventIndex = 0,
                FromAddress = Sender(deposit),
                ToAddress = deposit.Address,
                TokenSymbol = "USDT",
                Amount = Wire(amount),
                MonitorState = nameof(MonitoringStatus.POST_CANCEL_24H),
            }), "t176", CancellationToken.None);
    }

    protected async Task HoldAsync(Guid transactionId)
    {
        await using var ctx = CreateContext();
        var outcome = await Admins(ctx).ApplyEmergencyHoldAsync(
            Admin.Id, transactionId, new ApplyEmergencyHoldRequest("İnceleme için donduruldu."),
            null, CancellationToken.None);
        Assert.Equal(ApplyEmergencyHoldStatus.Applied, outcome.Status);
    }

    protected async Task<ReleaseEmergencyHoldOutcome> ReleaseAsync(
        Guid transactionId, EmergencyHoldReleaseAction action = EmergencyHoldReleaseAction.RESUME)
    {
        await using var ctx = CreateContext();
        var outcome = await Admins(ctx).ReleaseEmergencyHoldAsync(
            Admin.Id, transactionId, new ReleaseEmergencyHoldRequest(action, "İnceleme bitti."),
            null, CancellationToken.None);
        Assert.Equal(ReleaseEmergencyHoldStatus.Released, outcome.Status);
        return outcome;
    }

    protected async Task<AdminCancelTransactionOutcome> CancelByAdminAsync(Guid transactionId)
    {
        await using var ctx = CreateContext();
        var outcome = await Admins(ctx).CancelAsync(
            Admin.Id, transactionId, new AdminCancelTransactionRequest("Yönetici iptali denemesi."),
            null, CancellationToken.None);
        Assert.Equal(AdminCancelTransactionStatus.Cancelled, outcome.Status);
        return outcome;
    }

    protected async Task RunPaymentTimeoutAsync(Guid transactionId)
    {
        await using var ctx = CreateContext();
        await Timeouts(ctx).ExecutePaymentTimeoutAsync(transactionId);
    }

    /// <summary>Outbox'taki iade isteklerini gerçek tüketiciye verir (dağıtıcının yaptığı gibi).</summary>
    protected async Task DeliverRefundRequestsAsync(Guid transactionId)
    {
        foreach (var request in await EventsAsync<PaymentRefundToBuyerRequestedEvent>(transactionId))
        {
            await using var ctx = CreateContext();
            await RefundConsumer(ctx).Handle(request, CancellationToken.None);
        }
    }

    protected async Task<IReadOnlyList<TEvent>> EventsAsync<TEvent>(Guid transactionId)
        where TEvent : class
    {
        await using var ctx = CreateContext();
        var name = typeof(TEvent).Name;
        var id = transactionId.ToString("D");
        var payloads = await ctx.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.EventType.Contains(name) && m.Payload.Contains(id))
            .OrderBy(m => m.CreatedAt)
            .Select(m => m.Payload)
            .ToListAsync();
        return payloads
            .Select(p => JsonSerializer.Deserialize<TEvent>(p, OutboxService.PayloadSerializerOptions)!)
            .ToList();
    }

    protected async Task<Transaction> TransactionAsync(Guid id)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id);
    }

    protected async Task<Guid> RowIdAsync(string hash)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().Where(b => b.TxHash == hash).Select(b => b.Id).SingleAsync();
    }

    protected async Task<IReadOnlyList<BlockchainTransaction>> RefundsAsync(Guid transactionId)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().AsNoTracking()
            .Where(b => b.TransactionId == transactionId
                && (b.Type == BlockchainTransactionType.BUYER_REFUND
                    || b.Type == BlockchainTransactionType.EXCESS_REFUND
                    || b.Type == BlockchainTransactionType.INCORRECT_AMOUNT_REFUND
                    || b.Type == BlockchainTransactionType.LATE_PAYMENT_REFUND
                    || b.Type == BlockchainTransactionType.WRONG_TOKEN_REFUND))
            .OrderBy(b => b.CreatedAt).ThenBy(b => b.Amount)
            .ToListAsync();
    }

    protected static BlockchainWebhookEnvelope<TData> Envelope<TData>(PaymentAddress deposit, TData data)
        where TData : class => new()
        {
            Event = "t176",
            Network = deposit.Network.ToString(),
            Data = data,
        };

    protected static string Sender(PaymentAddress deposit) =>
        deposit.Network == BlockchainNetwork.TRON ? TronAddress : EvmChecksummed2;

    protected static string Wire(decimal amount) =>
        amount.ToString("0.000000", CultureInfo.InvariantCulture);

    /// <summary>0,5 USDT sabit ücret; çağrıları sayar, istenirse tahmin sırasında araya girer.</summary>
    protected sealed class CountingGasFee : IChargedGasFeeResolver
    {
        private int _calls;

        public int Calls => _calls;

        /// <summary>Tahmin istenirken çalışır (yarış ve sıra testleri).</summary>
        public Func<Task>? OnEstimate { get; set; }

        private async Task<ResolvedGasFee> FeeAsync()
        {
            Interlocked.Increment(ref _calls);
            if (OnEstimate is { } hook) await hook();
            return new ResolvedGasFee(0.5m, GasFeeSource.RuntimeEstimate);
        }

        public Task<ResolvedGasFee> ResolveRefundFeeAsync(
            BlockchainNetwork network, string? fromDepositAddress, string toAddress, decimal amount,
            StablecoinType token, CancellationToken cancellationToken) => FeeAsync();

        public Task<ResolvedGasFee> ResolveHotWalletRefundFeeAsync(
            BlockchainNetwork network, string toAddress, decimal amount, StablecoinType token,
            CancellationToken cancellationToken) => FeeAsync();

        public Task<ResolvedGasFee> ResolvePayoutFeeAsync(
            BlockchainNetwork network, string toAddress, decimal amount, StablecoinType token,
            CancellationToken cancellationToken) => FeeAsync();
    }
}
