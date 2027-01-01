using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Transactions.Domain.Entities;
using static Skinora.Shared.Enums.MarketplaceOrderCloseReason;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T194 (1, 2) — the one way out of <c>AWAITING_SELLER</c> (05 §12.3.2): what each of the 13
/// reasons leaves in the database, and that the order and its listing never part.
/// </summary>
public class OrderClosingsTests : ClosingTestBase
{
    private const decimal NextPrice = 55m;

    /// <param name="Listing">Null = on sale again.</param>
    /// <param name="Next">The buyer is told of the next offer.</param>
    private sealed record Expected(
        MarketplaceListingCloseReason? Listing, MarketplaceSellerFaultKind? Fault, bool CountsForBuyer, bool Next,
        string? BuyerDetail = null);

    private (OrderClosing Closing, Expected Expected) Of(MarketplaceOrderCloseReason reason) => reason switch
    {
        SELLER_NO_RESPONSE => (OrderClosing.Because(reason),
            new(null, MarketplaceSellerFaultKind.NO_RESPONSE, false, true)),
        SELLER_REJECTED => (OrderClosing.Because(reason),
            new(MarketplaceListingCloseReason.SELLER_REJECTED_ORDER, MarketplaceSellerFaultKind.ORDER_REJECTED, false, true)),
        SELLER_SIDE_BLOCK => (OrderClosing.BlockedBySeller("ITEM_NOT_IN_INVENTORY"),
            new(MarketplaceListingCloseReason.ITEM_NOT_FOUND, MarketplaceSellerFaultKind.SELLER_SIDE_BLOCK, false, true)),
        SELLER_INVENTORY_PRIVATE => (OrderClosing.BlockedBySeller("INVENTORY_PRIVATE"),
            new(MarketplaceListingCloseReason.ACCOUNT_CONDITION, MarketplaceSellerFaultKind.INVENTORY_PRIVATE, false, true)),
        BUYER_SIDE_BLOCK => (OrderClosing.BlockedByBuyer("BUYER_TRADE_URL_INVALID"),
            new(null, null, true, false, "BUYER_TRADE_URL_INVALID")),
        BUYER_WITHDREW => (OrderClosing.Because(reason), new(null, null, true, false)),
        ACCOUNT_RESTRICTED => (OrderClosing.Restricted(MarketplaceRestrictedParty.SELLER), new(null, null, false, true)),
        STEAM_UNAVAILABLE or SELLER_LIMIT_REACHED or SELLER_SALES_BAN or SELLER_UNDER_REVIEW =>
            (OrderClosing.Because(reason), new(null, null, false, true)),
        MARKETPLACE_CLOSED => (OrderClosing.Because(reason), new(null, null, false, false)),
        ADMIN_CANCELLED => (OrderClosing.CancelledByAdmin(Admin.Id, Note), new(null, null, false, false)),
        _ => throw new InvalidOperationException($"{reason}: decide what it leaves in the database."),
    };

    public static TheoryData<MarketplaceOrderCloseReason> Reasons() => new(Enum.GetValues<MarketplaceOrderCloseReason>());

    [Theory]
    [MemberData(nameof(Reasons))]
    public async Task Every_Reason_Leaves_What_The_Table_Says(MarketplaceOrderCloseReason reason)
    {
        var (closing, expected) = Of(reason);
        await using var services = Closing();
        var order = await WaitAsync();
        await OnSaleAsync((await SaveSellerAsync(1)).Id, NextPrice);
        var withdrawals = (await StandingAsync(services, Buyer.Id)).RemainingWithdrawals;

        Assert.Equal(reason, await CloseAsync(services, order.Id, closing));

        var after = await AssertClosedOnceAsync(order.Id, reason);
        Assert.Equal(
            (Now, closing.Detail, closing.Note, closing.AdminId, closing.RestrictedParty),
            (after.ClosedAt, after.CloseDetail, after.CloseNote, after.ClosedByAdminId, after.RestrictedParty));
        // What the parties agreed on stays (06 §9.11).
        Assert.Equal((SellerPayout, BuyerRefund, 51.5m), (after.SellerPayoutAddress, after.BuyerRefundAddress, after.TotalAmount));

        var listing = await ReadListingAsync(order.ListingId);
        Assert.Equal(
            (expected.Listing is null ? MarketplaceListingStatus.ACTIVE : MarketplaceListingStatus.CLOSED, expected.Listing),
            (listing.Status, listing.CloseReason));

        var fault = (await FaultsAsync()).SingleOrDefault();
        Assert.Equal(expected.Fault, fault?.Kind);
        if (fault is not null)
            Assert.Equal((Seller.Id, Buyer.Id, order.Id, Now), (fault.SellerId, fault.BuyerId, fault.OrderId, fault.OccurredAt));
        var standing = await StandingAsync(services, Buyer.Id);
        Assert.Equal((withdrawals - (expected.CountsForBuyer ? 1 : 0), null), (standing.RemainingWithdrawals, standing.BannedUntil));
        Assert.Null((await AccountAsync()).SalesBannedUntil);

        var told = Assert.Single(await ClosedEventsAsync());
        Assert.Equal(
            (Buyer.Id, Product.MarketHashName, reason, closing.RestrictedParty, expected.BuyerDetail, closing.Note, Now),
            (told.BuyerId, told.ItemName, told.CloseReason, told.RestrictedParty, told.BuyerBlockDetail, told.AdminNote, told.OccurredAt));
        // The listing that has just come back is what the order was about, not another offer.
        Assert.Equal(expected.Next ? NextPrice : null, told.NextOfferPrice);
    }

