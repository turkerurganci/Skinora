using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using static Skinora.Shared.Enums.MarketplaceOrderCloseReason;

namespace Skinora.Marketplace.Tests.Unit;

/// <summary>T194 (1) — the table of 05 §12.3.2, written out a second time, and when the seller's time is over.</summary>
[Trait("Category", "Unit")]
public class OrderClosingRuleTests
{
    /// <summary>What each reason does. A reason that is not here fails the test below.</summary>
    private static readonly Dictionary<MarketplaceOrderCloseReason, (OrderClosing Closing, OrderClosingRule Rule)[]> Table = new()
    {
        [SELLER_NO_RESPONSE] = [(OrderClosing.Because(SELLER_NO_RESPONSE), Rule(fault: MarketplaceSellerFaultKind.NO_RESPONSE, next: true))],
        [SELLER_REJECTED] =
        [
            (OrderClosing.Because(SELLER_REJECTED),
                Rule(MarketplaceListingCloseReason.SELLER_REJECTED_ORDER, MarketplaceSellerFaultKind.ORDER_REJECTED, next: true)),
        ],
        [SELLER_SIDE_BLOCK] =
        [
            Blocked("ITEM_NOT_IN_INVENTORY", MarketplaceListingCloseReason.ITEM_NOT_FOUND),
            Blocked("ITEM_NOT_TRADEABLE", MarketplaceListingCloseReason.ITEM_NOT_ELIGIBLE),
            Blocked("ITEM_NOT_TRACEABLE", MarketplaceListingCloseReason.ITEM_NOT_ELIGIBLE),
            Blocked("ITEM_TRACE_CHANGED", MarketplaceListingCloseReason.ITEM_NOT_ELIGIBLE),
            Blocked("ITEM_IN_PRIVATE_SALE", MarketplaceListingCloseReason.MOVED_TO_PRIVATE_SALE),
            Blocked("MOBILE_AUTHENTICATOR_REQUIRED", MarketplaceListingCloseReason.ACCOUNT_CONDITION),
            Blocked("STEAM_ACCOUNT_LIMITED", MarketplaceListingCloseReason.ACCOUNT_CONDITION),
            Blocked("STEAM_ACCOUNT_TOO_NEW", MarketplaceListingCloseReason.ACCOUNT_CONDITION),
        ],
        [SELLER_INVENTORY_PRIVATE] =
        [
            (OrderClosing.BlockedBySeller("INVENTORY_PRIVATE"),
                Rule(MarketplaceListingCloseReason.ACCOUNT_CONDITION, MarketplaceSellerFaultKind.INVENTORY_PRIVATE, next: true)),
        ],
        [BUYER_SIDE_BLOCK] = OrderCloseDetails.OfBuyer
            .Select(detail => (OrderClosing.BlockedByBuyer(detail), Rule(buyer: true))).ToArray(),
        [BUYER_WITHDREW] = [(OrderClosing.Because(BUYER_WITHDREW), Rule(buyer: true))],
        [STEAM_UNAVAILABLE] = [(OrderClosing.Because(STEAM_UNAVAILABLE), Rule(next: true))],
        [SELLER_LIMIT_REACHED] = [(OrderClosing.Because(SELLER_LIMIT_REACHED), Rule(next: true))],
        [SELLER_SALES_BAN] = [(OrderClosing.Because(SELLER_SALES_BAN), Rule(next: true))],
        [SELLER_UNDER_REVIEW] = [(OrderClosing.Because(SELLER_UNDER_REVIEW), Rule(next: true))],
        [ACCOUNT_RESTRICTED] =
        [
            (OrderClosing.Restricted(MarketplaceRestrictedParty.SELLER), Rule(next: true)),
            (OrderClosing.Restricted(MarketplaceRestrictedParty.BUYER), Rule()),
            (OrderClosing.Restricted(MarketplaceRestrictedParty.BOTH), Rule()),
        ],
        [MARKETPLACE_CLOSED] = [(OrderClosing.Because(MARKETPLACE_CLOSED), Rule())],
        [ADMIN_CANCELLED] = [(OrderClosing.CancelledByAdmin(Guid.NewGuid(), "note"), Rule())],
    };

    private static OrderClosingRule Rule(
        MarketplaceListingCloseReason? listing = null, MarketplaceSellerFaultKind? fault = null, bool buyer = false,
        bool next = false) => new(listing, fault, buyer, next);

    private static (OrderClosing, OrderClosingRule) Blocked(string detail, MarketplaceListingCloseReason listing) =>
        (OrderClosing.BlockedBySeller(detail), Rule(listing, MarketplaceSellerFaultKind.SELLER_SIDE_BLOCK, next: true));

    public static TheoryData<MarketplaceOrderCloseReason> Reasons() => new(Enum.GetValues<MarketplaceOrderCloseReason>());

    [Theory]
    [MemberData(nameof(Reasons))]
    public void Every_Reason_Has_Its_Consequences(MarketplaceOrderCloseReason reason)
    {
        Assert.True(Table.TryGetValue(reason, out var rows), $"{reason}: decide what it does to the listing and the counters.");
        Assert.All(rows!, row => Assert.Equal((reason, row.Rule), (row.Closing.Reason, OrderClosingRule.Of(row.Closing))));
    }

