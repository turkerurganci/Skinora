using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T178 (⚠ PARA) — backlog <c>HeldPayoutConfirmationNeverCompletes</c>: işlem
/// dondurulmuşken zincirde onaylanan satıcı ödemesi, dondurma kalkınca işlemi
/// tamamlar.
/// </summary>
public class HeldPayoutCompletionTests : HeldPayoutCompletionScenario
{
    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task Payout_Confirmed_During_A_Hold_Completes_The_Transaction_When_The_Hold_Is_Lifted(
        BlockchainNetwork network)
    {
        var tx = await SeedPayoutOnChainAsync(network);
        await HoldAsync(tx.Id);
        await ConfirmPayoutOnChainAsync();
        await DeliverPayoutEventsAsync(tx.Id);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await TransactionAsync(tx.Id)).Status);

        var outcome = await ResumeAsync(tx.Id);

        Assert.Equal(ReleaseEmergencyHoldStatus.Released, outcome.Status);
        var after = await TransactionAsync(tx.Id);
        Assert.Equal(TransactionStatus.COMPLETED, after.Status);
        Assert.NotNull(after.CompletedAt);
    }

    [Fact]
    public async Task The_Release_Answers_With_The_New_Status_And_Completes_Once()
    {
        var tx = await SeedPaidDuringHoldAsync();

        var outcome = await ResumeAsync(tx.Id);

        Assert.Equal(TransactionStatus.COMPLETED, outcome.Body!.Status);
        await AssertCompletedOnceAsync(tx.Id);
    }

    [Fact]
    public async Task Lifting_Again_Redelivering_The_Event_And_Scanning_Repeat_Nothing()
    {
        var tx = await SeedPaidDuringHoldAsync();
        await ResumeAsync(tx.Id);

        var second = await ResumeAsync(tx.Id);
        await DeliverPayoutEventsAsync(tx.Id, again: true);
        Clock.Advance(TimeSpan.FromMinutes(5));
        await ScanPaidAsync();
        await using (var ctx = CreateContext())
        {
            Assert.False(await Completer(ctx).CompleteAfterCommitAsync(tx.Id));
        }

        Assert.Equal(ReleaseEmergencyHoldStatus.NotOnHold, second.Status);
        await AssertCompletedOnceAsync(tx.Id);
    }

    [Fact]
    public async Task An_Event_Delivered_After_The_Release_Finds_The_Transaction_Completed()
    {
        var tx = await SeedPayoutOnChainAsync();
        await HoldAsync(tx.Id);
        await ConfirmPayoutOnChainAsync();

        await ResumeAsync(tx.Id);
        await DeliverPayoutEventsAsync(tx.Id);

        await AssertCompletedOnceAsync(tx.Id);
    }

    [Fact]
    public async Task A_Payout_Confirmed_After_The_Release_Is_Completed_By_Its_Event()
    {
        var tx = await SeedPayoutOnChainAsync();
        await HoldAsync(tx.Id);

        var outcome = await ResumeAsync(tx.Id);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, outcome.Body!.Status);
        await ConfirmPayoutOnChainAsync();
        await DeliverPayoutEventsAsync(tx.Id);

        await AssertCompletedOnceAsync(tx.Id);
    }

    [Theory]
    [InlineData(BlockchainTransactionStatus.PENDING)]
    [InlineData(BlockchainTransactionStatus.DETECTED)]
    [InlineData(BlockchainTransactionStatus.FAILED)]
    public async Task A_Payout_That_Is_Not_Confirmed_Completes_Nothing(BlockchainTransactionStatus payout)
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        await SeedPayoutAsync(tx, row =>
        {
            row.Status = payout;
            row.TxHash = payout == BlockchainTransactionStatus.PENDING ? null : Hash(BlockchainNetwork.TRON);
        });
        await HoldAsync(tx.Id);

        await ResumeAsync(tx.Id);
        Clock.Advance(TimeSpan.FromMinutes(5));
        await ScanPaidAsync();

        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await TransactionAsync(tx.Id)).Status);
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task Transactions_Already_Stuck_At_Installation_Are_Completed_By_The_Scan(BlockchainNetwork network)
    {
        var tx = await SeedStuckAsync(network);

        await ScanPaidAsync();
        // Olayın kendi yolu iki dakika öndedir.
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await TransactionAsync(tx.Id)).Status);
        Clock.Advance(PaidTransactionCompleter.ScanGrace);
        await ScanPaidAsync();
        await ScanPaidAsync();

        await AssertCompletedOnceAsync(tx.Id);
    }

    [Fact]
    public async Task The_Scan_Leaves_Held_Reversed_And_Unsettled_Transactions_Alone()
    {
        var held = await SeedPaidDuringHoldAsync();
        var reversed = await SeedStuckAsync();
        var unsettled = await SeedStuckAsync();
        await using (var ctx = CreateContext())
        {
            await ctx.Set<Transaction>().Where(t => t.Id == reversed.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.DeliveryReversedAt, Start.UtcDateTime));
            await ctx.Set<Transaction>().Where(t => t.Id == unsettled.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.SettlementVerifiedAt, (DateTime?)null));
        }
        Clock.Advance(TimeSpan.FromMinutes(5));

        await ScanPaidAsync();

        foreach (var tx in new[] { held, reversed, unsettled })
        {
            Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await TransactionAsync(tx.Id)).Status);
        }
    }

    [Fact]
    public async Task One_Transaction_That_Fails_Does_Not_Stop_The_Scan()
    {
        var first = await SeedStuckAsync();
        var second = await SeedStuckAsync();
        Clock.Advance(TimeSpan.FromMinutes(5));

        await using (var ctx = CreateContext())
        {
            BeforeCompletionIsSaved(ctx, () => throw new InvalidOperationException("T178: veritabanı hatası"));
            await Completer(ctx).ExecuteAsync();
        }

        var statuses = new[]
        {
            (await TransactionAsync(first.Id)).Status, (await TransactionAsync(second.Id)).Status,
        };
        Assert.Single(statuses, TransactionStatus.COMPLETED);
        await ScanPaidAsync();
        Assert.Equal(TransactionStatus.COMPLETED, (await TransactionAsync(first.Id)).Status);
        Assert.Equal(TransactionStatus.COMPLETED, (await TransactionAsync(second.Id)).Status);
    }

    // ─── yalnız kendi ödemesi ──────────────────────────────────────────

    [Fact]
    public async Task Lifting_The_Holds_Completes_Only_The_Transaction_Whose_Own_Payout_Is_Confirmed()
    {
        var (paid, unpaid) = await SeedPaidAndUnpaidUnderHoldAsync();

        var unpaidOutcome = await ResumeAsync(unpaid.Id);
        var paidOutcome = await ResumeAsync(paid.Id);

        Assert.Equal(TransactionStatus.ITEM_DELIVERED, unpaidOutcome.Body!.Status);
        Assert.Equal(TransactionStatus.COMPLETED, paidOutcome.Body!.Status);
        await AssertOnlyFirstCompletedAsync(paid, unpaid);
    }

    [Fact]
    public async Task The_Scan_Completes_Only_The_Transaction_Whose_Own_Payout_Is_Confirmed()
    {
        var (paid, unpaid) = await SeedPaidAndUnpaidUnderHoldAsync();
        // Kaldırma adımı çalışmadan süreç öldü: iş taramaya kalır.
        await ReleaseAsync(unpaid.Id);
        await ReleaseAsync(paid.Id);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await TransactionAsync(paid.Id)).Status);
        Clock.Advance(TimeSpan.FromMinutes(5));

        await ScanPaidAsync();

        await AssertOnlyFirstCompletedAsync(paid, unpaid);
    }

    // ─── satış kanalı (05 §12.2: tamamlanma iki kanalda aynıdır) ───────

    [Theory]
    [InlineData(TransactionChannel.P2P, 1)]
    [InlineData(TransactionChannel.MARKETPLACE, 0)]
    public async Task The_Release_Completes_Both_Channels_And_Counts_P2P_Only(
        TransactionChannel channel, int expectedP2PCount)
    {
        var tx = await SeedPaidDuringHoldAsync();
        await PutInChannelAsync(tx.Id, channel);

        await ResumeAsync(tx.Id);

        await AssertCompletedOnceAsync(tx.Id);
        await AssertP2PCountsAsync(expectedP2PCount);
    }

    [Theory]
    [InlineData(TransactionChannel.P2P, 1)]
    [InlineData(TransactionChannel.MARKETPLACE, 0)]
    public async Task The_Scan_Completes_Both_Channels_And_Counts_P2P_Only(
        TransactionChannel channel, int expectedP2PCount)
    {
        var tx = await SeedStuckAsync();
        await PutInChannelAsync(tx.Id, channel);
        Clock.Advance(TimeSpan.FromMinutes(5));

        await ScanPaidAsync();

        await AssertCompletedOnceAsync(tx.Id);
        await AssertP2PCountsAsync(expectedP2PCount);
    }

    // ─── T176 ödeme adımıyla birlikte ───────────────────────────────────

    [Fact]
    public async Task A_Second_Payment_And_The_Payout_That_Became_Final_During_One_Hold_Are_Both_Handled()
    {
        var tx = await SeedPaidDuringHoldAsync();
        var second = await SeedUndecidedAsync(await DepositAsync(tx.Id), Expected);

        await ResumeAsync(tx.Id);

        Assert.NotNull(await OutcomeAsync(second));
        Assert.Equal(TransactionStatus.COMPLETED, (await TransactionAsync(tx.Id)).Status);
    }

    [Fact]
    public async Task A_Failing_Payment_Step_Does_Not_Lose_The_Completion()
    {
        var tx = await SeedPaidDuringHoldAsync();
        var second = await SeedUndecidedAsync(await DepositAsync(tx.Id), Expected);
        Fees.OnEstimate = () => throw new InvalidOperationException("T178: ücret alınamadı");

        await ResumeAsync(tx.Id);

        Assert.Null(await OutcomeAsync(second));
        Assert.Equal(TransactionStatus.COMPLETED, (await TransactionAsync(tx.Id)).Status);

        Fees.OnEstimate = null;
        await ScanAsync();
        Assert.NotNull(await OutcomeAsync(second));
    }

    [Fact]
    public async Task A_Failing_Completion_Loses_Neither_The_Release_Nor_The_Payment()
    {
        var tx = await SeedPaidDuringHoldAsync();
        var second = await SeedUndecidedAsync(await DepositAsync(tx.Id), Expected);

        await using (var ctx = CreateContext())
        {
            BeforeCompletionIsSaved(ctx, () => throw new InvalidOperationException("T178: veritabanı hatası"));
            var outcome = await ReleasingAdmins(ctx).ReleaseEmergencyHoldAsync(
                Admin.Id, tx.Id, new ReleaseEmergencyHoldRequest(EmergencyHoldReleaseAction.RESUME, "Bitti."),
                null, CancellationToken.None);
            Assert.Equal(ReleaseEmergencyHoldStatus.Released, outcome.Status);
            Assert.Equal(TransactionStatus.ITEM_DELIVERED, outcome.Body!.Status);
        }

        Assert.NotNull(await OutcomeAsync(second));
        var after = await TransactionAsync(tx.Id);
        Assert.False(after.IsOnHold);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, after.Status);
        Assert.Equal(0, await CompletionHistoryCountAsync(tx.Id));

        Clock.Advance(TimeSpan.FromMinutes(5));
        await ScanPaidAsync();
        await AssertCompletedOnceAsync(tx.Id);
    }

    // ─── T172t: tamamlama hiçbir şey göndermez ─────────────────────────

    [Fact]
    public async Task Completing_Queues_And_Sends_Nothing()
    {
        var tx = await SeedPaidDuringHoldAsync();
        var before = await RowsAsync(tx.Id);

        await ResumeAsync(tx.Id);
        await DispatchAsync();

        Assert.Equal(before, await RowsAsync(tx.Id));
        Assert.Empty(Chain.Sent);
        Assert.Equal(TransactionStatus.COMPLETED, (await TransactionAsync(tx.Id)).Status);
    }

    /// <summary>İkisi de dondurulmuş; yalnız ilkinin satıcı ödemesi kesinleşti, ötekininki zincirde bekliyor.</summary>
    private async Task<(Transaction Paid, Transaction Unpaid)> SeedPaidAndUnpaidUnderHoldAsync()
    {
        var paid = await SeedPaidDuringHoldAsync();
        var unpaid = await SeedPayoutOnChainAsync();
        await HoldAsync(unpaid.Id);
        return (paid, unpaid);
    }

    private async Task AssertOnlyFirstCompletedAsync(Transaction paid, Transaction unpaid)
    {
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, (await TransactionAsync(unpaid.Id)).Status);
        Assert.Equal(0, await CompletionHistoryCountAsync(unpaid.Id));
        await AssertCompletedOnceAsync(paid.Id);
    }

    private async Task PutInChannelAsync(Guid transactionId, TransactionChannel channel)
    {
        if (channel == TransactionChannel.P2P) return;
        await using var ctx = CreateContext();
        Assert.Equal(1, await ctx.Set<Transaction>().Where(t => t.Id == transactionId)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.Channel, channel)
                .SetProperty(t => t.PaymentGraceEndsAt, Start.UtcDateTime.AddDays(-9))
                .SetProperty(t => t.DeliveryTimeoutMinutes, 1440)));
    }

    private async Task AssertP2PCountsAsync(int expected)
    {
        await using var ctx = CreateContext();
        var counts = await ctx.Set<User>()
            .Where(u => u.Id == Seller.Id || u.Id == Buyer.Id)
            .Select(u => u.P2PCompletedTransactionCount)
            .ToListAsync();
        Assert.Equal([expected, expected], counts);
    }

    private async Task<PaymentAddress> DepositAsync(Guid transactionId)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<PaymentAddress>().AsNoTracking().SingleAsync(p => p.TransactionId == transactionId);
    }

    private async Task<List<(Guid, BlockchainTransactionStatus, string?)>> RowsAsync(Guid transactionId)
    {
        await using var ctx = CreateContext();
        return (await ctx.Set<BlockchainTransaction>().AsNoTracking()
                .Where(b => b.TransactionId == transactionId)
                .OrderBy(b => b.Id)
                .ToListAsync())
            .Select(b => (b.Id, b.Status, b.TxHash))
            .ToList();
    }
}
