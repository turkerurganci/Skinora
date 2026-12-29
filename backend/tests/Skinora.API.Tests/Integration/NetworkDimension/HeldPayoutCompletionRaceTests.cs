using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Skinora.API.Outbox;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T178 (⚠ PARA), O2 — gerçek SQL Server'da ödeme onayı ile dondurma kaldırmanın
/// aynı ana gelmesi. Hangi sırayla olursa olsun işlem tamamlanır ve bir kez
/// tamamlanır.
/// </summary>
public class HeldPayoutCompletionRaceTests : HeldPayoutCompletionScenario
{
    [Fact]
    public async Task The_Consumer_Saw_The_Hold_And_The_Release_Ran_Before_It_Returned()
    {
        // Tüketici işlemi tutulu okudu ve atladı; dondurma bu sırada kalktı.
        var tx = await SeedPayoutOnChainAsync();
        await HoldAsync(tx.Id);
        await ConfirmPayoutOnChainAsync();
        await using var consumerContext = CreateContext();
        await consumerContext.Set<Transaction>().SingleAsync(t => t.Id == tx.Id);

        await ResumeAsync(tx.Id);
        await CompletionConsumer(consumerContext).Handle(await PayoutEventAsync(tx.Id), CancellationToken.None);

        Assert.Equal(TransactionStatus.COMPLETED, (await TransactionAsync(tx.Id)).Status);
        Assert.Equal(1, await CompletionHistoryCountAsync(tx.Id));
    }

    [Fact]
    public async Task The_Release_Completes_While_The_Consumer_Is_About_To_Save()
    {
        var tx = await SeedStuckAsync();
        await using var ctx = CreateContext();
        BeforeCompletionIsSaved(ctx, async () =>
        {
            await using var release = CreateContext();
            Assert.True(await Completer(release).CompleteAfterCommitAsync(tx.Id));
        });

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(async () =>
            await CompletionConsumer(ctx).Handle(await PayoutEventAsync(tx.Id), CancellationToken.None));

        // Dağıtıcı aynı context'le olayın satırını günceller; kaybeden deneme onu bozmamalı.
        var message = await ctx.Set<OutboxMessage>().FirstAsync();
        message.RetryCount++;
        await ctx.SaveChangesAsync();
        await CompletionConsumer(ctx).Handle(await PayoutEventAsync(tx.Id), CancellationToken.None);
        await AssertCompletedOnceAsync(tx.Id);
    }

    [Fact]
    public async Task The_Consumer_Completes_While_The_Release_Is_About_To_Save()
    {
        var tx = await SeedStuckAsync();
        await using var ctx = CreateContext();
        BeforeCompletionIsSaved(ctx, async () =>
        {
            await using var consumer = CreateContext();
            await CompletionConsumer(consumer).Handle(await PayoutEventAsync(tx.Id), CancellationToken.None);
        });

        Assert.False(await Completer(ctx).CompleteAfterCommitAsync(tx.Id));

        await AssertCompletedOnceAsync(tx.Id);
    }

    [Fact]
    public async Task A_New_Hold_That_Comes_First_Stops_The_Completion()
    {
        var tx = await SeedStuckAsync();
        await using (var ctx = CreateContext())
        {
            BeforeCompletionIsSaved(ctx, () => HoldAsync(tx.Id));
            Assert.False(await Completer(ctx).CompleteAfterCommitAsync(tx.Id));
        }
        var held = await TransactionAsync(tx.Id);
        Assert.True(held.IsOnHold);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, held.Status);

        await ResumeAsync(tx.Id);
        await AssertCompletedOnceAsync(tx.Id);
    }

    [Fact]
    public async Task Confirmation_And_Release_At_The_Same_Time_Always_End_Completed_Once()
    {
        const int rounds = 12;
        var random = new Random(178);
        for (var round = 1; round <= rounds; round++)
        {
            var tx = await SeedPayoutOnChainAsync();
            await HoldAsync(tx.Id);
            var confirmDelay = random.Next(0, 25);
            var releaseDelay = random.Next(0, 25);

            await Task.WhenAll(
                Task.Run(async () =>
                {
                    await Task.Delay(confirmDelay);
                    await ConfirmPayoutOnChainAsync();
                    await DeliverLikeTheOutboxAsync(tx.Id);
                }),
                Task.Run(async () =>
                {
                    await Task.Delay(releaseDelay);
                    await ResumeAsync(tx.Id);
                }));

            Assert.Equal(TransactionStatus.COMPLETED, (await TransactionAsync(tx.Id)).Status);
            Assert.Equal(1, await CompletionHistoryCountAsync(tx.Id));
        }

        // Sayaç hesaplanan bir değerdir; yarışan iki kayıttan sonraki ilk hesap onu düzeltir.
        await using var ctx = CreateContext();
        await Reputation(ctx).RefreshAsync(Seller.Id, Buyer.Id, evaluateCooldown: false, CancellationToken.None);
        await ctx.SaveChangesAsync();
        Assert.Equal(rounds, await CompletedCountAsync(Seller.Id));
        Assert.Equal(rounds, Notifications.Count(n => n.Type == NotificationType.SELLER_PAYMENT_SENT));
    }

    /// <summary>Eşzamanlılık hatasında olay bir sonraki turda yeniden verilir.</summary>
    private async Task DeliverLikeTheOutboxAsync(Guid transactionId)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DeliverPayoutEventsAsync(transactionId);
                return;
            }
            catch (DbUpdateConcurrencyException) when (attempt < 5)
            {
            }
        }
    }

    private async Task<PayoutCompletedEvent> PayoutEventAsync(Guid transactionId) =>
        Assert.Single(await EventsAsync<PayoutCompletedEvent>(transactionId));
}
