using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Account;
using Skinora.Transactions.Application.Wallet;
using Skinora.Users.Application.Account;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T184 — what closing an account does to the marketplace: 06 §9.11, table by table, and 02 §19.</summary>
public class AccountClosingTests : TwoChannelTestBase
{
    // ---------------- a waiting order blocks ----------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_Order_Waiting_For_The_Seller_Blocks_Closing_For_Both_Sides(bool seller)
    {
        var (listing, _) = await SaveReservedAsync();
        var userId = seller ? Seller.Id : Buyer.Id;
        await using var services = Services();

        Assert.IsType<AccountDeactivateOutcome.HasActiveTransactions>(await DeactivateAccountAsync(services, userId));
        Assert.IsType<AccountDeleteOutcome.HasActiveTransactions>(await DeleteAccountAsync(services, userId));

        var user = await ReadAsync<User>(u => u.Id == userId);
        Assert.False(user.IsDeleted || user.IsDeactivated);
        Assert.Equal(MarketplaceListingStatus.RESERVED, (await ReadListingAsync(listing.Id)).Status);
    }

    [Theory]
    [InlineData(MarketplaceOrderStatus.CLOSED)]
    [InlineData(MarketplaceOrderStatus.CONVERTED)]
    public async Task An_Order_That_Is_No_Longer_Waiting_Does_Not_Block(MarketplaceOrderStatus status)
    {
        await SaveReservedAsync(status);
        await using var services = Services();

        Assert.IsType<AccountDeleteOutcome.Success>(await DeleteAccountAsync(services, Seller.Id));
    }

    /// <summary>The "your old address is still used by N transactions" count (02 §12.3).</summary>
    [Fact]
    public async Task A_Waiting_Order_Counts_Among_The_Transactions_Using_An_Address()
    {
        await SaveReservedAsync();
        await SaveReservedAsync(MarketplaceOrderStatus.CLOSED, asset: "2");
        await using var ctx = CreateContext();
        var counter = new ActiveTransactionCounter(
            ctx, new Application.Orders.AwaitingOrders(ctx));

        Assert.Equal(1, await counter.CountActiveUsingAddressAsync(Seller.Id, WalletRole.Seller, SellerPayout, default));
        Assert.Equal(1, await counter.CountActiveUsingAddressAsync(Buyer.Id, WalletRole.Buyer, BuyerRefund, default));
        // Each side only by its own role and its own address.
        Assert.Equal(0, await counter.CountActiveUsingAddressAsync(Seller.Id, WalletRole.Seller, BuyerRefund, default));
        Assert.Equal(0, await counter.CountActiveUsingAddressAsync(Buyer.Id, WalletRole.Seller, SellerPayout, default));
        // Not wired in: the count over transactions alone, as before.
        Assert.Equal(0, await new ActiveTransactionCounter(ctx)
            .CountActiveUsingAddressAsync(Seller.Id, WalletRole.Seller, SellerPayout, default));
        Assert.False(await new UserActiveTransactionChecker(ctx).HasActiveTransactionsAsync(Seller.Id, default));
    }

    // ---------------- deactivation ----------------

    /// <summary>The listing itself is untouched; the publish condition (T189) reads the account's flag.</summary>
    [Fact]
    public async Task Deactivation_Leaves_The_Listings_And_Sets_The_Flag_The_Publish_Condition_Reads()
    {
        var active = await SaveAsync(Listing());
        var inReview = await SaveAsync(Listing("2", MarketplaceListingStatus.IN_REVIEW));
        var account = await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id);
        await using var services = Services();

        Assert.IsType<AccountDeactivateOutcome.Success>(await DeactivateAccountAsync(services, Seller.Id));