    /// <summary>
    /// Doğrulama S4-7 (14) — the order that closes does not count as waiting when the next offer
    /// is looked for: neither for the buyer's open orders nor for the one order per seller.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_Order_That_Ends_Does_Not_Stand_In_The_Way_Of_The_Next_Offer(bool isOfTheSameSeller)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        if (!isOfTheSameSeller)
        {
            // With this one the buyer's three open orders.
            for (var i = 1; i <= 2; i++) await WaitAsync(sellerId: (await SaveSellerAsync(i)).Id);
        }
        await OnSaleAsync(isOfTheSameSeller ? Seller.Id : (await SaveSellerAsync(3)).Id, NextPrice);

        await CloseAsync(services, order.Id, STEAM_UNAVAILABLE);

        Assert.Equal(NextPrice, Assert.Single(await ClosedEventsAsync()).NextOfferPrice);
    }

    /// <summary>Everything of the seller's is hidden until the seller comes back; the listing is on sale but not seen.</summary>
    [Theory]
    [InlineData(SELLER_NO_RESPONSE, MarketplaceListingsHiddenReason.NO_RESPONSE)]
    [InlineData(SELLER_INVENTORY_PRIVATE, MarketplaceListingsHiddenReason.INVENTORY_PRIVATE)]
    public async Task Two_Reasons_Hide_The_Sellers_Listings(
        MarketplaceOrderCloseReason reason, MarketplaceListingsHiddenReason notice)
    {
        await using var services = Closing();
        var other = await OnSaleAsync();
        var order = await WaitAsync();
        Assert.Equal([other.Id], await VisibleAsync(services));

        await CloseAsync(services, order.Id, Of(reason).Closing);

        Assert.Empty(await VisibleAsync(services));
        Assert.Equal([notice], await HiddenNoticesAsync());
        // The seller's own cheaper offer is gone with them.
        Assert.Null(Assert.Single(await ClosedEventsAsync()).NextOfferPrice);
        var account = await AccountAsync();
        Assert.Equal(
            reason == SELLER_NO_RESPONSE ? (Now, null) : ((DateTime?)null, (DateTime?)Now),
            (account.NoResponseSince, account.InventoryPrivateSince));
    }

    [Theory]
    [MemberData(nameof(Reasons))]
    public async Task What_No_Longer_Waits_Is_Not_Closed_Again(MarketplaceOrderCloseReason reason)
    {
        await using var services = Closing();
        var (listing, approved) = await SaveReservedAsync(MarketplaceOrderStatus.CONVERTED);

        Assert.Null(await CloseAsync(services, approved.Id, Of(reason).Closing));
        Assert.Null(await CloseAsync(services, Guid.NewGuid(), Of(reason).Closing));
        // Past the closer's own look: the condition is in the UPDATE.
        await InTransactionAsync(services, async s =>
            Assert.False(await s.GetRequiredService<OrderClosings>().CloseAsync(approved.Id, Of(reason).Closing, Now, default)));

        var after = await ReadOrderAsync(approved.Id);
        Assert.Equal((MarketplaceOrderStatus.CONVERTED, null, TradeUrl), (after.Status, after.CloseReason, after.BuyerTradeUrl));
        Assert.Equal(MarketplaceListingStatus.RESERVED, (await ReadListingAsync(listing.Id)).Status);
        Assert.Empty(await ClosedEventsAsync());
        Assert.Empty(await FaultsAsync());
    }

    [Fact]
    public async Task A_Stopped_Clock_Does_Not_Stay_On_A_Closed_Order()
    {
        await using var services = Closing();
        var order = await WaitAsync(change: o => (o.TimeoutFrozenAt, o.TimeoutFreezeReason, o.TimeoutRemainingSeconds) =
            (Now, TimeoutFreezeReason.STEAM_OUTAGE, 600));

        await CloseAsync(services, order.Id, BUYER_WITHDREW);

        var after = await AssertClosedOnceAsync(order.Id, BUYER_WITHDREW);
        Assert.Equal((null, null, null), (after.TimeoutFrozenAt, after.TimeoutFreezeReason, after.TimeoutRemainingSeconds));
    }

    /// <summary>What was decided about the listing while the order waited comes first (T192).</summary>
    [Theory]
    [InlineData(BUYER_WITHDREW)]
    [InlineData(SELLER_REJECTED)]
    public async Task An_Admins_Decision_That_Waited_Is_The_Listings_Reason(MarketplaceOrderCloseReason reason)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        Assert.NotNull((await RemoveAsync(services, Admin, order.ListingId)).Value);

        await CloseAsync(services, order.Id, reason);

        await AssertClosedOnceAsync(order.Id, reason);
        Assert.Equal(MarketplaceListingCloseReason.ADMIN_REMOVED, (await ReadListingAsync(order.ListingId)).CloseReason);
    }

    /// <summary>⚠ PARA — a transaction with the order's id is open: the listing is not let go, so the order is not either.</summary>
    [Fact]
    public async Task The_Order_Does_Not_Close_Without_Its_Listing()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await SaveAsync(TransactionOf(order));

        await Assert.ThrowsAsync<InvalidOperationException>(() => CloseAsync(services, order.Id, BUYER_WITHDREW));

        await AssertUntouchedAsync(order);
    }

    private static Transaction TransactionOf(MarketplaceOrder order)
    {
        var sale = Common.MarketplaceSeed.Sale(
            order.SellerId, TransactionStatus.SELLER_CONFIRMED, TransactionChannel.MARKETPLACE, order.ItemAssetId, order.BuyerId);
        sale.Id = order.Id;
        return sale;
    }

    [Fact]
    public async Task Nothing_Closes_Outside_The_Transaction_That_Holds_The_Locks()
    {
        await using var services = Closing();
        var order = await WaitAsync();

        await WithAsync<OrderClosings, bool>(services, async closings =>
        {
            var closing = OrderClosing.Because(BUYER_WITHDREW);
            await Assert.ThrowsAsync<InvalidOperationException>(() => closings.CloseAsync(order.Id, closing, Now, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                closings.CloseAllOfSellerAsync(Seller.Id, SELLER_LIMIT_REACHED, Now, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => closings.BanBuyerOverLimitAsync(Buyer.Id, Now, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => closings.RecordSellerFaultAsync(
                Seller.Id, Buyer.Id, order.Id, MarketplaceSellerFaultKind.ORDER_REJECTED, Now, default));
            return true;
        });

        await AssertUntouchedAsync(order);
    }

    // ---------------- all of a seller's ----------------

    /// <summary>For T195: the approval that fills the limit closes the others in its own transaction.</summary>
    [Theory]
    [InlineData(SELLER_LIMIT_REACHED)]
    [InlineData(SELLER_SALES_BAN)]
    [InlineData(SELLER_UNDER_REVIEW)]
    public async Task All_Waiting_Orders_Of_A_Seller_Close_And_Nobody_Is_Blamed(MarketplaceOrderCloseReason reason)
    {
        await using var services = Closing();
        var buyers = await SaveBuyersAsync(3);
        var waiting = new List<MarketplaceOrder>();
        foreach (var buyer in buyers) waiting.Add(await WaitAsync(buyer));
        var others = await WaitAsync(sellerId: (await SaveSellerAsync(1)).Id);
        // The seller's other item would be the cheapest offer, but it is about to be hidden.
        await OnSaleAsync(price: 40m);

        await InTransactionAsync(services, async s => Assert.Equal(3, await s.GetRequiredService<OrderClosings>()
            .CloseAllOfSellerAsync(Seller.Id, reason, Now, default)));

        foreach (var order in waiting) await AssertClosedOnceAsync(order.Id, reason);
        await AssertUntouchedAsync(others);
        Assert.Empty(await FaultsAsync());
        if (reason == SELLER_LIMIT_REACHED) Assert.All(await ClosedEventsAsync(), e => Assert.Null(e.NextOfferPrice));
    }

    [Fact]
    public async Task Only_A_Reason_About_The_Seller_As_A_Whole_Closes_All()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        MarketplaceOrderCloseReason[] whole = [SELLER_LIMIT_REACHED, SELLER_SALES_BAN, SELLER_UNDER_REVIEW];

        foreach (var reason in Enum.GetValues<MarketplaceOrderCloseReason>().Except(whole))
            await InTransactionAsync(services, s => Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                s.GetRequiredService<OrderClosings>().CloseAllOfSellerAsync(Seller.Id, reason, Now, default)));

        await AssertUntouchedAsync(order);
    }

    /// <summary>
    /// Karar 2: the review that "sold too much" opens closes the seller's waiting orders in
    /// the transaction that opened it, so neither is ever there alone.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Volume_Review_And_Its_Closings_Are_One(bool isKept)
    {
        await SetAsync("marketplace.high_volume_order_count", "1");
        for (var i = 0; i < 2; i++) await SaveSaleAsync(TransactionChannel.MARKETPLACE, Now.AddHours(-1));
        await using var services = isKept
            ? Closing()
            : Closing(null, new BeforeCommit(() => throw new TimeoutException("the process ended here")));
        var order = await WaitAsync();

        if (isKept) Assert.True(await AskVolumeRuleAsync(services));
        else await Assert.ThrowsAsync<TimeoutException>(() => AskVolumeRuleAsync(services));

        Assert.Equal(isKept ? 1 : 0, await CountAsync<MarketplaceReview>());
        if (!isKept)
        {
            await AssertUntouchedAsync(order);
            return;
        }
        await AssertClosedOnceAsync(order.Id, SELLER_UNDER_REVIEW);
        Assert.Empty(await FaultsAsync());
        // The listing that came back with the closing is one of those that were hidden.
        Assert.Equal([MarketplaceListingsHiddenReason.SELLER_REVIEW], await HiddenNoticesAsync());
        Assert.Empty(await VisibleAsync(services));
    }

    /// <summary>The order, the listing, the fault, the ban and the event: all of it or none.</summary>
    [Fact]
    public async Task A_Closing_That_Dies_Before_Its_End_Leaves_Nothing()
    {
        await using var services = Closing(null, new BeforeCommit(() => throw new TimeoutException("the process ended here")));
        var order = await WaitAsync();
        var before = await AccountAsync();

        await Assert.ThrowsAsync<TimeoutException>(() => CloseAsync(services, order.Id, SELLER_NO_RESPONSE));

        await AssertUntouchedAsync(order);
        Assert.Equal((before.NoResponseSince, before.NoResponsePeriodId),
            ((await AccountAsync()).NoResponseSince, (await AccountAsync()).NoResponsePeriodId));
    }

    /// <summary>The closing is counted from its event, by reason and network, and by nothing that names somebody.</summary>
    [Fact]
    public async Task A_Closing_Is_Measured_By_Reason_And_Network()
    {
        var seen = new SeenClosings();
        await using var services = Closing(s =>
        {
            s.AddSingleton<IOrderClosingObserver>(seen);
            s.AddScoped<OrderClosingMeter>();
        });
        foreach (var reason in new[] { BUYER_WITHDREW, SELLER_REJECTED })
            await CloseAsync(services, (await WaitAsync()).Id, reason);

        foreach (var closed in await ClosedEventsAsync())
            await WithAsync<OrderClosingMeter, bool>(services, async meter =>
            {
                await meter.Handle(closed, default);
                return true;
            });
        // An order nobody finds is not counted and disturbs nobody.
        await WithAsync<OrderClosingMeter, bool>(services, async meter =>
        {
            await meter.Handle((await ClosedEventsAsync())[0] with { OrderId = Guid.NewGuid() }, default);
            return true;
        });

        Assert.Equal(
            [(SELLER_REJECTED, BlockchainNetwork.ETHEREUM), (BUYER_WITHDREW, BlockchainNetwork.ETHEREUM)],
            seen.All.OrderBy(s => s.Item1));
    }

    private sealed class SeenClosings : IOrderClosingObserver
    {
        public List<(MarketplaceOrderCloseReason, BlockchainNetwork)> All { get; } = [];

        public void Closed(MarketplaceOrderCloseReason reason, BlockchainNetwork network) => All.Add((reason, network));
    }
}
