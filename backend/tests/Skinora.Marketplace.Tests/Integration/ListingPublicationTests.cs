using Microsoft.EntityFrameworkCore;
using Skinora.Fraud.Application.Account;
using Skinora.Fraud.Domain.Entities;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T189 (⚠ GÜVENLİK) — every condition of the publication rule (02 §24.2) hides
/// the listing, and putting it right brings the listing back.
/// </summary>
public class ListingPublicationTests : MarketplaceBrowseTestBase
{
    private const string CooldownKey = "wallet.payout_address_cooldown_hours";
    private const string LimitKey = "marketplace.seller_undelivered_limit";
    private const string NewLimitKey = "marketplace.seller_undelivered_limit_new_account";

    private User _seller = null!;
    private User _buyer = null!;
    private MarketplaceListing _listing = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        await MarketplaceSeed.OpenAsync(context);
        await MarketplaceSeed.SetAsync(context, CooldownKey, "24");
        await MarketplaceSeed.SetAsync(context, "new_account_period_days", "30");
        _seller = await MarketplaceSeed.SellerAsync(context);
        _buyer = await MarketplaceSeed.SellerAsync(context, "Buyer");
        var product = MarketplaceSeed.Product();
        _listing = MarketplaceSeed.Listing(_seller, product);
        context.AddRange(product, _listing);
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task Each_Condition_Hides_The_Listing_And_Brings_It_Back()
    {
        Assert.Equal([_listing.Id], await PublishedAsync());

        var wrong = new List<string>();
        foreach (var (name, hide, restore) in Conditions())
        {
            await ChangeAsync(hide);
            if ((await PublishedAsync()).Count != 0) wrong.Add($"{name}: still listed");
            await ChangeAsync(restore);
            if ((await PublishedAsync()).Count != 1) wrong.Add($"{name}: did not come back");
        }
        Assert.Empty(wrong);
    }