        Assert.True((await ReadAsync<User>(u => u.Id == Seller.Id)).IsDeactivated);
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(active.Id)).Status);
        Assert.Equal(MarketplaceListingStatus.IN_REVIEW, (await ReadListingAsync(inReview.Id)).Status);
        Assert.Equal(account.PublicId, (await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id)).PublicId);
    }

    // ---------------- deletion: 06 §9.11 ----------------

    [Fact]
    public async Task Deletion_Closes_Every_Open_Listing_And_Keeps_The_Item()
    {
        var active = await SaveAsync(Listing("1"));
        var inReview = await SaveAsync(Listing("2", MarketplaceListingStatus.IN_REVIEW));
        var (reserved, _) = await SaveReservedAsync(MarketplaceOrderStatus.CLOSED, asset: "3");
        await using (var ctx = CreateContext())
        {
            await ctx.Set<MarketplaceListing>().Where(l => l.Id == reserved.Id).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.PendingCloseReason, MarketplaceListingCloseReason.SELLER_REMOVED));
        }
        var alreadyClosed = Listing("4");
        (alreadyClosed.Status, alreadyClosed.CloseReason, alreadyClosed.ClosedAt) =
            (MarketplaceListingStatus.CLOSED, MarketplaceListingCloseReason.SOLD, Now.AddDays(-9));
        await SaveAsync(alreadyClosed);
        var buyers = Listing("5");
        buyers.SellerId = Buyer.Id;
        await SaveAsync(buyers);
        var review = await SaveAsync(Review(inReview.Id));
        await using var services = Services();

        Assert.IsType<AccountDeleteOutcome.Success>(await DeleteAccountAsync(services, Seller.Id));

        foreach (var (id, asset) in new[] { (active.Id, "1"), (inReview.Id, "2"), (reserved.Id, "3") })
        {
            var closed = await ReadListingAsync(id);
            Assert.Equal(
                (MarketplaceListingStatus.CLOSED, MarketplaceListingCloseReason.ACCOUNT_DELETED, Now),
                (closed.Status, closed.CloseReason!.Value, closed.ClosedAt!.Value));
            Assert.Null(closed.ActiveOrderId);
            Assert.Null(closed.PendingCloseReason);
            Assert.Equal((asset, "00"), (closed.ItemAssetId, closed.ItemCertificate));
        }
        var old = await ReadListingAsync(alreadyClosed.Id);
        Assert.Equal((MarketplaceListingCloseReason.SOLD, Now.AddDays(-9)), (old.CloseReason!.Value, old.ClosedAt!.Value));
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(buyers.Id)).Status);
        Assert.Equal(MarketplaceReviewStatus.WITHDRAWN,
            (await ReadAsync<MarketplaceReview>(r => r.Id == review.Id)).Status);
    }

    [Fact]
    public async Task Deletion_Renames_The_Marketplace_Account_Clears_Its_Measures_And_Keeps_Its_Bans()
    {
        await using (var ctx = CreateContext())
        {
            await ctx.Set<MarketplaceAccount>().Where(a => a.UserId == Seller.Id).ExecuteUpdateAsync(s => s
                .SetProperty(a => a.ApprovalSampleCount, 7)
                .SetProperty(a => a.AverageApprovalSeconds, 90)
                .SetProperty(a => a.DeliverySampleCount, 8)
                .SetProperty(a => a.DeliveryRate, 0.75m)
                .SetProperty(a => a.CompletedSaleCount, 9)
                .SetProperty(a => a.SalesBannedUntil, Now.AddDays(7))
                .SetProperty(a => a.SalesFaultsCountedFrom, Now.AddDays(-7))
                .SetProperty(a => a.BuyerBannedUntil, Now.AddDays(1)));
        }
        var (_, order) = await SaveReservedAsync(MarketplaceOrderStatus.CLOSED);
        var fault = await SaveAsync(Fault(order.Id));
        var before = await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id);
        var other = await ReadAsync<MarketplaceAccount>(a => a.UserId == Buyer.Id);
        await using var services = Services();

        Assert.IsType<AccountDeleteOutcome.Success>(await DeleteAccountAsync(services, Seller.Id));

        var after = await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id);
        Assert.NotEqual(before.PublicId, after.PublicId);
        Assert.NotEqual(Guid.Empty, after.PublicId);
        Assert.Equal(
            (0, (int?)null, 0, (decimal?)null, 0),
            (after.ApprovalSampleCount, after.AverageApprovalSeconds, after.DeliverySampleCount, after.DeliveryRate,
                after.CompletedSaleCount));
        Assert.Equal(
            (before.SalesBannedUntil, before.SalesFaultsCountedFrom, before.BuyerBannedUntil),
            (after.SalesBannedUntil, after.SalesFaultsCountedFrom, after.BuyerBannedUntil));
        Assert.Equal(Seller.Id, (await ReadAsync<MarketplaceSellerFault>(f => f.Id == fault.Id)).SellerId);
        Assert.Equal(other.PublicId, (await ReadAsync<MarketplaceAccount>(a => a.UserId == Buyer.Id)).PublicId);
    }

    [Theory]
    [InlineData(true, MarketplaceOrderStatus.CLOSED, null, BuyerRefund)]
    [InlineData(false, MarketplaceOrderStatus.CLOSED, SellerPayout, null)]
    [InlineData(true, MarketplaceOrderStatus.CONVERTED, SellerPayout, BuyerRefund)]
    [InlineData(false, MarketplaceOrderStatus.CONVERTED, SellerPayout, BuyerRefund)]
    public async Task Deletion_Empties_The_Persons_Own_Fields_On_Orders(
        bool deleteSeller, MarketplaceOrderStatus status, string? payoutLeft, string? refundLeft)
    {
        var (_, order) = await SaveReservedAsync(status);
        await using var services = Services();

        Assert.IsType<AccountDeleteOutcome.Success>(
            await DeleteAccountAsync(services, deleteSeller ? Seller.Id : Buyer.Id));

        var after = await ReadAsync<MarketplaceOrder>(o => o.Id == order.Id);
        Assert.Equal((payoutLeft, refundLeft, (string?)null),
            (after.SellerPayoutAddress, after.BuyerRefundAddress, after.BuyerTradeUrl));
        // The record of the deal itself stays.
        Assert.Equal((status, order.Number, 51.5m), (after.Status, after.Number, after.TotalAmount));
    }

    /// <summary>Whatever a table is called: nothing that names the person is left in any marketplace row.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_That_Identifies_The_Person_Is_Left_In_Any_Marketplace_Table(bool deleteSeller)
    {
        var person = deleteSeller ? Seller : Buyer;
        var (listing, order) = await SaveReservedAsync(MarketplaceOrderStatus.CLOSED);
        await SaveAsync(new MarketplaceListingNetwork { ListingId = listing.Id, Network = BlockchainNetwork.ETHEREUM });
        await SaveAsync(Review(listing.Id));
        await SaveAsync(Fault(order.Id));
        var publicId = (await ReadAsync<MarketplaceAccount>(a => a.UserId == person.Id)).PublicId;
        string[] identifying =
        [
            person.SteamId, person.SteamDisplayName, publicId.ToString(), TradeUrl,
            deleteSeller ? SellerPayout : BuyerRefund,
        ];
        Assert.Contains(identifying[^1], await DumpAsync(), StringComparison.Ordinal);
        await using var services = Services();

        Assert.IsType<AccountDeleteOutcome.Success>(await DeleteAccountAsync(services, person.Id));

        var left = await DumpAsync();
        Assert.All(identifying, value => Assert.DoesNotContain(value, left, StringComparison.Ordinal));
    }

    private MarketplaceSellerFault Fault(Guid orderId) => new()
    {
        Id = Guid.NewGuid(),
        SellerId = Seller.Id,
        BuyerId = Buyer.Id,
        OrderId = orderId,
        Kind = MarketplaceSellerFaultKind.NO_RESPONSE,
        PeriodId = Guid.NewGuid(),
        OccurredAt = Now,
    };

    /// <summary>Every marketplace table, all columns; a table without a row would prove nothing.</summary>
    private async Task<string> DumpAsync()
    {
        await using var ctx = CreateContext();
        var marketplace = ctx.Model.GetEntityTypes()
            .Select(t => t.ClrType)
            .Where(t => t.Assembly == typeof(MarketplaceAccount).Assembly)
            .ToList();
        Assert.True(marketplace.Count >= 7, "the scan found too few marketplace tables");
        var rows = new List<object>();
        foreach (var type in marketplace)
        {
            var set = (IQueryable<object>)typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!
                .MakeGenericMethod(type).Invoke(ctx, null)!;
            var found = await set.AsNoTracking().ToListAsync();
            Assert.True(found.Count > 0, $"no row to search in {type.Name}");
            rows.AddRange(found);
        }
        return string.Join("\n", rows.Select(r => JsonSerializer.Serialize(r, r.GetType(), Unescaped)));
    }

    private static readonly JsonSerializerOptions Unescaped = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // ---------------- all or nothing, first and last ----------------

    /// <summary>The marketplace's part belongs to the deletion's own transaction: it goes back with it.</summary>
    [Fact]
    public async Task A_Failed_Marketplace_Step_Takes_The_Whole_Deletion_Back()
    {
        var steps = new List<string>();
        await using var services = Services(s => s.AddScoped<IMarketplaceAccountLifecycle>(
            sp => new FailingErasure(sp.GetRequiredService<AppDbContext>(), steps)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => DeleteAccountAsync(services, Seller.Id));

        Assert.Equal(["ensure:outside", "lock:inside", "erase:inside"], steps);
        var user = await ReadAsync<User>(u => u.Id == Seller.Id);
        Assert.Equal((Seller.SteamId, false), (user.SteamId, user.IsDeleted));
    }

    [Fact]
    public async Task A_Missing_Marketplace_Row_Does_Not_Stop_The_Closing()
    {
        await using (var ctx = CreateContext())
            await ctx.Set<MarketplaceAccount>().ExecuteDeleteAsync();
        await using var services = Services();

        Assert.IsType<AccountDeactivateOutcome.Success>(await DeactivateAccountAsync(services, Buyer.Id));
        Assert.IsType<AccountDeleteOutcome.Success>(await DeleteAccountAsync(services, Seller.Id));
    }

    /// <summary>
    /// T194 (05 §12.5) — the first look at the marketplace row waits for whoever holds it, so it
    /// can be a deadlock's victim; the marketplace added it, so closing an account does not fail on it.
    /// </summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(DeadlockRetry.MaxRetries, true)]
    [InlineData(DeadlockRetry.MaxRetries, false)]
    public async Task A_Deadlock_At_The_First_Look_Does_Not_Stop_The_Closing(int deadlocks, bool deletes)
    {
        var victim = new FirstLookVictim(deadlocks);
        await using var services = Services(null, victim);

        if (deletes) Assert.IsType<AccountDeleteOutcome.Success>(await DeleteAccountAsync(services, Seller.Id));
        else Assert.IsType<AccountDeactivateOutcome.Success>(await DeactivateAccountAsync(services, Seller.Id));

        Assert.Equal(0, victim.Left);
    }

    /// <summary>The reads of the account's marketplace row before the lock fail, so many times.</summary>
    private sealed class FirstLookVictim(int times) : DbCommandInterceptor
    {
        public int Left { get; private set; } = times;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (Left == 0 || command.Transaction is not null
                || !command.CommandText.Contains("FROM [MarketplaceAccounts]", StringComparison.Ordinal))
                return ValueTask.FromResult(result);
            Left--;
            throw VictimAt.Error();
        }
    }

    private sealed class FailingErasure(AppDbContext db, List<string> steps) : IMarketplaceAccountLifecycle
    {
        private string Where => db.Database.CurrentTransaction is null ? "outside" : "inside";

        public Task EnsureAsync(Guid userId, CancellationToken cancellationToken) => Step("ensure");

        public Task LockAsync(Guid userId, CancellationToken cancellationToken) => Step("lock");

        public async Task EraseAsync(Guid userId, DateTime nowUtc, CancellationToken cancellationToken)
        {
            await Step("erase");
            throw new InvalidOperationException("marketplace step failed");
        }

        private Task Step(string name)
        {
            steps.Add($"{name}:{Where}");
            return Task.CompletedTask;
        }
    }
}