    /// <summary>A new value of the enum must not fall into somebody else's row.</summary>
    [Fact]
    public void A_Reason_Without_A_Row_Closes_Nothing() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            OrderClosingRule.Of(OrderClosing.Because((MarketplaceOrderCloseReason)99)));

    /// <summary>The closed list of 07 §13.7, complete.</summary>
    [Fact]
    public void Only_A_Listed_Detail_Is_Written()
    {
        Assert.Equal(
            Table[SELLER_SIDE_BLOCK].Select(row => row.Closing.Detail).Order(), OrderCloseDetails.OfSeller.Order());
        Assert.Equal(
            ["BUYER_TRADE_URL_INVALID", "MOBILE_AUTHENTICATOR_REQUIRED", "STEAM_ACCOUNT_LIMITED", "STEAM_ACCOUNT_TOO_NEW"],
            OrderCloseDetails.OfBuyer.Order());
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderClosing.BlockedBySeller("BUYER_TRADE_URL_INVALID"));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderClosing.BlockedBySeller("SANCTIONS_MATCH"));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderClosing.BlockedByBuyer("INVENTORY_PRIVATE"));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderClosing.BlockedByBuyer("ACCOUNT_FLAGGED"));
    }

    [Theory]
    [InlineData(SELLER_SIDE_BLOCK)]
    [InlineData(SELLER_INVENTORY_PRIVATE)]
    [InlineData(BUYER_SIDE_BLOCK)]
    [InlineData(ACCOUNT_RESTRICTED)]
    [InlineData(ADMIN_CANCELLED)]
    public void A_Reason_That_Needs_More_Is_Not_Written_Without_It(MarketplaceOrderCloseReason reason) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderClosing.Because(reason));

    // ---------------- the time ----------------

    private static readonly DateTime Deadline = new(2026, 12, 29, 12, 30, 0, DateTimeKind.Utc);

    private static MarketplaceOrderCloseReason? At(
        double seconds, double? started = null, double? tried = null, bool frozen = false) =>
        ApprovalTime.ClosingOf(
            new MarketplaceOrder
            {
                ApprovalDeadline = Deadline,
                ApprovalStartedAt = started is { } s ? Deadline.AddSeconds(s) : null,
                ApprovalFirstAttemptedAt = tried is { } t ? Deadline.AddSeconds(t) : null,
                TimeoutFrozenAt = frozen ? Deadline.AddMinutes(-1) : null,
            },
            Deadline.AddSeconds(seconds))?.Reason;

    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, SELLER_NO_RESPONSE)]
    [InlineData(1, SELLER_NO_RESPONSE)]
    public void The_Time_Is_Over_At_Its_End(double seconds, MarketplaceOrderCloseReason? reason) =>
        Assert.Equal(reason, At(seconds));

    /// <summary>Two minutes from its own beginning, not from the end of the time; and then the seller has answered.</summary>
    [Theory]
    [InlineData(-1, 0, null)]
    [InlineData(-1, 118, null)]
    [InlineData(-1, 119, STEAM_UNAVAILABLE)]
    [InlineData(-60, 59, null)]
    [InlineData(-60, 60, STEAM_UNAVAILABLE)]
    [InlineData(-121, 0, STEAM_UNAVAILABLE)]
    // Begun when the time was over already: it keeps nothing open.
    [InlineData(0, 0, STEAM_UNAVAILABLE)]
    [InlineData(1, 2, STEAM_UNAVAILABLE)]
    public void An_Approval_On_Its_Way_Holds_The_Order_Two_Minutes(
        double started, double seconds, MarketplaceOrderCloseReason? reason) =>
        Assert.Equal(reason, At(seconds, started));

    [Fact]
    public void A_Seller_Who_Tried_Earlier_Is_Not_One_Who_Did_Not_Answer() =>
        Assert.Equal(STEAM_UNAVAILABLE, At(0, tried: -900));

    [Fact]
    public void A_Stopped_Clock_Ends_Nothing() => Assert.Null(At(3600, frozen: true));

    [Theory]
    // 30 minutes were given.
    [InlineData(0, 30, 30, 14, false)]
    [InlineData(0, 30, 30, 15, true)]
    // The setting has been made longer, or shorter, since.
    [InlineData(0, 30, 60, 15, true)]
    [InlineData(0, 30, 60, 14, false)]
    [InlineData(0, 30, 10, 24, false)]
    [InlineData(0, 30, 10, 25, true)]
    // Stopped for an hour: the end moved, the time given did not.
    [InlineData(0, 90, 30, 74, false)]
    [InlineData(0, 90, 30, 75, true)]
    public void Half_Of_The_Time_Is_Half_Of_What_Was_Given(
        int created, int deadline, int setting, int now, bool isHalfGone)
    {
        DateTime At(int minute) => Deadline.AddMinutes(minute);
        Assert.Equal(isHalfGone, ApprovalTime.IsHalfGone(At(created), At(deadline), setting, At(now)));
    }
}
