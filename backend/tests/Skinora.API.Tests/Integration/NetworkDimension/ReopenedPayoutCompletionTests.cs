using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Skinora.API.Outbox;
using Skinora.API.Services.WalletClosures;
using Skinora.Platform.Application.Audit;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PostCancel;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T179 × T178 (⚠ PARA) — araçla yeniden açılan ödeme, işlem dondurulmuşken
/// zincirde onaylanır. Kaldırma (kaldırma → ödeme kararı → tamamlama) ya da
/// dakikalık tarama işlemi bir kez tamamlar; satıcıya ikinci ödeme gitmez.
/// </summary>
public sealed class ReopenedPayoutCompletionTests : OutboundRowRetryScenario
{
    [Theory]
    [InlineData(BlockchainNetwork.TRON, false)]
    [InlineData(BlockchainNetwork.TRON, true)]
    [InlineData(BlockchainNetwork.ETHEREUM, false)]
    [InlineData(BlockchainNetwork.ETHEREUM, true)]
    public async Task A_Reopened_Payout_Confirmed_During_A_Hold_Completes_The_Transaction_Once(
        BlockchainNetwork network, bool releaseDiedBeforeCompleting)
    {
        var (tx, payout) = await SeedRevertedPayoutAsync(network);
        await ReadAsync(ctx => ctx.Set<BlockchainTransaction>()
            .Where(b => b.TransactionId == tx.Id && b.Type == BlockchainTransactionType.BUYER_PAYMENT)
            .ExecuteUpdateAsync(u => u.SetProperty(b => b.PaymentOutcome, PaymentOutcome.ACCEPTED)));

        // FAILED: neither the scan nor the first attempt's hash completes anything.
        await ScanAsync();
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await ReloadAsync(tx)).Status);

        await ReopenAsync(payout.Id);
        await DispatchAsync();
        Assert.Equal("Applied", (await HoldAsync(tx)).Status.ToString());
        var extra = await SeedUndecidedPaymentAsync(tx);
        await ConfirmAsync();
        await DeliverPayoutEventAsync(tx);
        Assert.Equal(BlockchainTransactionStatus.CONFIRMED, (await ReloadRowAsync(payout.Id)).Status);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await ReloadAsync(tx)).Status);

        if (releaseDiedBeforeCompleting)
        {
            await ReleaseHoldAsync(tx);
            Clock.Advance(PaidTransactionCompleter.ScanGrace);
        }
        else
        {
            await using var ctx = CreateContext();
            var outcome = await ReleasingAdmins(ctx).ReleaseEmergencyHoldAsync(
                Admin.Id, tx.Id, new ReleaseEmergencyHoldRequest(EmergencyHoldReleaseAction.RESUME, "Devam."),
                null, CancellationToken.None);
            Assert.Equal(TransactionStatus.COMPLETED, outcome.Body!.Status);
            // The payment that arrived during the hold was decided first.
            Assert.Equal(PaymentOutcome.REFUND_QUEUED, (await ReloadRowAsync(extra)).PaymentOutcome);
        }
        await ScanAsync();
        await ScanAsync();
        await DeliverPayoutEventAsync(tx);
        await DispatchAsync();
        await ConfirmAsync();

        Assert.Equal(TransactionStatus.COMPLETED, (await ReloadAsync(tx)).Status);
        Assert.Equal(1, await ReadAsync(ctx => ctx.Set<TransactionHistory>().CountAsync(
            h => h.TransactionId == tx.Id && h.NewStatus == TransactionStatus.COMPLETED)));
        Assert.Equal(1, await ReadAsync(ctx => ctx.Set<User>().Where(u => u.Id == Seller.Id)
            .Select(u => u.CompletedTransactionCount).SingleAsync()));
        Assert.Single(await PayoutEventsAsync(tx));
        Assert.Single(Chain.Succeeded, t => string.Equals(t.To, payout.ToAddress, StringComparison.OrdinalIgnoreCase));
        await AssertRefusedAsync(RetryError.RowNotFailed, payout, () => ProposeAsync(payout.Id));
    }

    // ---------------- helpers ----------------

    private static TransactionReputationRefresher Reputation(AppDbContext ctx) => new(
        new ReputationAggregator(ctx), Mock.Of<IUserCancelCooldownEvaluator>(), Mock.Of<INonDeliveryAbuseEvaluator>());

    private PaidTransactionCompleter Completer(AppDbContext ctx) =>
        new(ctx, Reputation(ctx), Clock, NullLogger<PaidTransactionCompleter>.Instance);

    /// <summary>The hold service with every step the real host gives it.</summary>
    private AdminTransactionService ReleasingAdmins(AppDbContext ctx)
    {
        var fees = new Mock<IChargedGasFeeResolver>();
        fees.SetReturnsDefault(Task.FromResult(new ResolvedGasFee(0.5m, GasFeeSource.RuntimeEstimate)));
        var scheduling = new TimeoutSchedulingService(ctx, Mock.Of<IBackgroundJobScheduler>(), Clock);
        var validation = new AmountValidationService(
            ctx, fees.Object,
            new RefundDecisionService(new GasFeeSettingsProvider(ctx), new BlockchainNetworkSettingsProvider(ctx)),
            new RefundBlockedAlertService(new AuditLogger(ctx, Clock), new OutboxService(ctx), Clock),
            new OutboxService(ctx), scheduling, Clock, Contracts, NullLogger<AmountValidationService>.Instance);
        return new AdminTransactionService(
            ctx, new OutboxService(ctx), new AuditLogger(ctx, Clock), scheduling,
            new TimeoutFreezeService(ctx, Mock.Of<IBackgroundJobScheduler>(), scheduling, Clock),
            Mock.Of<IPostCancelMonitorStarter>(), Clock,
            new PaymentOutcomeProcessor(ctx, validation, NullLogger<PaymentOutcomeProcessor>.Instance),
            Completer(ctx));
    }

    private async Task ScanAsync()
    {
        await using var ctx = CreateContext();
        await Completer(ctx).ExecuteAsync();
    }

    /// <summary>A second payment that became final during the hold and is not decided yet.</summary>
    private Task<Guid> SeedUndecidedPaymentAsync(Transaction tx) => ReadAsync(async ctx =>
    {
        var first = await ctx.Set<BlockchainTransaction>().AsNoTracking().SingleAsync(
            b => b.TransactionId == tx.Id && b.Type == BlockchainTransactionType.BUYER_PAYMENT);
        var row = NewInbound(tx.Id, first.PaymentAddressId!.Value, tx.Network!.Value, Hash(tx.Network.Value));
        row.ToAddress = first.ToAddress;
        row.Status = BlockchainTransactionStatus.CONFIRMED;
        row.ConfirmationCount = 20;
        row.BlockNumber = 100;
        row.ConfirmedAt = Clock.GetUtcNow().UtcDateTime;
        ctx.Set<BlockchainTransaction>().Add(row);
        await ctx.SaveChangesAsync();
        return row.Id;
    });

    private Task<List<OutboxMessage>> PayoutEventsAsync(Transaction tx)
    {
        var id = tx.Id.ToString("D");
        return ReadAsync(ctx => ctx.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.EventType.Contains(nameof(PayoutCompletedEvent)) && m.Payload.Contains(id))
            .ToListAsync());
    }

    private async Task DeliverPayoutEventAsync(Transaction tx)
    {
        var message = Assert.Single(await PayoutEventsAsync(tx));
        await using var ctx = CreateContext();
        await new PayoutCompletedConsumer(ctx, Reputation(ctx), NullLogger<PayoutCompletedConsumer>.Instance)
            .Handle(JsonSerializer.Deserialize<PayoutCompletedEvent>(
                message.Payload, OutboxService.PayloadSerializerOptions)!, CancellationToken.None);
    }
}
