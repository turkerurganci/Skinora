using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Skinora.Disputes.Application.Disputes;
using Skinora.Fraud.Application.Flags;
using Skinora.Fraud.Application.Sanctions;
using Skinora.Platform.Domain.Entities;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.MultiAccount;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;
using Xunit.Abstractions;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T177 — listeye ekleme ile gönderim ve listeye ekleme ile adres değiştirme
/// aynı ana denk gelirse: gerçek SQL Server'da iki ayrı veritabanı işlemi.
/// </summary>
public sealed class SanctionedDestinationRaceTests(ITestOutputHelper output) : SanctionedDestinationScenario
{
    private static readonly TimeSpan StillWaiting = TimeSpan.FromSeconds(2);

    // =================================================================
    // Listing vs dispatch
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionType.SELLER_PAYOUT)]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionType.BUYER_REFUND)]
    [InlineData(BlockchainNetwork.TRON, BlockchainTransactionType.LATE_PAYMENT_REFUND)]
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.SELLER_PAYOUT)]
    [InlineData(BlockchainNetwork.ETHEREUM, BlockchainTransactionType.LATE_PAYMENT_REFUND)]
    public async Task A_Send_Waits_For_An_Uncommitted_Listing_And_Then_Sees_It(
        BlockchainNetwork network, BlockchainTransactionType type)
    {
        var row = await SeedRowAsync(
            await SeedPinnedAsync(network,
                type == BlockchainTransactionType.SELLER_PAYOUT
                    ? TransactionStatus.ITEM_DELIVERED : TransactionStatus.CANCELLED_ADMIN),
            type);
        await using var writer = CreateContext();
        await using var listing = await writer.Database.BeginTransactionAsync();
        writer.Set<SanctionedAddress>().Add(NewListing(network, row.ToAddress));
        await writer.SaveChangesAsync();

        var claim = Task.Run(async () =>
        {
            await using var ctx = CreateContext();
            return PayoutRefundExclusivity.Applies(type)
                ? await PayoutRefundExclusivity.ClaimAsync(
                    ctx, new ActiveDisputeReader(ctx), row.Id, row.TransactionId, type, Start.UtcDateTime,
                    CancellationToken.None)
                : await PayoutRefundExclusivity.ClaimOtherRefundAsync(
                    ctx, row.Id, row.TransactionId, SingleAttemptSends.Applies(network, type), Start.UtcDateTime,
                    CancellationToken.None);
        });
        Assert.NotSame(claim, await Task.WhenAny(claim, Task.Delay(StillWaiting)));

        await listing.CommitAsync();
        var result = await claim;
        Assert.False(result.Granted);
        Assert.Equal(OutboundBlockReason.DESTINATION_SANCTIONED, result.Block);
        Assert.Null((await ReloadRowAsync(row.Id)).DispatchStartedAt);
    }

    /// <summary>The recipient check runs under the transaction's lock (T172t's), for every type.</summary>
    [Fact]
    public async Task The_Claim_Of_Another_Refund_Takes_The_Transactions_Lock()
    {
        var tx = await SeedPinnedAsync(BlockchainNetwork.ETHEREUM, TransactionStatus.CANCELLED_ADMIN);
        var row = await SeedRowAsync(tx, BlockchainTransactionType.LATE_PAYMENT_REFUND);
        await using var holder = CreateContext();
        await using var held = await holder.Database.BeginTransactionAsync();
        await holder.Set<Transaction>().Where(t => t.Id == tx.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.ItemName, "locked"));

        var claim = Task.Run(async () =>
        {
            await using var ctx = CreateContext();
            return await PayoutRefundExclusivity.ClaimOtherRefundAsync(
                ctx, row.Id, tx.Id, singleAttempt: false, Start.UtcDateTime, CancellationToken.None);
        });
        Assert.NotSame(claim, await Task.WhenAny(claim, Task.Delay(StillWaiting)));

        await held.CommitAsync();
        Assert.True((await claim).Granted);
    }

    /// <summary>
    /// A payout leaves in the moment the flag is written: the save that lost is
    /// done over, so the owner is flagged and the transaction frozen all the same.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Send_During_The_Freeze_Does_Not_Undo_It(bool flagAlreadyOpen)
    {
        if (flagAlreadyOpen)
        {
            await using var before = CreateContext();
            await Violations(before).RecordWalletAttemptAsync(Seller.Id, EvmLower, "MANUAL", CancellationToken.None);
        }
        var tx = await SeedPinnedAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedRowAsync(tx, BlockchainTransactionType.SELLER_PAYOUT);

        await using var ctx = CreateContext();
        var flags = new FlagsWithASendInBetween(Flags(ctx), async () =>
        {
            await using var sender = CreateContext();
            Assert.True((await PayoutRefundExclusivity.ClaimAsync(
                sender, new ActiveDisputeReader(sender), payout.Id, tx.Id, payout.Type, Start.UtcDateTime,
                CancellationToken.None)).Granted);
        });
        await new SanctionsViolationHandler(flags, ctx)
            .RecordRetroactiveMatchAsync(Seller.Id, EvmLower2, "MANUAL", CancellationToken.None);

        Assert.Single(await SanctionsFlagsAsync(Seller));
        Assert.True((await ReloadAsync(tx)).IsOnHold);
        Assert.Equal(1, await CountAuditAsync(AuditAction.FRAUD_FLAG_AUTO_HOLD));
    }

    /// <summary>
    /// Another writer holds one of the user's two transactions and wants the
    /// other: the holds and that writer deadlock, and the holds are the victim.
    /// </summary>
    [Fact]
    public async Task A_Deadlock_During_The_Freeze_Does_Not_Undo_It()
    {
        var pair = new[]
            {
                await SeedPinnedAsync(BlockchainNetwork.ETHEREUM),
                await SeedPinnedAsync(BlockchainNetwork.ETHEREUM),
            }
            // EF saves rows of one table in key order.
            .OrderBy(t => t.Id).ToList();
        await using var rival = CreateContext();
        Task? rivalDone = null;
        Task Lock(Transaction t) => rival.Set<Transaction>().Where(x => x.Id == t.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, x => x.UpdatedAt));

        await using var ctx = CreateContext();
        var flags = new FlagsWithASendInBetween(Flags(ctx), async () =>
        {
            var held = await rival.Database.BeginTransactionAsync();
            await rival.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY HIGH");
            await Lock(pair[1]);
            rivalDone = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                await Lock(pair[0]);
                await held.RollbackAsync();
            });
        });
        await new SanctionsViolationHandler(flags, ctx)
            .RecordRetroactiveMatchAsync(Seller.Id, EvmLower2, "MANUAL", CancellationToken.None);
        await rivalDone!;

        Assert.Equal(2, flags.Stagings);
        Assert.Single(await SanctionsFlagsAsync(Seller));
        Assert.All(pair, t => Assert.True(ReloadAsync(t).GetAwaiter().GetResult().IsOnHold));
    }

    /// <summary>
    /// The real thing, many times over: the payout either left before the
    /// listing or waits untouched. The owner is flagged and frozen either way.
    /// </summary>
    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task Listing_And_Dispatch_At_The_Same_Moment(BlockchainNetwork network)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        int sent = 0, held = 0, runsCutOff = 0;
        for (var round = 0; round < 25; round++)
        {
            var tx = await SeedPinnedAsync(network);
            var payout = await SeedRowAsync(tx, BlockchainTransactionType.SELLER_PAYOUT);
            using var start = new Barrier(2);
            var delay = round % 8;

            var send = Task.Run(async () =>
            {
                start.SignalAndWait();
                try
                {
                    await DispatchAsync();
                }
                catch (Exception ex) when ((ex as SqlException ?? ex.GetBaseException() as SqlException)?.Number == 1205)
                {
                    // The claim and the holds of several transactions can
                    // deadlock; the run ends there with nothing sent, and the
                    // next minute's run takes the row.
                    Interlocked.Increment(ref runsCutOff);
                    await DispatchAsync();
                }
            });
            var list = Task.Run(async () =>
            {
                start.SignalAndWait();
                await Task.Delay(delay);
                return await ListAddressAsync(network, payout.ToAddress);
            });
            await send;
            var listing = await list;

            var sentInRace = Chain.Sent.Any(s => s.BlockchainTransactionId == payout.Id);
            if (sentInRace) sent++; else held++;
            Assert.Single(await SanctionsFlagsAsync(Seller));
            var after = await ReloadAsync(tx);
            Assert.True(after.IsOnHold, $"round {round}: not frozen (sent: {sentInRace})");
            if (!sentInRace) await AssertUntouchedAsync(payout);

            // Listed for good now: nothing more leaves, hold or no hold.
            await ReleaseHoldAsync(tx);
            var before = Chain.Sent.Count;
            await DispatchAsync();
            Assert.Equal(before, Chain.Sent.Count);

            // Out of the way of the next round.
            await UnlistAddressAsync(listing);
            await using var ctx = CreateContext();
            await ctx.Set<BlockchainTransaction>().Where(b => b.Id == payout.Id && b.TxHash == null)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.Status, BlockchainTransactionStatus.FAILED));
        }
        output.WriteLine($"{network}: sent first {sent}, listed first {held}, runs cut off by a deadlock {runsCutOff}");
    }

    // =================================================================
    // Listing vs address change
    // =================================================================

    [Fact]
    public async Task An_Address_Listed_Between_The_Check_And_The_Save_Is_Not_Stored()
    {
        var tx = await SeedPinnedAsync(BlockchainNetwork.TRON);
        await using var ctx = CreateContext();
        // The whole AD23 call, scan included, runs after the first look: it finds nobody.
        var sanctions = new CheckWithSomethingAfter(ctx, look: 1, () => ListAddressAsync(BlockchainNetwork.ETHEREUM, EvmLower));

        var result = await Wallets(ctx, sanctions).UpdateWalletAsync(
            Seller.Id, WalletRole.Seller, BlockchainNetwork.ETHEREUM, EvmLower,
            confirmedWithoutChecksum: true, reAuthValidated: true, CancellationToken.None);

        Assert.Equal(WalletUpdateStatus.SanctionsMatch, result.Status);
        await using var check = CreateContext();
        Assert.False(await check.Set<UserWalletAddress>().AnyAsync(w => w.UserId == Seller.Id));
        Assert.Single(await SanctionsFlagsAsync(Seller));
        Assert.True((await ReloadAsync(tx)).IsOnHold);
    }

    [Fact]
    public async Task An_Address_Change_Waits_For_An_Uncommitted_Listing_And_Then_Sees_It()
    {
        await using var writer = CreateContext();
        await using var listing = await writer.Database.BeginTransactionAsync();
        await using var ctx = CreateContext();
        var sanctions = new CheckWithSomethingAfter(ctx, look: 1, async () =>
        {
            writer.Set<SanctionedAddress>().Add(NewListing(BlockchainNetwork.ETHEREUM, EvmLower));
            await writer.SaveChangesAsync();
        });

        var change = Task.Run(() => Wallets(ctx, sanctions).UpdateWalletAsync(
            Seller.Id, WalletRole.Seller, BlockchainNetwork.ETHEREUM, EvmLower,
            confirmedWithoutChecksum: true, reAuthValidated: true, CancellationToken.None));
        Assert.NotSame(change, await Task.WhenAny(change, Task.Delay(StillWaiting)));

        await listing.CommitAsync();
        Assert.Equal(WalletUpdateStatus.SanctionsMatch, (await change).Status);
        Assert.Single(await SanctionsFlagsAsync(Seller));
    }

    [Fact]
    public async Task A_Listing_Waits_For_An_Uncommitted_Address_Change_And_Then_Sees_It()
    {
        await using var ctx = CreateContext();
        Task<Guid>? listing = null;
        // After the second look, before the commit: the scan runs into the unsaved address.
        var sanctions = new CheckWithSomethingAfter(ctx, look: 2, async () =>
        {
            listing = Task.Run(() => ListAddressAsync(BlockchainNetwork.ETHEREUM, EvmLower));
            Assert.NotSame(listing, await Task.WhenAny(listing, Task.Delay(StillWaiting)));
        });

        var result = await Wallets(ctx, sanctions).UpdateWalletAsync(
            Seller.Id, WalletRole.Seller, BlockchainNetwork.ETHEREUM, EvmLower,
            confirmedWithoutChecksum: true, reAuthValidated: true, CancellationToken.None);
        await listing!;

        Assert.Equal(WalletUpdateStatus.Success, result.Status);
        Assert.Single(await SanctionsFlagsAsync(Seller));
    }

    /// <summary>Whichever comes first, the user who ends up with the listed address is flagged.</summary>
    [Fact]
    public async Task Listing_And_Address_Change_At_The_Same_Moment()
    {
        int stored = 0, refused = 0;
        for (var round = 0; round < 25; round++)
        {
            var user = new User { Id = Guid.NewGuid(), SteamId = $"765611980100{round:D5}", SteamDisplayName = "T177" };
            await using (var seed = CreateContext())
            {
                seed.Set<User>().Add(user);
                await seed.SaveChangesAsync();
            }
            var address = "0x" + (round + 1).ToString("x").PadLeft(40, 'c');
            using var start = new Barrier(2);
            var delay = round % 8;

            var change = Task.Run(async () =>
            {
                await using var ctx = CreateContext();
                start.SignalAndWait();
                return await Wallets(ctx, RealCheck(ctx)).UpdateWalletAsync(
                    user.Id, WalletRole.Seller, BlockchainNetwork.ETHEREUM, address,
                    confirmedWithoutChecksum: true, reAuthValidated: false, CancellationToken.None);
            });
            var list = Task.Run(async () =>
            {
                start.SignalAndWait();
                await Task.Delay(delay);
                await ListAddressAsync(BlockchainNetwork.ETHEREUM, address);
            });
            var result = await change;
            await list;

            if (result.Status == WalletUpdateStatus.Success) stored++; else refused++;
            await using var check = CreateContext();
            Assert.Equal(result.Status == WalletUpdateStatus.Success,
                await check.Set<UserWalletAddress>().AnyAsync(w => w.UserId == user.Id));
            Assert.True((await SanctionsFlagsAsync(user)).Count == 1, $"round {round}: {result.Status} without a flag");
        }
        output.WriteLine($"address stored first {stored}, listed first {refused}");
    }

    private WalletAddressService Wallets(AppDbContext ctx, IWalletSanctionsCheck sanctions) => new(
        ctx, new WalletAddressValidator(), sanctions, Violations(ctx),
        Mock.Of<IActiveTransactionCounter>(), Mock.Of<IMultiAccountDetector>(),
        Clock, NullLogger<WalletAddressService>.Instance);

    private static DbWalletSanctionsCheck RealCheck(AppDbContext ctx) => new(new SanctionedAddressLookup(ctx));

    /// <summary>The real check; something else happens right after its n-th answer.</summary>
    private sealed class CheckWithSomethingAfter(AppDbContext ctx, int look, Func<Task> then) : IWalletSanctionsCheck
    {
        private int _looks;

        public async Task<WalletSanctionsDecision> EvaluateAsync(
            BlockchainNetwork network, string walletAddress, CancellationToken cancellationToken)
        {
            var answer = await RealCheck(ctx).EvaluateAsync(network, walletAddress, cancellationToken);
            if (++_looks == look) await then();
            return answer;
        }
    }

    /// <summary>The real service; a send of the user's payout is claimed between its first staging and the save.</summary>
    private sealed class FlagsWithASendInBetween(IFraudFlagService inner, Func<Task> send) : IFraudFlagService
    {
        private bool _sent;

        public int Stagings { get; private set; }

        private async Task<T> ThenSendAsync<T>(Task<T> staged)
        {
            var result = await staged;
            Stagings++;
            if (!_sent)
            {
                _sent = true;
                await send();
            }
            return result;
        }

        public Task<Guid> StageAccountFlagAsync(
            Guid userId, FraudFlagType type, string details, Guid actorId, ActorType actorType,
            bool cascadeEmergencyHold, string? emergencyHoldReason, CancellationToken cancellationToken) =>
            ThenSendAsync(inner.StageAccountFlagAsync(
                userId, type, details, actorId, actorType, cascadeEmergencyHold, emergencyHoldReason, cancellationToken));

        public Task<bool> StageActiveTransactionHoldsAsync(
            Guid userId, Guid flagId, Guid actorId, ActorType actorType, string emergencyHoldReason,
            CancellationToken cancellationToken) =>
            ThenSendAsync(inner.StageActiveTransactionHoldsAsync(
                userId, flagId, actorId, actorType, emergencyHoldReason, cancellationToken));

        public Task<Guid> StageTransactionFlagAsync(
            Guid userId, Guid transactionId, FraudFlagType type, string details, Guid actorId, ActorType actorType,
            CancellationToken cancellationToken) =>
            inner.StageTransactionFlagAsync(userId, transactionId, type, details, actorId, actorType, cancellationToken);

        public Task<ApproveFlagOutcome> ApproveAsync(
            Guid flagId, Guid adminId, string? note, CancellationToken cancellationToken) =>
            inner.ApproveAsync(flagId, adminId, note, cancellationToken);

        public Task<RejectFlagOutcome> RejectAsync(
            Guid flagId, Guid adminId, string? note, CancellationToken cancellationToken) =>
            inner.RejectAsync(flagId, adminId, note, cancellationToken);
    }
}
