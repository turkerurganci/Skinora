using Microsoft.EntityFrameworkCore;
using Skinora.API.Monitoring;
using Skinora.API.Services.AdminSanctions;
using Skinora.API.Services.OutboundApprovals;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T177 (⚠ PARA, ⚠ GÜVENLİK) — yaptırım listesine giren adrese para gitmez:
/// liste taraması işlemlere sabitlenmiş adresleri de görür, gönderim her türde
/// hedef adrese son anda bakar. İlk bölüm backlog
/// <c>SanctionsScanMissesPinnedAddresses</c>'in yeniden üretimidir (commit
/// <c>dfbed62a</c>); beklentileri düzeltmeyle birlikte ters çevrildi.
/// </summary>
public sealed class SanctionedDestinationTests : SanctionedDestinationScenario
{
    public static TheoryData<BlockchainNetwork, BlockchainTransactionType> EveryType()
    {
        var data = new TheoryData<BlockchainNetwork, BlockchainTransactionType>();
        foreach (var network in Enum.GetValues<BlockchainNetwork>())
        {
            foreach (var type in SanctionedDestinations.Types) data.Add(network, type);
        }
        return data;
    }

    // =================================================================
    // The reproduction, turned round
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Pinned_Payout_Address_The_Profile_No_Longer_Carries_Is_Found_And_Not_Paid(BlockchainNetwork network)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedPinnedAsync(network);
        var payout = await SeedRowAsync(tx, BlockchainTransactionType.SELLER_PAYOUT);
        await SetProfileAddressAsync(
            Seller, WalletAddressType.PAYOUT, network, network == BlockchainNetwork.TRON ? TronHot : EvmLower);

        await ListAddressAsync(network, tx.SellerPayoutAddress!);
        await DispatchAsync();

