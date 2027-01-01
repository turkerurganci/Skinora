using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T193 (5) — the buyer's limits (02 §24.6) with the seeded numbers, for an old and a new
/// account, one below the limit and on it. The counts are literals: a test that read the
/// settings would agree with whatever they are changed to.
/// </summary>
public class BuyerLimitTests : BuyingTestBase
{
    private Task MakeAccountAsync(bool isNew) =>
        ChangeBuyerAsync(u => u.CreatedAt = isNew ? Now.AddDays(-30).AddSeconds(1) : Now.AddDays(-30));

    // ---------------- open orders ----------------

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    public async Task Open_Orders_Are_Those_Waiting_For_The_Seller_And_For_The_Payment(bool isNew, int limit)
    {
        await MakeAccountAsync(isNew);
        await using var services = Buying();
        // Not open: paid, ended, or not of the marketplace.
        await SavePurchaseAsync(TransactionStatus.PAYMENT_RECEIVED, paidAt: Now.AddHours(-1));
        await SavePurchaseAsync(TransactionStatus.SELLER_CONFIRMED, channel: TransactionChannel.P2P);
        await SaveOtherOrderAsync(closeReason: MarketplaceOrderCloseReason.SELLER_REJECTED);
        await SavePurchaseAsync(TransactionStatus.SELLER_CONFIRMED);
        for (var i = 0; i < limit - 2; i++) await SaveOtherOrderAsync((await SaveSellerAsync(i)).Id);

        Placed(await BuyAsync(services));
        await ReleaseOfferAsync();
        await SaveOtherOrderAsync((await SaveSellerAsync(9)).Id);
        var refused = await BuyAsync(services);

        Assert.Equal("OPEN_ORDER_LIMIT_REACHED", refused.Refusal?.Code);
        Assert.Equal($$"""{"limit":{{limit}}}""", Details(refused)!.ToJsonString());
        Assert.Equal(0, BuyMemory.TakeFailed());
        Assert.Equal("OPEN_ORDER_LIMIT_REACHED", Assert.Single((await CheckoutAsync(services)).Value!.Blockers).Code);
    }

    // ---------------- one order per seller ----------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_Order_Waits_For_One_Seller(bool isNew)
    {
        await MakeAccountAsync(isNew);
        await using var services = Buying();
        var other = await SaveSellerAsync(1);
        await SaveOtherOrderAsync(closeReason: MarketplaceOrderCloseReason.BUYER_WITHDREW);
        await SaveOtherOrderAsync(other.Id);
        Placed(await BuyAsync(services));
        await ReleaseOfferAsync();

        var waiting = await SaveOtherOrderAsync();
        var refused = await BuyAsync(services);

        Assert.Equal("ORDER_PENDING_WITH_SELLER", refused.Refusal?.Code);
        Assert.Equal($$"""{"orderId":"{{waiting.Id}}"}""", Details(refused)!.ToJsonString());
        Assert.Equal(0, BuyMemory.TakeFailed());
        Assert.Equal("ORDER_PENDING_WITH_SELLER", Assert.Single((await CheckoutAsync(services)).Value!.Blockers).Code);
    }

    /// <summary>The buyer's own order holds the listing: "somebody else took it" would be wrong.</summary>
    [Fact]
    public async Task A_Listing_The_Buyer_Already_Ordered_Is_The_Buyers()
    {
        await using var services = Buying();
        var placed = Placed(await BuyAsync(services));

        var refused = await BuyAsync(services);

        Assert.Equal("ORDER_PENDING_WITH_SELLER", refused.Refusal?.Code);
        Assert.Equal($$"""{"orderId":"{{placed.OrderId}}"}""", Details(refused)!.ToJsonString());
    }

    // ---------------- given up before the approval, not paid after it ----------------

