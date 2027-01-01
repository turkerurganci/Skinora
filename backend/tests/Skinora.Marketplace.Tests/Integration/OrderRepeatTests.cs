using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T193 (8 — ⚠ PARA): the answer was lost and the browser asks again. One request, one order,
/// whatever has changed since; and one person's request says nothing to another.
/// </summary>
public class OrderRepeatTests : BuyingTestBase
{
    [Fact]
    public async Task The_Same_Request_Gets_The_Same_Order_And_Nothing_Is_Asked_Again()
    {
        await using var services = Buying();
        var request = Purchase();
        var first = Placed(await BuyAsync(services, request));
        // None of this matters to an order that is there.
        NetworkFees.Ethereum = 5m;
        BuyMemory.BlockedFor = 100;
        await ChangeBuyerAsync(u => u.SteamTradeUrl = null);
        await SaveAsync(Flag(Buyer.Id));
        await ChangeAccountAsync(a => a.BuyerBannedUntil = Now.AddHours(1), Buyer.Id);

        var again = await BuyAsync(services, request);

        Assert.Equal((false, first.OrderId, "51.00"), (again.IsNew, again.Value!.OrderId, again.Value.TotalAmount));
        await AssertOneOrderAsync();
        Assert.Single(Published<MarketplaceOrderCreatedEvent>());
        Assert.Equal((1, 0), (Steam.Purchases.Count, BuyMemory.TakeFailed()));
    }

    /// <summary>
    /// ⚠ The document has no rule for an id that comes back with something else. Answering with
    /// the old order would read as "your new terms were accepted".
    /// </summary>
    [Fact]
    public async Task The_Same_Id_For_Something_Else_Is_Refused()
    {
        var other = await SaveAsync(OfferOf((await SaveSellerAsync(1)).Id, "555"));
        await using var services = Buying();
        var request = Purchase();
        Placed(await BuyAsync(services, request));
        Steam.Purchases.Clear();

        foreach (var changed in new[]
                 {
                     request with { ListingId = other.Id }, request with { Network = "TRON" },
                     request with { ExpectedPrice = "50.01" }, request with { ExpectedTotal = "51.01" },
                 })
            Assert.Equal((changed, "REQUEST_ID_REUSED"), (changed, (await BuyAsync(services, changed)).Refusal?.Code));

        await AssertOneOrderAsync();
        Assert.Equal((0, 0), (Steam.Purchases.Count, BuyMemory.TakeFailed()));
    }

    /// <summary>⚠ GÜVENLİK — an id is looked up together with its buyer.</summary>
    [Fact]
    public async Task Somebody_Elses_Request_Id_Shows_Nothing_And_Stops_Nothing()
    {
        var stranger = await SaveBuyerAsync(1);
        var free = await SaveAsync(OfferOf((await SaveSellerAsync(1)).Id, "555"));
        Steam.Items = [Item(Asset), Item("555")];
        await using var services = Buying();
        var request = Purchase();
        var placed = Placed(await BuyAsync(services, request));

        var same = await BuyAsync(services, request, stranger.Id);
        Assert.Equal("LISTING_TAKEN", same.Refusal?.Code);
        Assert.DoesNotContain($"{placed.OrderId}", Details(same)!.ToJsonString());

        var own = Placed(await BuyAsync(services, request with { ListingId = free.Id }, stranger.Id));
        Assert.NotEqual(placed.OrderId, own.OrderId);
    }

    [Fact]
    public async Task While_The_First_Still_Runs_The_Second_Is_Told_To_Wait()
    {
        await using var services = Buying();
        var request = Purchase();
        var (first, letGo) = await StartBuyingAsync(services, request);

        var second = await BuyAsync(services, request);
        // Another request of the same buyer is not held up by it.
        var other = await BuyAsync(services, Purchase(total: "1.00"));
        letGo.TrySetResult();

        Assert.Equal(("ORDER_REQUEST_IN_PROGRESS", 2), (second.Refusal?.Code, second.Refusal?.RetryAfterSeconds));
        Assert.Equal("ORDER_TOTAL_CHANGED", other.Refusal?.Code);
        var placed = Placed(await first);
        Assert.Equal(placed.OrderId, (await BuyAsync(services, request)).Value!.OrderId);
        Assert.Equal((1, 0), (Steam.Purchases.Count, BuyMemory.Running));
    }

    /// <summary>A refused request leaves nothing behind: the same id may be used once more.</summary>
    [Fact]
    public async Task After_A_Refusal_The_Same_Id_Can_Still_Place_The_Order()
    {
        await using var services = Buying();
        var request = Purchase();
        await ChangeBuyerAsync(u => u.SteamTradeUrl = null);
        Assert.Equal("BUYER_TRADE_URL_MISSING", (await BuyAsync(services, request)).Refusal?.Code);
        await ChangeBuyerAsync(u => u.SteamTradeUrl = BuyerTradeUrl);

        Placed(await BuyAsync(services, request));
    }