        Assert.Single(await SanctionsFlagsAsync(Seller));
        Assert.Empty(await SanctionsFlagsAsync(Buyer));
        Assert.True((await ReloadAsync(tx)).IsOnHold);
        Assert.Empty(Chain.Sent);
        await AssertUntouchedAsync(payout);
    }

    [Theory]
    [InlineData("listing")]
    [InlineData("wallet")]
    [InlineData("login")]
    public async Task With_A_Pending_Flag_A_New_Transaction_Is_Still_Frozen(string path)
    {
        await using (var ctx = CreateContext())
        {
            await Violations(ctx).RecordWalletAttemptAsync(Seller.Id, EvmLower, "MANUAL", CancellationToken.None);
        }
        var flag = Assert.Single(await SanctionsFlagsAsync(Seller));
        var tx = await SeedPinnedAsync(BlockchainNetwork.ETHEREUM);

        await using (var ctx = CreateContext())
        {
            switch (path)
            {
                case "listing":
                    await ListAddressAsync(BlockchainNetwork.ETHEREUM, EvmLower2);
                    break;
                case "wallet":
                    await Violations(ctx).RecordWalletAttemptAsync(Seller.Id, EvmLower2, "MANUAL", CancellationToken.None);
                    break;
                default:
                    await Violations(ctx).RecordLoginAttemptAsync(Seller.SteamId, "MANUAL", CancellationToken.None);
                    break;
            }
        }

        Assert.True((await ReloadAsync(tx)).IsOnHold);
        // No second flag; the hold's audit row names the open one.
        Assert.Equal(flag.Id, Assert.Single(await SanctionsFlagsAsync(Seller)).Id);
        await using var check = CreateContext();
        var audit = await check.Set<AuditLog>().AsNoTracking()
            .SingleAsync(a => a.Action == AuditAction.FRAUD_FLAG_AUTO_HOLD && a.EntityId == tx.Id.ToString());
        Assert.Contains(flag.Id.ToString(), audit.NewValue);
    }

    [Theory]
    [MemberData(nameof(EveryType))]
    public async Task A_Listed_Address_Is_Not_Paid_And_Is_Paid_Once_It_Is_Off_The_List(
        BlockchainNetwork network, BlockchainTransactionType type)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        // A finished transaction cannot be frozen: only the recipient check is left.
        var tx = await SeedPinnedAsync(network,
            type == BlockchainTransactionType.SELLER_PAYOUT
                ? TransactionStatus.ITEM_DELIVERED : TransactionStatus.CANCELLED_ADMIN);
        var row = await SeedRowAsync(tx, type);
        var listing = await ListAddressAsync(network, row.ToAddress);
        // The payout's transaction is frozen by the scan as well; lift that so
        // the list alone is what holds it.
        if (type == BlockchainTransactionType.SELLER_PAYOUT) await ReleaseHoldAsync(tx);

        await DispatchAsync();
        await DispatchAsync();

        Assert.Empty(Chain.Sent);
        await AssertUntouchedAsync(row);

        await UnlistAddressAsync(listing);
        await DispatchAsync();

        Assert.Equal(row.ToAddress, Assert.Single(Chain.Sent).ToAddress);
        Assert.Equal(BlockchainTransactionStatus.DETECTED, (await ReloadRowAsync(row.Id)).Status);
    }

    // =================================================================
    // The scan (AD23)
    // =================================================================

    [Fact]
    public async Task A_Pinned_Refund_Address_Flags_The_Buyer_And_Freezes_The_Transaction()
    {
        var tx = await SeedPinnedAsync(BlockchainNetwork.TRON, TransactionStatus.PAYMENT_RECEIVED);

        await ListAddressAsync(BlockchainNetwork.TRON, tx.BuyerRefundAddress!);

        Assert.Single(await SanctionsFlagsAsync(Buyer));
        Assert.Empty(await SanctionsFlagsAsync(Seller));
        Assert.True((await ReloadAsync(tx)).IsOnHold);
    }

    [Fact]
    public async Task An_Open_Listings_Network_Address_Flags_The_Seller()
    {
        // Before the buyer accepts, the payout address is only on the network option.
        Guid id;
        await using (var ctx = CreateContext())
        {
            var tx = NewTransaction(Seller.Id);
            tx.SellerPayoutAddress = null;
            ctx.Set<Transaction>().Add(tx);
            ctx.Set<TransactionNetworkOption>().Add(new TransactionNetworkOption
            {
                Id = Guid.NewGuid(),
                TransactionId = tx.Id,
                Network = BlockchainNetwork.ETHEREUM,
                SellerPayoutAddress = EvmLower2,
                CreatedAt = Start.UtcDateTime,
            });
            await ctx.SaveChangesAsync();
            id = tx.Id;
        }

        await ListAddressAsync(BlockchainNetwork.ETHEREUM, EvmLower2);

        Assert.Single(await SanctionsFlagsAsync(Seller));
        await using var check = CreateContext();
        Assert.True((await check.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id)).IsOnHold);
    }

    [Fact]
    public async Task A_Finished_Transactions_Address_Flags_Nobody()
    {
        var tx = await SeedPinnedAsync(BlockchainNetwork.ETHEREUM, TransactionStatus.CANCELLED_ADMIN);

        await ListAddressAsync(BlockchainNetwork.ETHEREUM, tx.SellerPayoutAddress!);

        Assert.Empty(await SanctionsFlagsAsync(Seller));
    }

    /// <summary>
    /// The three places a pinned address is read from. SQL Server's collation
    /// calls the two spellings equal; base58 does not.
    /// </summary>
    [Fact]
    public async Task A_Pinned_Tron_Address_That_Differs_Only_In_Letter_Case_Flags_Nobody()
    {
        var other = TronAddress.ToLowerInvariant();
        var tx = await SeedPinnedAsync(BlockchainNetwork.TRON);
        await using (var ctx = CreateContext())
        {
            await ctx.Set<Transaction>().Where(t => t.Id == tx.Id).ExecuteUpdateAsync(u => u
                .SetProperty(t => t.SellerPayoutAddress, other)
                .SetProperty(t => t.BuyerRefundAddress, other));
            ctx.Set<TransactionNetworkOption>().Add(new TransactionNetworkOption
            {
                Id = Guid.NewGuid(),
                TransactionId = tx.Id,
                Network = BlockchainNetwork.TRON,
                SellerPayoutAddress = other,
                CreatedAt = Start.UtcDateTime,
            });
            await ctx.SaveChangesAsync();
        }

        await ListAddressAsync(BlockchainNetwork.TRON, TronAddress);

        Assert.Empty(await SanctionsFlagsAsync(Seller));
        Assert.Empty(await SanctionsFlagsAsync(Buyer));
        Assert.False((await ReloadAsync(tx)).IsOnHold);
    }

    /// <summary>The same of the address in the profile (T194, owed since T177).</summary>
    [Fact]
    public async Task A_Profile_Tron_Address_That_Differs_Only_In_Letter_Case_Flags_Nobody()
    {
        await SetProfileAddressAsync(Buyer, WalletAddressType.REFUND, BlockchainNetwork.TRON, TronAddress.ToLowerInvariant());

        await ListAddressAsync(BlockchainNetwork.TRON, TronAddress);

        Assert.Empty(await SanctionsFlagsAsync(Buyer));
    }

    /// <summary>
    /// The list row is saved first, so an admin closing the page must not leave
    /// the scan undone.
    /// </summary>
    [Fact]
    public async Task The_Scan_Finishes_Even_If_The_Request_Is_Cancelled_After_The_Save()
    {
        var tx = await SeedPinnedAsync(BlockchainNetwork.ETHEREUM);
        using var request = new CancellationTokenSource();
        await using var ctx = CreateContext();
        ctx.SavedChanges += (_, _) => request.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sanctions(ctx).AddAsync(
            Admin.Id, new AddSanctionedAddressRequest(EvmLower2, "ETHEREUM", "MANUAL", null), null, request.Token));

        Assert.Single(await SanctionsFlagsAsync(Seller));
        Assert.True((await ReloadAsync(tx)).IsOnHold);
    }

    // =================================================================
    // The send
    // =================================================================

    /// <summary>
    /// The batch was picked before the address was listed: only the check under
    /// the lock is left. The listing row alone is written (no scan), so no hold
    /// hides a missing check.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryType))]
    public async Task An_Address_Listed_During_The_Run_Is_Not_Paid(
        BlockchainNetwork network, BlockchainTransactionType type)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var first = await SeedPayoutAsync(await SeedDeliveredAsync(network), r =>
            r.ToAddress = network == BlockchainNetwork.TRON ? TronHot : EvmLower);
        var row = await SeedRowAsync(
            await SeedPinnedAsync(network,
                type == BlockchainTransactionType.SELLER_PAYOUT
                    ? TransactionStatus.ITEM_DELIVERED : TransactionStatus.CANCELLED_ADMIN),
            type);
        Chain.OnBroadcast = _ => InsertListingAsync(network, row.ToAddress);

        await DispatchAsync();

        Assert.Equal(first.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
        var after = await ReloadRowAsync(row.Id);
        Assert.Equal(BlockchainTransactionStatus.PENDING, after.Status);
        Assert.Null(after.DispatchStartedAt);
        Assert.Null(after.TxHash);
        Assert.Equal(0, after.RetryCount);
        // The payout's unsaved sender did not leak into the row (a deposit
        // refund's sender is saved earlier, with the daily limit's count).
        if (type == BlockchainTransactionType.SELLER_PAYOUT) Assert.Equal(string.Empty, after.FromAddress);
    }

    /// <summary>
    /// More held rows than a batch holds (20), all older than the payout.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryType))]
    public async Task Held_Rows_Take_No_Batch_Slot(BlockchainNetwork network, BlockchainTransactionType type)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var listed = Destination(network, type);
        for (var i = 0; i < 21; i++)
        {
            await SeedRowAsync(await SeedPinnedAsync(network,
                type == BlockchainTransactionType.SELLER_PAYOUT
                    ? TransactionStatus.ITEM_DELIVERED : TransactionStatus.CANCELLED_ADMIN), type);
        }
        var payout = await SeedPayoutAsync(await SeedDeliveredAsync(network), r =>
            r.ToAddress = network == BlockchainNetwork.TRON ? TronHot : EvmLower);
        await InsertListingAsync(network, listed);

        await DispatchAsync();

        Assert.Equal(payout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
    }

    [Fact]
    public async Task A_Tron_Address_That_Differs_Only_In_Letter_Case_Is_Another_Address()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedPinnedAsync(BlockchainNetwork.TRON);
        await SeedRowAsync(tx, BlockchainTransactionType.SELLER_PAYOUT);
        // SQL Server's collation calls the two equal; base58 does not.
        await InsertListingAsync(BlockchainNetwork.TRON, tx.SellerPayoutAddress!.ToLowerInvariant());

        await DispatchAsync();

        Assert.Single(Chain.Sent);
    }

    [Fact]
    public async Task An_Address_Listed_On_The_Other_Network_Holds_Nothing()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedPinnedAsync(BlockchainNetwork.ETHEREUM);
        await SeedRowAsync(tx, BlockchainTransactionType.SELLER_PAYOUT);
        await InsertListingAsync(BlockchainNetwork.TRON, tx.SellerPayoutAddress!);

        await DispatchAsync();

        Assert.Single(Chain.Sent);
    }

    // =================================================================
    // Approval screen (AD40 – AD42) and the alarm
    // =================================================================

    [Fact]
    public async Task The_Approval_List_Names_The_Reason_Even_For_An_Approved_Row_And_Approval_Is_Refused()
    {
        // The scan freezes the transaction too; the list outlasts the hold, so it is the named reason.
        var approvedTx = await SeedPinnedAsync(BlockchainNetwork.TRON);
        var approved = await SeedRowAsync(approvedTx, BlockchainTransactionType.SELLER_PAYOUT);
        Assert.Null((await ApproveAsync(approved.Id)).Error);
        var waiting = await SeedRowAsync(
            await SeedPinnedAsync(BlockchainNetwork.TRON), BlockchainTransactionType.SELLER_PAYOUT);
        var other = await SeedRowAsync(
            await SeedPinnedAsync(BlockchainNetwork.ETHEREUM), BlockchainTransactionType.SELLER_PAYOUT);
        Assert.Null((await ApproveAsync(other.Id)).Error);

        var listing = await ListAddressAsync(BlockchainNetwork.TRON, approved.ToAddress);

        var rows = await ApprovalRowsAsync();
        Assert.Equal([approved.Id, waiting.Id], rows.Select(r => r.BlockchainTransactionId));
        Assert.All(rows, r => Assert.Equal(OutboundBlockReason.DESTINATION_SANCTIONED, r.BlockReason));

        var refused = await ApproveAsync(waiting.Id);
        Assert.Equal(ApprovalError.TransactionBlocked, refused.Error);
        Assert.Equal(OutboundBlockReason.DESTINATION_SANCTIONED, refused.BlockReason);
        Assert.Null((await ReloadRowAsync(waiting.Id)).ApprovedAt);
        await DispatchAsync();
        Assert.DoesNotContain(Chain.Sent, s => s.ToAddress == approved.ToAddress);

        await UnlistAddressAsync(listing);
        Assert.Equal(waiting.Id, Assert.Single(await ApprovalRowsAsync()).BlockchainTransactionId);
    }

    [Fact]
    public async Task An_Approved_Held_Row_Is_Listed_However_Long_The_Queue_Is()
    {
        var held = await SeedRowAsync(
            await SeedPinnedAsync(BlockchainNetwork.TRON), BlockchainTransactionType.SELLER_PAYOUT,
            r => r.CreatedAt = Start.UtcDateTime.AddHours(1));
        Assert.Null((await ApproveAsync(held.Id)).Error);
        await using (var ctx = CreateContext())
        {
            var transactions = Enumerable.Range(0, 200)
                .Select(_ => NewTransaction(Seller.Id)).ToList();
            ctx.Set<Transaction>().AddRange(transactions);
            ctx.Set<BlockchainTransaction>().AddRange(transactions.Select(t => new BlockchainTransaction
            {
                Id = Guid.NewGuid(),
                TransactionId = t.Id,
                Network = BlockchainNetwork.ETHEREUM,
                Type = BlockchainTransactionType.EXCESS_REFUND,
                FromAddress = string.Empty,
                ToAddress = EvmBuyer,
                Amount = 1m,
                Token = StablecoinType.USDT,
                Status = BlockchainTransactionStatus.PENDING,
                CreatedAt = Start.UtcDateTime,
            }));
            await ctx.SaveChangesAsync();
        }
        await InsertListingAsync(BlockchainNetwork.TRON, held.ToAddress);

        var rows = await ApprovalRowsAsync();

        Assert.Equal(201, rows.Count);
        Assert.Equal(OutboundBlockReason.DESTINATION_SANCTIONED,
            Assert.Single(rows, r => r.BlockchainTransactionId == held.Id).BlockReason);
    }

    /// <summary>
    /// "The payout may have left" sends a person to the chain and has its own
    /// alarm; the list must not hide it.
    /// </summary>
    [Fact]
    public async Task A_Refund_Whose_Payout_May_Have_Left_Names_That_Before_The_List()
    {
        var tx = await SeedPinnedAsync(BlockchainNetwork.ETHEREUM, TransactionStatus.CANCELLED_ADMIN);
        await SeedRowAsync(tx, BlockchainTransactionType.SELLER_PAYOUT, r => r.DispatchStartedAt = Start.UtcDateTime);
        var refund = await SeedRowAsync(tx, BlockchainTransactionType.BUYER_REFUND);
        await InsertListingAsync(BlockchainNetwork.ETHEREUM, refund.ToAddress);

        Assert.Equal(OutboundBlockReason.PAYOUT_MAY_HAVE_LEFT,
            Assert.Single(await ApprovalRowsAsync(), r => r.BlockchainTransactionId == refund.Id).BlockReason);
        Assert.Equal(OutboundBlockReason.PAYOUT_MAY_HAVE_LEFT, (await ApproveAsync(refund.Id)).BlockReason);
    }

    /// <summary>AD42 says it at once, like AD41: a release would send nothing.</summary>
    [Fact]
    public async Task A_Limit_Held_Refund_To_A_Listed_Address_Is_Marked_And_Its_Release_Refused()
    {
        var refund = await SeedRowAsync(
            await SeedPinnedAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN),
            BlockchainTransactionType.LATE_PAYMENT_REFUND,
            r => r.DepositRefundLimitHeldAt = Start.UtcDateTime);
        var free = await SeedRowAsync(
            await SeedPinnedAsync(BlockchainNetwork.ETHEREUM, TransactionStatus.CANCELLED_ADMIN),
            BlockchainTransactionType.LATE_PAYMENT_REFUND,
            r => r.DepositRefundLimitHeldAt = Start.UtcDateTime);
        async Task<Dictionary<Guid, OutboundBlockReason?>> HeldAsync()
        {
            await using var ctx = CreateContext();
            return (await Approvals(ctx).ListPendingAsync(CancellationToken.None))
                .LimitHeldRows.ToDictionary(r => r.BlockchainTransactionId, r => r.BlockReason);
        }
        async Task<LimitReleaseResult> ReleaseAsync()
        {
            await using var ctx = CreateContext();
            return await Approvals(ctx).ReleaseDailyLimitAsync(Admin.Id, refund.Id, null, CancellationToken.None);
        }
        var listing = await ListAddressAsync(BlockchainNetwork.TRON, refund.ToAddress);

        var held = await HeldAsync();
        Assert.Equal(OutboundBlockReason.DESTINATION_SANCTIONED, held[refund.Id]);
        Assert.Null(held[free.Id]);
        Assert.Equal(LimitReleaseError.DestinationSanctioned, (await ReleaseAsync()).Error);
        Assert.Null((await ReloadRowAsync(refund.Id)).DepositRefundLimitReleasedAt);
        Assert.Equal(0, await CountAuditAsync(AuditAction.DEPOSIT_REFUND_LIMIT_RELEASED));

        await UnlistAddressAsync(listing);
        Assert.Null((await HeldAsync())[refund.Id]);
        Assert.Null((await ReleaseAsync()).Error);
    }

    /// <summary>
    /// AD42 names what the admin can act on: a row that is released already, or not held at all,
    /// is not explained with the list (T194, owed since T177).
    /// </summary>
    [Fact]
    public async Task A_Release_That_Is_Not_Needed_Says_So_Before_The_List()
    {
        async Task<LimitReleaseError?> ReleaseAsync(DateTime? heldAt, DateTime? releasedAt)
        {
            var refund = await SeedRowAsync(
                await SeedPinnedAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN),
                BlockchainTransactionType.LATE_PAYMENT_REFUND,
                r => (r.DepositRefundLimitHeldAt, r.DepositRefundLimitReleasedAt, r.DepositRefundLimitReleasedByAdminId) =
                    (heldAt, releasedAt, releasedAt is null ? null : Admin.Id));
            await using var ctx = CreateContext();
            return (await Approvals(ctx).ReleaseDailyLimitAsync(Admin.Id, refund.Id, null, CancellationToken.None)).Error;
        }
        var now = Start.UtcDateTime;
        await InsertListingAsync(
            BlockchainNetwork.TRON, Destination(BlockchainNetwork.TRON, BlockchainTransactionType.LATE_PAYMENT_REFUND));

        Assert.Equal(LimitReleaseError.AlreadyReleased, await ReleaseAsync(now, now));
        Assert.Equal(LimitReleaseError.RowNotHeld, await ReleaseAsync(null, null));
        Assert.Equal(LimitReleaseError.DestinationSanctioned, await ReleaseAsync(now, null));
    }

    /// <summary>Released first, listed afterwards: the dispatcher's own check is what is left.</summary>
    [Fact]
    public async Task A_Limit_Release_Does_Not_Get_A_Refund_Past_The_List()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var refund = await SeedRowAsync(
            await SeedPinnedAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN),
            BlockchainTransactionType.LATE_PAYMENT_REFUND,
            r => r.DepositRefundLimitHeldAt = Start.UtcDateTime);
        await using (var ctx = CreateContext())
        {
            Assert.Null((await Approvals(ctx).ReleaseDailyLimitAsync(
                Admin.Id, refund.Id, null, CancellationToken.None)).Error);
        }
        await InsertListingAsync(BlockchainNetwork.TRON, refund.ToAddress);

        await DispatchAsync();

        Assert.Empty(Chain.Sent);
    }

    [Fact]
    public async Task A_Hold_Or_Dispute_Is_Named_Only_When_The_Recipient_Is_Not_Listed()
    {
        var tx = await SeedPinnedAsync(BlockchainNetwork.ETHEREUM);
        await SeedRowAsync(tx, BlockchainTransactionType.SELLER_PAYOUT);
        await HoldAsync(tx);
        Assert.Equal(OutboundBlockReason.TRANSACTION_ON_HOLD, Assert.Single(await ApprovalRowsAsync()).BlockReason);

        await InsertListingAsync(BlockchainNetwork.ETHEREUM, tx.SellerPayoutAddress!);

        Assert.Equal(OutboundBlockReason.DESTINATION_SANCTIONED, Assert.Single(await ApprovalRowsAsync()).BlockReason);
    }

    /// <summary>T172t's rule is untouched: a payout on the refund path is closed, listed or not.</summary>
    [Fact]
    public async Task A_Superseded_Payout_To_A_Listed_Address_Is_Still_Closed()
    {
        var tx = await SeedPinnedAsync(BlockchainNetwork.ETHEREUM, TransactionStatus.REFUNDED);
        var payout = await SeedRowAsync(tx, BlockchainTransactionType.SELLER_PAYOUT);
        await InsertListingAsync(BlockchainNetwork.ETHEREUM, payout.ToAddress);

        await DispatchAsync();

        Assert.Empty(Chain.Sent);
        var closed = await ReloadRowAsync(payout.Id);
        Assert.Equal(BlockchainTransactionStatus.FAILED, closed.Status);
        Assert.StartsWith(PayoutRefundExclusivity.SupersededPayoutCode, closed.ErrorMessage);
    }

    /// <summary>One series per row, the same one every run, 0 when it may leave; also while sending is paused.</summary>
    [Fact]
    public async Task The_Alarm_Gauge_Follows_Each_Held_Row()
    {
        var tx = await SeedPinnedAsync(BlockchainNetwork.TRON, TransactionStatus.CANCELLED_ADMIN);
        var row = await SeedRowAsync(tx, BlockchainTransactionType.EXCESS_REFUND);
        var second = await SeedRowAsync(tx, BlockchainTransactionType.LATE_PAYMENT_REFUND);
        var listing = await ListAddressAsync(BlockchainNetwork.TRON, row.ToAddress);
        await SetSettingAsync(OutboundDispatchPause.PausedKey, "true");
        double Value(BlockchainTransaction r) => PrometheusOutboundQueueObserver.SanctionedDestination
            .WithLabels(r.Network.ToString(), r.Type.ToString(), r.Id.ToString("D")).Value;
        int Series() => PrometheusOutboundQueueObserver.SanctionedDestination.GetAllLabelValues()
            .Count(l => l[2] == row.Id.ToString("D"));

        await DispatchWithGaugesAsync();
        await DispatchWithGaugesAsync();
        Assert.Equal((1d, 1d, 1), (Value(row), Value(second), Series()));

        await UnlistAddressAsync(listing);
        await DispatchWithGaugesAsync();
        Assert.Equal((0d, 0d, 1), (Value(row), Value(second), Series()));
    }

    /// <summary>A held row waits for a person, not for the network or an approval.</summary>
    [Fact]
    public async Task A_Held_Row_Is_In_Neither_The_Stalled_Queue_Nor_The_Awaiting_Approval_Count()
    {
        var row = await SeedRowAsync(
            await SeedPinnedAsync(BlockchainNetwork.ETHEREUM, TransactionStatus.CANCELLED_ADMIN),
            BlockchainTransactionType.LATE_PAYMENT_REFUND);
        await InsertListingAsync(BlockchainNetwork.ETHEREUM, row.ToAddress);
        var queue = new CountingQueue();

        await using (var ctx = CreateContext()) await Dispatcher(ctx, queue: queue).ExecuteAsync();
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        await using (var ctx = CreateContext()) await Dispatcher(ctx, queue: queue).ExecuteAsync();

        Assert.Equal((0, 0), (queue.Pending, queue.Awaiting));
        Assert.Equal(new SanctionedDestinationRow(row.Id, row.Network, row.Type), Assert.Single(queue.Held));
    }

    [Fact]
    public void Every_Row_That_Pays_A_User_Is_Checked() =>
        Assert.Equal(OutboundApprovalGate.ApprovalTypes.Order(), SanctionedDestinations.Types.Order());

    private async Task DispatchWithGaugesAsync()
    {
        await using var ctx = CreateContext();
        await Dispatcher(ctx, queue: new PrometheusOutboundQueueObserver()).ExecuteAsync();
    }

    private async Task<IReadOnlyList<OutboundApprovalRowDto>> ApprovalRowsAsync()
    {
        await using var ctx = CreateContext();
        return (await Approvals(ctx).ListPendingAsync(CancellationToken.None)).Rows;
    }

    private sealed class CountingQueue : IOutboundQueueObserver
    {
        public int Pending { get; private set; }
        public int Awaiting { get; private set; }
        public IReadOnlyCollection<SanctionedDestinationRow> Held { get; private set; } = [];

        public void Report(BlockchainNetwork network, int pendingRows, double oldestPendingSeconds, double? alarmSeconds) =>
            Pending += pendingRows;

        public void ReportAwaitingApproval(BlockchainNetwork network, int awaitingRows, double oldestAwaitingSeconds) =>
            Awaiting += awaitingRows;

        public void ReportSanctionedDestinations(IReadOnlyCollection<SanctionedDestinationRow> rows) => Held = rows;
    }
}