    private IEnumerable<(string Name, Func<AppDbContext, Task> Hide, Func<AppDbContext, Task> Restore)> Conditions()
    {
        var past = DateTime.UtcNow.AddMinutes(-1);
        var future = DateTime.UtcNow.AddHours(1);

        // --- The marketplace and its networks ---
        yield return ("marketplace closed", db => MarketplaceSeed.OpenAsync(db, false), db => MarketplaceSeed.OpenAsync(db));
        yield return ("marketplace switch unreadable",
            db => MarketplaceSeed.SetAsync(db, "marketplace.enabled", "yes"), db => MarketplaceSeed.OpenAsync(db));
        yield return ("only network off",
            db => MarketplaceSeed.SetAsync(db, "marketplace.ethereum.enabled", "false"),
            db => MarketplaceSeed.SetAsync(db, "marketplace.ethereum.enabled", "true"));
        yield return ("payout queue limit", Network(s => s.QueueClosedAt = past), Network(s => s.QueueClosedAt = null));
        yield return ("order cap", Network(s => s.OrderCapClosedAt = past), Network(s => s.OrderCapClosedAt = null));

        // --- The listing ---
        foreach (var status in new[] { MarketplaceListingStatus.IN_REVIEW, MarketplaceListingStatus.RESERVED, MarketplaceListingStatus.CLOSED })
            yield return ($"status {status}", Listing(l => SetStatus(l, status)), Listing(l => SetStatus(l, MarketplaceListingStatus.ACTIVE)));
        yield return ("expired", Listing(l => l.ExpiresAt = past), Listing(l => l.ExpiresAt = future));
        yield return ("accepts no open network",
            db => db.Set<MarketplaceListingNetwork>().ExecuteUpdateAsync(s => s.SetProperty(n => n.Network, BlockchainNetwork.TRON)),
            db => db.Set<MarketplaceListingNetwork>().ExecuteUpdateAsync(s => s.SetProperty(n => n.Network, BlockchainNetwork.ETHEREUM)));

        // --- The seller's marketplace state ---
        yield return ("not selling", Account(a => a.IsSelling = false), Account(a => a.IsSelling = true));
        yield return ("no response", Account(a => a.NoResponseSince = past), Account(a => a.NoResponseSince = null));
        yield return ("private inventory", Account(a => a.InventoryPrivateSince = past), Account(a => a.InventoryPrivateSince = null));
        yield return ("sales ban, ending by itself", Account(a => a.SalesBannedUntil = future), Account(a => a.SalesBannedUntil = past));
        yield return ("seller review",
            async db =>
            {
                var review = MarketplaceSeed.SellerReview(_seller.Id);
                db.Add(review);
                await db.SaveChangesAsync();
                await Account(a => a.ActiveSellerReviewId = review.Id)(db);
            },
            Account(a => a.ActiveSellerReviewId = null));
        foreach (var result in new[] { TradeEligibilitySnapshot.UNKNOWN, TradeEligibilitySnapshot.NOT_ELIGIBLE })
            yield return ($"trade {result}", Account(a => a.TradeEligibility = result), Account(a => a.TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE));

        // --- The seller's account ---
        yield return ("no authenticator", Seller(u => u.MobileAuthenticatorVerified = false), Seller(u => u.MobileAuthenticatorVerified = true));
        yield return ("suspended", Seller(u => u.IsSuspended = true), Seller(u => u.IsSuspended = false));
        yield return ("deactivated", Seller(u => u.IsDeactivated = true), Seller(u => u.IsDeactivated = false));
        yield return ("deleted", Seller(u => u.IsDeleted = true), Seller(u => u.IsDeleted = false));
        foreach (var status in new[] { ReviewStatus.PENDING, ReviewStatus.APPROVED })
            yield return ($"account flag {status}", AddFlag(status), db => db.Set<FraudFlag>().ExecuteUpdateAsync(s => s
                .SetProperty(f => f.Status, ReviewStatus.REJECTED)
                .SetProperty(f => f.ReviewedAt, past).SetProperty(f => f.ReviewedByAdminId, _buyer.Id)));

        // --- The payout address ---
        yield return ("no payout address",
            db => db.Set<UserWalletAddress>().Where(w => w.UserId == _seller.Id).ExecuteDeleteAsync(),
            db => Task.FromResult(db.Add(MarketplaceSeed.Address(_seller.Id, BlockchainNetwork.ETHEREUM, MarketplaceSeed.EthereumAddress))));
        yield return ("only a refund address", Address(w => w.Type = WalletAddressType.REFUND), Address(w => w.Type = WalletAddressType.PAYOUT));
        yield return ("payout address waiting",
            Address(w => w.ChangedAt = DateTime.UtcNow.AddHours(-23)), Address(w => w.ChangedAt = DateTime.UtcNow.AddHours(-25)));

        // --- Open orders and other sales of the item ---
        yield return ("5 open orders", Sales(5), EndSales(TransactionStatus.ITEM_DELIVERED));
        yield return ("5 paid orders", Sales(5, TransactionStatus.PAYMENT_RECEIVED), EndSales(TransactionStatus.CANCELLED_SELLER));
        yield return ("3 open orders of a new account",
            async db => { await Seller(u => u.CreatedAt = DateTime.UtcNow.AddDays(-29))(db); await Sales(3)(db); },
            Seller(u => u.CreatedAt = DateTime.UtcNow.AddDays(-31)));
        yield return ("open P2P sale of the item",
            db => Task.FromResult(db.Add(MarketplaceSeed.Sale(_seller.Id, TransactionStatus.CREATED, TransactionChannel.P2P, _listing.ItemAssetId))),
            db => db.Set<Transaction>().Where(t => t.ItemAssetId == _listing.ItemAssetId).ExecuteDeleteAsync());
        yield return ("running order for the item",
            db => Task.FromResult(db.Add(MarketplaceSeed.Order(_listing, _buyer.Id))),
            db => db.Set<MarketplaceOrder>().ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, MarketplaceOrderStatus.CLOSED)
                .SetProperty(o => o.CloseReason, MarketplaceOrderCloseReason.BUYER_WITHDREW)
                .SetProperty(o => o.ClosedAt, past)
                .SetProperty(o => o.BuyerTradeUrl, (string?)null)));
    }

    /// <summary>What must not hide a listing: the neighbours of the conditions above.</summary>
    [Fact]
    public async Task Things_That_Are_Not_Conditions_Do_Not_Hide_The_Listing()
    {
        await ChangeAsync(async db =>
        {
            // One order below the limit; delivered and P2P sales are not counted (02 §24.6).
            await Sales(4)(db);
            db.AddRange(Enumerable.Range(0, 6).Select(_ =>
                MarketplaceSeed.Sale(_seller.Id, TransactionStatus.ITEM_DELIVERED, TransactionChannel.MARKETPLACE)));
            db.AddRange(Enumerable.Range(0, 6).Select(_ =>
                MarketplaceSeed.Sale(_seller.Id, TransactionStatus.PAYMENT_RECEIVED, TransactionChannel.P2P)));
            // The same asset number at another seller; this item's finished sale.
            db.Add(MarketplaceSeed.Sale(_buyer.Id, TransactionStatus.CREATED, TransactionChannel.P2P, _listing.ItemAssetId));
            db.Add(MarketplaceSeed.Sale(_seller.Id, TransactionStatus.REFUNDED, TransactionChannel.P2P, _listing.ItemAssetId));
            // Marketplace purchase ban and P2P cancel cooldown (02 §24.1).
            await Account(a => a.BuyerBannedUntil = DateTime.UtcNow.AddDays(1))(db);
            // Somebody else's flag.
            db.Add(Flag(_buyer.Id, ReviewStatus.PENDING));
        });

        Assert.Equal([_listing.Id], await PublishedAsync());
    }

    [Fact]
    public async Task A_Network_Is_Sellable_Only_From_Its_Own_Minimum_And_With_Its_Own_Address()
    {
        await ChangeAsync(async db =>
        {
            await MarketplaceSeed.SetAsync(db, "marketplace.tron.enabled", "true");
            await MarketplaceSeed.SetAsync(db, "marketplace.tron.order_cap", "5");
            db.Add(new MarketplaceListingNetwork { ListingId = _listing.Id, Network = BlockchainNetwork.TRON });
        });
        Assert.Equal(["ETHEREUM"], await SellableAsync());

        await ChangeAsync(db => Task.FromResult(
            db.Add(MarketplaceSeed.Address(_seller.Id, BlockchainNetwork.TRON, MarketplaceSeed.TronAddress))));
        Assert.Equal(["TRON", "ETHEREUM"], await SellableAsync());

        await ChangeAsync(Listing(l => l.Price = 49.99m));
        Assert.Equal(["ETHEREUM"], await SellableAsync());

        // One network falls, the listing stays on the other; both fall, it goes.
        await ChangeAsync(Listing(l => l.Price = 50m));
        await ChangeAsync(Network(s => s.QueueClosedAt = DateTime.UtcNow));
        Assert.Equal(["TRON"], await SellableAsync());
        await ChangeAsync(db => MarketplaceSeed.SetAsync(db, "marketplace.tron.order_cap", "0"));
        Assert.Empty(await SellableAsync());
        Assert.Empty(await PublishedAsync());
    }

    /// <summary>Only TRON has a minimum in the settings today; the rule holds for each network.</summary>
    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task Below_The_Networks_Minimum_The_Listing_Is_Not_On_Sale(BlockchainNetwork network)
    {
        await ChangeAsync(db => db.Set<MarketplaceListingNetwork>().ExecuteUpdateAsync(s => s.SetProperty(n => n.Network, network)));
        if (network == BlockchainNetwork.TRON)
            await ChangeAsync(db => Task.FromResult(db.Add(MarketplaceSeed.Address(_seller.Id, network, MarketplaceSeed.TronAddress))));

        await using var ctx = CreateContext();
        var terms = await Terms(ctx).GetAsync(default);
        Task<int> CountAsync(decimal minimum) =>
            Publication(ctx).PublishedListings(terms with { Networks = [new(network, true, minimum)] }).CountAsync();
        Assert.Equal(1, await CountAsync(50m));
        Assert.Equal(0, await CountAsync(50.000001m));
    }

    /// <summary>06 §9.7 — a value written past the settings page must not widen a limit.</summary>
    [Theory]
    [InlineData(LimitKey, "100000")]
    [InlineData(LimitKey, "0")]
    [InlineData(LimitKey, "-1")]
    [InlineData(LimitKey, "7.5")]
    [InlineData(LimitKey, "many")]
    [InlineData(LimitKey, null)]
    public async Task An_Unusable_Order_Limit_Reads_As_The_Default(string key, string? value)
    {
        await ChangeAsync(async db =>
        {
            await MarketplaceSeed.SetAsync(db, key, value);
            await Sales(5)(db);
        });
        Assert.Empty(await PublishedAsync());

        await ChangeAsync(async db => db.Remove(await db.Set<Transaction>().FirstAsync()));
        Assert.Single(await PublishedAsync());
    }

    [Fact]
    public async Task A_New_Account_Never_Gets_More_Than_The_Ordinary_Limit()
    {
        await ChangeAsync(async db =>
        {
            await MarketplaceSeed.SetAsync(db, NewLimitKey, "50");
            await MarketplaceSeed.SetAsync(db, LimitKey, "2");
            await Seller(u => u.CreatedAt = DateTime.UtcNow)(db);
            await Sales(2)(db);
        });
        Assert.Empty(await PublishedAsync());
    }

    /// <summary>The list and the P2P check must agree on what a flagged account is.</summary>
    [Fact]
    public async Task The_Flagged_Accounts_Are_Those_The_Checker_Reports()
    {
        await ChangeAsync(db =>
        {
            db.AddRange(Flag(_seller.Id, ReviewStatus.REJECTED), Flag(_buyer.Id, ReviewStatus.APPROVED));
            return Task.CompletedTask;
        });

        await using var ctx = CreateContext();
        Assert.Equal([_buyer.Id], await new FlaggedAccountsQuery(ctx).FlaggedUserIds().ToListAsync());
        Assert.True(await new AccountFlagChecker(ctx).HasActiveAccountFlagAsync(_buyer.Id, default));
        Assert.False(await new AccountFlagChecker(ctx).HasActiveAccountFlagAsync(_seller.Id, default));
    }

    // ---------------- helpers ----------------

    private async Task<List<string>> SellableAsync()
    {
        await using var db = CreateContext();
        var terms = await Terms(db).GetAsync(default);
        var networks = await Publication(db).SellableNetworks(terms).Select(n => n.Network).ToListAsync();
        return networks.Order().Select(n => n.ToString()).ToList();
    }

    private static void SetStatus(MarketplaceListing listing, MarketplaceListingStatus status)
    {
        listing.Status = status;
        listing.ActiveOrderId = status == MarketplaceListingStatus.RESERVED ? Guid.NewGuid() : null;
        listing.ClosedAt = status == MarketplaceListingStatus.CLOSED ? DateTime.UtcNow : null;
        listing.CloseReason = status == MarketplaceListingStatus.CLOSED ? MarketplaceListingCloseReason.SELLER_REMOVED : null;
    }

    private Func<AppDbContext, Task> Listing(Action<MarketplaceListing> change) =>
        async db => change(await db.Set<MarketplaceListing>().SingleAsync(l => l.Id == _listing.Id));

    private Func<AppDbContext, Task> Account(Action<MarketplaceAccount> change) =>
        async db => change(await db.Set<MarketplaceAccount>().SingleAsync(a => a.UserId == _seller.Id));

    private Func<AppDbContext, Task> Seller(Action<User> change) =>
        async db => change(await db.Set<User>().IgnoreQueryFilters().SingleAsync(u => u.Id == _seller.Id));

    private Func<AppDbContext, Task> Address(Action<UserWalletAddress> change) =>
        async db => change(await db.Set<UserWalletAddress>().SingleAsync(w => w.UserId == _seller.Id));

    private static Func<AppDbContext, Task> Network(Action<MarketplaceNetworkState> change) =>
        async db => change(await db.Set<MarketplaceNetworkState>().SingleAsync(s => s.Network == BlockchainNetwork.ETHEREUM));

    private Func<AppDbContext, Task> Sales(int count, TransactionStatus status = TransactionStatus.SELLER_CONFIRMED) => db =>
    {
        db.AddRange(Enumerable.Range(0, count).Select(_ =>
            MarketplaceSeed.Sale(_seller.Id, status, TransactionChannel.MARKETPLACE)));
        return Task.CompletedTask;
    };

    private static Func<AppDbContext, Task> EndSales(TransactionStatus status) => db => status == TransactionStatus.ITEM_DELIVERED
        ? db.Set<Transaction>().ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, status))
        : db.Set<Transaction>().ExecuteDeleteAsync();

    private Func<AppDbContext, Task> AddFlag(ReviewStatus status) => db => Task.FromResult(db.Add(Flag(_seller.Id, status)));

    private FraudFlag Flag(Guid userId, ReviewStatus status) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        Scope = FraudFlagScope.ACCOUNT_LEVEL,
        Type = FraudFlagType.MULTI_ACCOUNT,
        Status = status,
        Details = "{}",
        ReviewedAt = status == ReviewStatus.PENDING ? null : DateTime.UtcNow,
        ReviewedByAdminId = status == ReviewStatus.PENDING ? null : _buyer.Id,
    };
}