    // ---------------- the order has gone on meanwhile ----------------

    /// <summary>⚠ GÜVENLİK — the buyer hears that the seller cannot go on, never why (07 §13.7).</summary>
    [Theory]
    [InlineData(MarketplaceOrderCloseReason.BUYER_WITHDREW, null, "BUYER_WITHDREW")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_REJECTED, null, "SELLER_REJECTED")]
    // The buyer's own block is told in full.
    [InlineData(MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK, null, "BUYER_SIDE_BLOCK", "MOBILE_AUTHENTICATOR_REQUIRED")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_SIDE_BLOCK, null, "SELLER_CANNOT_COMPLETE")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_INVENTORY_PRIVATE, null, "SELLER_CANNOT_COMPLETE")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW, null, "SELLER_UNAVAILABLE")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_SALES_BAN, null, "SELLER_UNAVAILABLE")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_LIMIT_REACHED, null, "SELLER_UNAVAILABLE")]
    [InlineData(MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED, MarketplaceRestrictedParty.SELLER, "SELLER_UNAVAILABLE")]
    [InlineData(MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED, MarketplaceRestrictedParty.BUYER, "OWN_ACCOUNT_RESTRICTED")]
    public async Task A_Closed_Order_Comes_Back_With_The_Reason_A_Buyer_May_Know(
        MarketplaceOrderCloseReason reason, MarketplaceRestrictedParty? restricted, string code, string? detail = null)
    {
        await using var services = Buying();
        var request = Purchase();
        Placed(await BuyAsync(services, request));
        await ChangeOfferAsync(l => (l.Status, l.ActiveOrderId) = (MarketplaceListingStatus.ACTIVE, null));
        await ChangeOrderAsync(o =>
        {
            (o.Status, o.CloseReason, o.RestrictedParty) = (MarketplaceOrderStatus.CLOSED, reason, restricted);
            (o.ClosedAt, o.BuyerTradeUrl) = (Now, null);
            FillReason(o);
        });

        var view = (await BuyAsync(services, request)).Value!;

        Assert.Equal(("CLOSED", null, code, detail), (view.Stage, view.RemainingSeconds, view.Closing?.Code, view.Closing?.Detail));
        Assert.Empty(view.Actions);
        Assert.Equal(["ORDER_CREATED", "ORDER_CLOSED"], view.Log.Select(l => l.Code));
        // The offer is free again: the old request must not order it a second time, nor ask Steam for that.
        Assert.Single(await OrdersAsync());
        Assert.Single(Steam.Purchases);
    }

    [Theory]
    [InlineData(TransactionStatus.SELLER_CONFIRMED, "AWAITING_PAYMENT")]
    [InlineData(TransactionStatus.PAYMENT_RECEIVED, "AWAITING_DELIVERY")]
    [InlineData(TransactionStatus.COMPLETED, "COMPLETED")]
    [InlineData(TransactionStatus.CANCELLED_TIMEOUT, "CANCELLED")]
    public async Task An_Approved_Order_Comes_Back_In_Its_Stage(TransactionStatus status, string stage)
    {
        await using var services = Buying();
        var request = Purchase();
        var placed = Placed(await BuyAsync(services, request));
        var sale = MarketplaceSeed.Sale(Seller.Id, status, TransactionChannel.MARKETPLACE, Asset, Buyer.Id);
        sale.Id = placed.OrderId;
        await SaveAsync(sale);
        await ChangeOrderAsync(o => (o.Status, o.ConvertedAt) = (MarketplaceOrderStatus.CONVERTED, Now));

        var view = (await BuyAsync(services, request)).Value!;

        Assert.Equal((placed.OrderId, stage, null), (view.OrderId, view.Stage, view.Closing));
        Assert.Empty(view.Actions);
    }

    /// <summary>The seller has deleted the account since: the order is still the buyer's to see.</summary>
    [Fact]
    public async Task The_Order_Of_A_Seller_Who_Left_Is_Still_Shown()
    {
        await using var services = Buying();
        var request = Purchase();
        var placed = Placed(await BuyAsync(services, request));
        await ChangeSellerAsync(u => (u.IsDeleted, u.DeletedAt) = (true, Now));

        Assert.Equal(placed.OrderId, (await BuyAsync(services, request)).Value?.OrderId);
    }

    private Task ChangeOrderAsync(Action<MarketplaceOrder> change) =>
        ChangeAsync(async db => change(await db.Set<MarketplaceOrder>().SingleAsync()));
}