    /// <summary>The edge of the 24 hours, and which endings are the buyer's.</summary>
    [Theory]
    [InlineData(false, 5)]
    [InlineData(true, 3)]
    public async Task Orders_The_Buyer_Gave_Up_Stop_The_Next_For_24_Hours(bool isNew, int limit)
    {
        await MakeAccountAsync(isNew);
        await using var services = Buying();
        // Not the buyer's doing, or 24 hours ago.
        foreach (var reason in Enum.GetValues<MarketplaceOrderCloseReason>())
        {
            if (reason is not (MarketplaceOrderCloseReason.BUYER_WITHDREW or MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK))
                await SaveOtherOrderAsync(closeReason: reason, closedAt: Now.AddHours(-1));
        }
        await SaveOtherOrderAsync(closeReason: MarketplaceOrderCloseReason.BUYER_WITHDREW, closedAt: Now.AddHours(-24));
        // The oldest of them ends the ban one second from now.
        await SaveOtherOrderAsync(closeReason: MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK, closedAt: Now.AddHours(-24).AddSeconds(1));
        for (var i = 2; i < limit; i++)
            await SaveOtherOrderAsync(closeReason: MarketplaceOrderCloseReason.BUYER_WITHDREW, closedAt: Now.AddHours(-i));

        Assert.Equal(1, Placed(await BuyAsync(services)).RemainingWithdrawals);
        await ReleaseOfferAsync();
        await SaveOtherOrderAsync(closeReason: MarketplaceOrderCloseReason.BUYER_WITHDREW, closedAt: Now.AddMinutes(-1));

        await AssertBannedAsync(services, Now.AddSeconds(1));
        Clock.Advance(TimeSpan.FromSeconds(1));
        Placed(await BuyAsync(services));
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 2)]
    public async Task Orders_That_Were_Not_Paid_Stop_The_Next_For_24_Hours(bool isNew, int limit)
    {
        await MakeAccountAsync(isNew);
        await using var services = Buying();
        // Paid late, ended by others, P2P, or 24 hours ago.
        await SavePurchaseAsync(TransactionStatus.CANCELLED_TIMEOUT, Now.AddHours(-1), paidAt: Now.AddHours(-2));
        await SavePurchaseAsync(TransactionStatus.CANCELLED_SELLER, Now.AddHours(-1));
        await SavePurchaseAsync(TransactionStatus.CANCELLED_ADMIN, Now.AddHours(-1));
        await SavePurchaseAsync(TransactionStatus.CANCELLED_TIMEOUT, Now.AddHours(-1), channel: TransactionChannel.P2P);
        await SavePurchaseAsync(TransactionStatus.CANCELLED_TIMEOUT, Now.AddHours(-24));
        await SavePurchaseAsync(TransactionStatus.CANCELLED_BUYER, Now.AddHours(-24).AddSeconds(1));
        for (var i = 2; i < limit; i++) await SavePurchaseAsync(TransactionStatus.CANCELLED_TIMEOUT, Now.AddHours(-i));

        Placed(await BuyAsync(services));
        await ReleaseOfferAsync();
        await SavePurchaseAsync(TransactionStatus.CANCELLED_TIMEOUT, Now.AddMinutes(-1));

        await AssertBannedAsync(services, Now.AddSeconds(1));
        Clock.Advance(TimeSpan.FromSeconds(1));
        Placed(await BuyAsync(services));
    }

    /// <summary>
    /// T194 — the ban whoever closes orders writes decides alone: the orders that led to it
    /// neither make it longer nor stop the buyer again when it is over.
    /// </summary>
    [Fact]
    public async Task A_Ban_Ends_At_Its_Time()
    {
        await using var services = Buying();
        await ChangeAccountAsync(a => a.BuyerBannedUntil = Now.AddHours(30), Buyer.Id);
        for (var i = 0; i < 5; i++)
            await SaveOtherOrderAsync(closeReason: MarketplaceOrderCloseReason.BUYER_WITHDREW, closedAt: Now.AddHours(-1));
        await AssertBannedAsync(services, Now.AddHours(30));

        await ChangeAccountAsync(a => a.BuyerBannedUntil = Now.AddHours(1), Buyer.Id);
        await AssertBannedAsync(services, Now.AddHours(1));
        Clock.Advance(TimeSpan.FromHours(1));
        Placed(await BuyAsync(services));
    }

    /// <summary>Doğrulama S4-7 (13) — the same for the orders that were not paid, up to the very end of the ban (T197).</summary>
    [Fact]
    public async Task A_Ban_Settles_The_Unpaid_Orders_Too()
    {
        await using var services = Buying();
        await ChangeAccountAsync(a => a.BuyerBannedUntil = Now.AddHours(1), Buyer.Id);
        foreach (var minutes in new[] { -60, -30, 60 })
            await SavePurchaseAsync(TransactionStatus.CANCELLED_TIMEOUT, Now.AddMinutes(minutes));
        await AssertBannedAsync(services, Now.AddHours(1));

        Clock.Advance(TimeSpan.FromHours(1));
        Placed(await BuyAsync(services));
    }

    private async Task AssertBannedAsync(Microsoft.Extensions.DependencyInjection.ServiceProvider services, DateTime until)
    {
        var steamReads = Steam.Purchases.Count;
        var refused = await BuyAsync(services);
        Assert.Equal("BUYER_MARKET_BANNED", refused.Refusal?.Code);
        Assert.Equal(until, (DateTime)Details(refused)!["bannedUntil"]!);
        Assert.Equal((steamReads, 0), (Steam.Purchases.Count, BuyMemory.TakeFailed()));
        Assert.Equal("BUYER_MARKET_BANNED", Assert.Single((await CheckoutAsync(services)).Value!.Blockers).Code);
    }

    // ---------------- failed attempts ----------------

    /// <summary>Which limit is asked for; how it counts is in <c>RedisBuyMemoryTests</c>.</summary>
    [Theory]
    [InlineData(false, 10)]
    [InlineData(true, 7)]
    public async Task After_Too_Many_Failed_Attempts_Nothing_Is_Asked_And_Nothing_More_Is_Counted(bool isNew, int limit)
    {
        await SetAsync("marketplace.failed_buy_attempt_limit_new_account", "7");
        await MakeAccountAsync(isNew);
        // Would be counted, were it asked.
        await ChangeBuyerAsync(u => u.SteamTradeUrl = null);
        BuyMemory.BlockedFor = 1234;
        await using var services = Buying();

        var refused = await BuyAsync(services);

        Assert.Equal(("BUY_ATTEMPT_LIMIT_REACHED", 1234), (refused.Refusal?.Code, refused.Refusal?.RetryAfterSeconds));
        Assert.Equal((0, 0, 0), (Steam.Purchases.Count, TradeHold.Asked, BuyMemory.TakeFailed()));
        var blocker = Assert.Single((await CheckoutAsync(services)).Value!.Blockers);
        Assert.Equal("BUY_ATTEMPT_LIMIT_REACHED", blocker.Code);
        Assert.Equal([limit], BuyMemory.LimitsAsked.Distinct());
    }

    /// <summary>The offer is free again; the order placed on it never was.</summary>
    private async Task ReleaseOfferAsync()
    {
        await ChangeOfferAsync(l => (l.Status, l.ActiveOrderId) = (MarketplaceListingStatus.ACTIVE, null));
        await ChangeAsync(db => db.Set<MarketplaceOrder>().Where(o => o.ListingId == Offer.Id).ExecuteDeleteAsync());
    }
}
