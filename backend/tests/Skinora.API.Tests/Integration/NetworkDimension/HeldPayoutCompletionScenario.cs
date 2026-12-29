using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Skinora.API.Outbox;
using Skinora.API.Tests.Common;
using Skinora.Notifications.Application.EventHandlers;
using Skinora.Notifications.Application.Notifications;
using Skinora.Platform.Application.Audit;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T178 (⚠ PARA) — ortak sahne: teslim edilmiş, satıcı ödemesi zincire verilmiş
/// (<c>DETECTED</c>) bir işlem; gerçek onay işi, gerçek olay tüketicileri (işlem
/// ve bildirim) ve gerçek tutma servisi, migration uygulanmış SQL Server'da.
/// </summary>
public abstract class HeldPayoutCompletionScenario : PaymentOutcomeScenario
{
    private readonly StubPlatformWalletAddressProvider _platformWallets = new() { HotWalletAddress = TronHot };

    /// <summary>Gönderilen bildirimler (kanal yerine).</summary>
    protected readonly List<NotificationRequest> Notifications = [];

    /// <summary>ITEM_DELIVERED ve satıcı ödemesi zincirde görüldü, henüz kesinleşmedi.</summary>
    protected async Task<Transaction> SeedPayoutOnChainAsync(BlockchainNetwork network = BlockchainNetwork.TRON)
    {
        var tx = await SeedDeliveredAsync(network);
        // Alıcının ödemesi teslimden çok önce karara bağlanmıştır; T176 adımına iş kalmaz.
        await using (var ctx = CreateContext())
        {
            Assert.Equal(1, await ctx.Set<BlockchainTransaction>()
                .Where(b => b.TransactionId == tx.Id && b.Type == BlockchainTransactionType.BUYER_PAYMENT)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.PaymentOutcome, PaymentOutcome.ACCEPTED)));
        }
        await SeedPayoutAsync(tx, row =>
        {
            row.Status = BlockchainTransactionStatus.DETECTED;
            row.TxHash = Hash(network);
            row.DispatchStartedAt = Start.UtcDateTime;
        });
        return tx;
    }

    protected static PayoutCompletedConsumer CompletionConsumer(AppDbContext ctx) =>
        new(ctx, Reputation(ctx), NullLogger<PayoutCompletedConsumer>.Instance);

    protected static ITransactionReputationRefresher Reputation(AppDbContext ctx) =>
        new TransactionReputationRefresher(
            new ReputationAggregator(ctx), Mock.Of<IUserCancelCooldownEvaluator>(),
            Mock.Of<INonDeliveryAbuseEvaluator>());

    /// <summary>Tutma servisi, gerçek konağın kurduğu gibi bütün adımlarıyla.</summary>
    protected AdminTransactionService ReleasingAdmins(AppDbContext ctx) =>
        new(
            ctx, new OutboxService(ctx), new AuditLogger(ctx, Clock), Scheduling(ctx),
            new TimeoutFreezeService(ctx, Mock.Of<IBackgroundJobScheduler>(), Scheduling(ctx), Clock),
            PostCancel(ctx), Clock, Step(ctx), Completer(ctx));

    protected PaidTransactionCompleter Completer(AppDbContext ctx) =>
        new(ctx, Reputation(ctx), Clock, NullLogger<PaidTransactionCompleter>.Instance);

    /// <summary>Zincir ödemeyi kesinleşmiş sayar; gerçek onay işi satırı kesinleştirip olayı yayınlar.</summary>
    protected async Task ConfirmPayoutOnChainAsync()
    {
        Chain.Status = new TransferStatusResult(TransferStatusOutcome.Confirmed, 200, 20, "SUCCESS", null);
        await using var ctx = CreateContext();
        await new OutgoingTransferConfirmationJob(
                ctx,
                new FakeBlockchainServiceRegistry()
                    .With(BlockchainNetwork.TRON, transfers: Chain)
                    .With(BlockchainNetwork.ETHEREUM, transfers: Chain),
                AlwaysHealthyBlockchainNetworks.Instance, new OutboxService(ctx), Contracts, _platformWallets,
                Clock, NullLogger<OutgoingTransferConfirmationJob>.Instance)
            .ExecuteAsync();
    }

    /// <summary>
    /// Bekleyen <see cref="PayoutCompletedEvent"/>'leri gerçek tüketicilere verir
    /// (dağıtıcının yaptığı gibi). <paramref name="again"/>: işlenmişleri de yeniden verir.
    /// </summary>
    protected async Task DeliverPayoutEventsAsync(Guid transactionId, bool again = false)
    {
        await using var ctx = CreateContext();
        var id = transactionId.ToString("D");
        var messages = await ctx.Set<OutboxMessage>()
            .Where(m => m.EventType.Contains(nameof(PayoutCompletedEvent)) && m.Payload.Contains(id))
            .Where(m => again || m.Status != OutboxMessageStatus.PROCESSED)
            .ToListAsync();
        foreach (var message in messages)
        {
            var payout = JsonSerializer.Deserialize<PayoutCompletedEvent>(
                message.Payload, OutboxService.PayloadSerializerOptions)!;
            await CompletionConsumer(ctx).Handle(payout, CancellationToken.None);
            await new PayoutCompletedNotificationConsumer(
                    new RecordingDispatcher(Notifications), new ProcessedEventStore(ctx), ctx,
                    NullLogger<PayoutCompletedNotificationConsumer>.Instance)
                .Handle(payout, CancellationToken.None);
            message.Status = OutboxMessageStatus.PROCESSED;
            message.ProcessedAt = Clock.GetUtcNow().UtcDateTime;
            await ctx.SaveChangesAsync();
        }
    }

    /// <summary>Ödeme tutma sırasında kesinleşti, olayı da tutma sırasında dağıtıldı: takılan hâl.</summary>
    protected async Task<Transaction> SeedPaidDuringHoldAsync(BlockchainNetwork network = BlockchainNetwork.TRON)
    {
        var tx = await SeedPayoutOnChainAsync(network);
        await HoldAsync(tx.Id);
        await ConfirmPayoutOnChainAsync();
        await DeliverPayoutEventsAsync(tx.Id);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await TransactionAsync(tx.Id)).Status);
        return tx;
    }

    /// <summary>
    /// Dondurma kalktı ama tamamlama adımı çalışmadan süreç öldü (ya da bu kod
    /// yokken kaldırıldı): ödemesi onaylı, tutması yok, ITEM_DELIVERED.
    /// </summary>
    protected async Task<Transaction> SeedStuckAsync(BlockchainNetwork network = BlockchainNetwork.TRON)
    {
        var tx = await SeedPaidDuringHoldAsync(network);
        await ReleaseAsync(tx.Id);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await TransactionAsync(tx.Id)).Status);
        return tx;
    }

    /// <summary>Dakikalık tarama.</summary>
    protected async Task ScanPaidAsync()
    {
        await using var ctx = CreateContext();
        await Completer(ctx).ExecuteAsync();
    }

    /// <summary>
    /// İşlemin COMPLETED kaydından hemen önce, bir kez çalışır (yarış ve hata
    /// testleri). Zincir EF olayı eşzamanlı olduğu için eşzamanlı beklenir.
    /// </summary>
    protected static void BeforeCompletionIsSaved(AppDbContext ctx, Func<Task> action)
    {
        Func<Task>? pending = action;
        ctx.SavingChanges += (_, _) =>
        {
            var completes = ctx.ChangeTracker.Entries<Transaction>().Any(e =>
                e.State == EntityState.Modified && e.Entity.Status == TransactionStatus.COMPLETED);
            if (completes && Interlocked.Exchange(ref pending, null) is { } first)
            {
                Task.Run(first).GetAwaiter().GetResult();
            }
        };
    }

    /// <summary>Tamamlanma bir kez: durum, geçmiş satırı, iki tarafın sayacı ve bildirimler.</summary>
    protected async Task AssertCompletedOnceAsync(Guid transactionId)
    {
        Assert.Equal(TransactionStatus.COMPLETED, (await TransactionAsync(transactionId)).Status);
        Assert.Equal(1, await CompletionHistoryCountAsync(transactionId));
        Assert.Equal(1, await CompletedCountAsync(Seller.Id));
        Assert.Equal(1, await CompletedCountAsync(Buyer.Id));
        Assert.Equal(1, Notifications.Count(n => n.Type == NotificationType.SELLER_PAYMENT_SENT));
        Assert.Equal(2, Notifications.Count(n => n.Type == NotificationType.TRANSACTION_COMPLETED));
        Assert.Single(await EventsAsync<PayoutCompletedEvent>(transactionId));
    }

    protected async Task<ReleaseEmergencyHoldOutcome> ResumeAsync(Guid transactionId)
    {
        await using var ctx = CreateContext();
        return await ReleasingAdmins(ctx).ReleaseEmergencyHoldAsync(
            Admin.Id, transactionId,
            new ReleaseEmergencyHoldRequest(EmergencyHoldReleaseAction.RESUME, "İnceleme bitti."),
            null, CancellationToken.None);
    }

    protected async Task<int> CompletedCountAsync(Guid userId)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<User>().Where(u => u.Id == userId).Select(u => u.CompletedTransactionCount).SingleAsync();
    }

    protected async Task<int> CompletionHistoryCountAsync(Guid transactionId)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<TransactionHistory>().CountAsync(h =>
            h.TransactionId == transactionId && h.NewStatus == TransactionStatus.COMPLETED);
    }

    private sealed class RecordingDispatcher(List<NotificationRequest> sent) : INotificationDispatcher
    {
        public Task DispatchAsync(NotificationRequest request, CancellationToken cancellationToken)
        {
            lock (sent) sent.Add(request);
            return Task.CompletedTask;
        }
    }
}
