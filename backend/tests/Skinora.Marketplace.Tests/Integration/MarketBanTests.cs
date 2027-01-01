using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Transactions.Application.Lifecycle;
using static Skinora.Shared.Enums.MarketplaceOrderCloseReason;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T194 (3, 4) — the seller's and the buyer's ban of 02 §24.6: what leads to one, its exact edges, and that private sale does not notice.</summary>
public class MarketBanTests : ClosingTestBase
{
    private static readonly DateTime Until = Now.AddHours(24);

    /// <summary>An event of the seller's that happened before; its order has long been closed.</summary>
    private async Task SaveFaultAsync(Guid buyerId, DateTime at)
    {
        var order = await SaveOtherOrderAsync(closeReason: SELLER_REJECTED, closedAt: at);
        await SaveAsync(new MarketplaceSellerFault
        {
            Id = Guid.NewGuid(),
            SellerId = Seller.Id,
            BuyerId = buyerId,
            OrderId = order.Id,
            Kind = MarketplaceSellerFaultKind.ORDER_REJECTED,
            OccurredAt = at,
        });
    }

    private async Task<bool> RejectOneAsync(ServiceProvider services, Guid buyerId)
    {
        Assert.Equal(SELLER_REJECTED, await CloseAsync(services, (await WaitAsync(buyerId)).Id, SELLER_REJECTED));
        return (await AccountAsync()).SalesBannedUntil > Current;
    }

    // ---------------- the seller ----------------

    [Fact]
    public async Task The_Third_Event_With_A_Third_Buyer_Stops_The_Sales_Until_The_Ban_Ends_By_Itself()
    {
        await using var services = Closing();
        var buyers = await SaveBuyersAsync(4);
        var onSale = await OnSaleAsync();
        Assert.False(await RejectOneAsync(services, buyers[0]));
        Assert.False(await RejectOneAsync(services, buyers[1]));
        var waiting = await WaitAsync(buyers[3]);

        Assert.True(await RejectOneAsync(services, buyers[2]));

        var account = await AccountAsync();
        Assert.Equal((Until, Until), (account.SalesBannedUntil, account.SalesFaultsCountedFrom));
        // Its other order closes without being one more event, and costs its buyer nothing.
        await AssertClosedOnceAsync(waiting.Id, SELLER_SALES_BAN);
        Assert.Equal(3, (await FaultsAsync()).Count);
        Assert.Equal(5, (await StandingAsync(services, buyers[3])).RemainingWithdrawals);
        var notice = Assert.Single(await EventsAsync<MarketplaceListingsHiddenEvent>());
        Assert.Equal((MarketplaceListingsHiddenReason.SALES_BAN, Until), (notice.Reason, notice.HiddenUntil));

        Assert.Empty(await VisibleAsync(services));
        Clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        Assert.Empty(await VisibleAsync(services));
        Clock.Advance(TimeSpan.FromSeconds(1));
        // Nobody writes anything for them to come back.
        Assert.Equal(new[] { onSale.Id, waiting.ListingId }.Order(), (await VisibleAsync(services)).Order());
        Assert.Equal((Until, MarketplaceListingStatus.ACTIVE),
            ((await AccountAsync()).SalesBannedUntil, (await ReadListingAsync(onSale.Id)).Status));
    }

    [Fact]
    public async Task Any_Number_Of_Events_With_Two_Buyers_Is_No_Ban()
    {
        await using var services = Closing();
        var buyers = await SaveBuyersAsync(3);
        for (var i = 0; i < 6; i++) Assert.False(await RejectOneAsync(services, buyers[i % 2]));

        Assert.True(await RejectOneAsync(services, buyers[2]));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task The_Window_Is_Seven_Days_To_The_Second(int secondsAfterItBegan, bool isBanned)
    {
        await using var services = Closing();
        var buyers = await SaveBuyersAsync(3);
        await SaveFaultAsync(buyers[0], Now.AddDays(-7).AddSeconds(secondsAfterItBegan));
        await SaveFaultAsync(buyers[1], Now.AddDays(-1));

        Assert.Equal(isBanned, await RejectOneAsync(services, buyers[2]));
    }

    /// <summary>What a ban or an admin has settled is not held against the seller again (06 §3.36).</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, true)]
    public async Task What_Happened_Before_The_Count_Starts_Is_Forgotten(int secondsFromTheEvent, bool isBanned)
    {
        await using var services = Closing();
        var buyers = await SaveBuyersAsync(3);
        await SaveFaultAsync(buyers[0], Now.AddDays(-2));
        await SaveFaultAsync(buyers[1], Now.AddDays(-1));
        await ChangeAccountAsync(a => a.SalesFaultsCountedFrom = Now.AddDays(-2).AddSeconds(secondsFromTheEvent));

        Assert.Equal(isBanned, await RejectOneAsync(services, buyers[2]));
    }

    [Fact]
    public async Task After_A_Ban_The_Count_Starts_Again()
    {
        await using var services = Closing();
        var buyers = await SaveBuyersAsync(3);
        foreach (var buyer in buyers) await RejectOneAsync(services, buyer);
        Clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromSeconds(1));

        Assert.False(await RejectOneAsync(services, buyers[0]));
        Assert.False(await RejectOneAsync(services, buyers[1]));
        Assert.True(await RejectOneAsync(services, buyers[2]));
        Assert.Equal(Current.AddHours(24), (await AccountAsync()).SalesBannedUntil);
    }

    /// <summary>An approved order can still go wrong while the ban runs (T197).</summary>
    [Fact]
    public async Task An_Event_During_A_Ban_Does_Not_Make_It_Longer()
    {
        await using var services = Closing();
        var buyers = await SaveBuyersAsync(3);
        foreach (var buyer in buyers) await RejectOneAsync(services, buyer);
        Clock.Advance(TimeSpan.FromHours(1));
        for (var i = 0; i < 3; i++) await RejectOneAsync(services, buyers[i]);

        Assert.Equal((Until, 6), ((await AccountAsync()).SalesBannedUntil, (await FaultsAsync()).Count));
    }

    [Theory]
    [InlineData("marketplace.seller_ban_window_days", "1", false)]
    [InlineData("marketplace.seller_ban_event_count", "4", false)]
    [InlineData("marketplace.seller_ban_distinct_buyers", "2", true)]
    [InlineData("marketplace.seller_ban_hours", "48", true)]
    public async Task The_Four_Numbers_Are_Settings(string key, string value, bool isBanned)
    {
        await SetAsync(key, value);
        await using var services = Closing();
        var buyers = await SaveBuyersAsync(3);
        await SaveFaultAsync(buyers[0], Now.AddDays(-2));
        await SaveFaultAsync(buyers[1], Now.AddHours(-2));

        // Two buyers are enough only when the setting says so.
        var last = key.EndsWith("distinct_buyers", StringComparison.Ordinal) ? buyers[0] : buyers[2];
        Assert.Equal(isBanned, await RejectOneAsync(services, last));
        if (key.EndsWith("hours", StringComparison.Ordinal))
            Assert.Equal(Now.AddHours(48), (await AccountAsync()).SalesBannedUntil);
    }

    /// <summary>One absence, and one time of having a private inventory, is one event however many orders it ends.</summary>
    [Theory]
    [InlineData(SELLER_NO_RESPONSE)]
    [InlineData(SELLER_INVENTORY_PRIVATE)]
    public async Task One_Period_Is_One_Event_And_One_Notice(MarketplaceOrderCloseReason reason)
    {
        await using var services = Closing();
        var buyers = await SaveBuyersAsync(4);
        await OnSaleAsync();
        var closing = reason == SELLER_NO_RESPONSE
            ? OrderClosing.Because(reason) : OrderClosing.BlockedBySeller("INVENTORY_PRIVATE");
        async Task CloseThreeAsync()
        {
            foreach (var buyer in buyers.Take(3))
            {
                await CloseAsync(services, (await WaitAsync(buyer)).Id, closing);
                Clock.Advance(TimeSpan.FromMinutes(1));
            }
        }

        await CloseThreeAsync();
        var fault = Assert.Single(await FaultsAsync());
        Assert.Equal((buyers[0], Now), (fault.BuyerId, fault.OccurredAt));
        Assert.Null((await AccountAsync()).SalesBannedUntil);
        Assert.Single(await HiddenNoticesAsync());

        // The seller came back and went away again.
        await ChangeAccountAsync(a => (a.NoResponseSince, a.NoResponsePeriodId, a.InventoryPrivateSince, a.InventoryPrivatePeriodId) =
            (null, null, null, null));
        await CloseThreeAsync();
        Assert.Equal(2, (await FaultsAsync()).Count);
        Assert.Equal(2, (await HiddenNoticesAsync()).Count);
        Assert.Equal(2, (await FaultsAsync()).Select(f => f.PeriodId).Distinct().Count());
    }

    /// <summary>T191's own read found the inventory private first: the period and its notice are there, the event is not.</summary>
    [Fact]
    public async Task A_Period_Another_Read_Opened_Gets_Its_Event_And_No_Second_Notice()
    {
        await using var services = Closing();
        await OnSaleAsync();
        var period = Guid.NewGuid();
        await ChangeAccountAsync(a => (a.InventoryPrivateSince, a.InventoryPrivatePeriodId) = (Now.AddHours(-1), period));

        await CloseAsync(services, (await WaitAsync()).Id, OrderClosing.BlockedBySeller("INVENTORY_PRIVATE"));

        Assert.Equal(period, Assert.Single(await FaultsAsync()).PeriodId);
        Assert.Empty(await HiddenNoticesAsync());
        Assert.Equal((Now.AddHours(-1), period),
            ((await AccountAsync()).InventoryPrivateSince, (await AccountAsync()).InventoryPrivatePeriodId));
    }

    // ---------------- the buyer ----------------

    private async Task WithdrawOneAsync(ServiceProvider services, OrderClosing? closing = null) =>
        Assert.NotNull(await CloseAsync(
            services, (await WaitAsync()).Id, closing ?? OrderClosing.Because(BUYER_WITHDREW)));

    [Theory]
    [InlineData(false, 5)]
    [InlineData(true, 3)]
    public async Task The_Last_Allowed_Withdrawal_Starts_The_Ban_And_The_Other_Orders_Go_On(bool isNew, int limit)
    {
        if (isNew) await ChangeAsync(db => db.Set<Skinora.Users.Domain.Entities.User>().Where(u => u.Id == Buyer.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.CreatedAt, Now.AddDays(-1))));
        await using var services = Closing();
        await SaveAsync(Offer);
        for (var i = 1; i < limit; i++)
            await WithdrawOneAsync(services, i % 2 == 0 ? OrderClosing.BlockedByBuyer("BUYER_TRADE_URL_INVALID") : null);
        Assert.Null((await AccountAsync(Buyer.Id)).BuyerBannedUntil);
        Assert.Equal(1, (await StandingAsync(services, Buyer.Id)).RemainingWithdrawals);
        var waiting = await WaitAsync(sellerId: (await SaveSellerAsync(1)).Id);

        await WithdrawOneAsync(services);

        Assert.Equal(Until, (await AccountAsync(Buyer.Id)).BuyerBannedUntil);
        await AssertUntouchedAsync(waiting);
        Assert.Equal("BUYER_MARKET_BANNED", (await BuyAsync(services)).Refusal?.Code);
        Clock.Advance(TimeSpan.FromHours(24));
        Assert.True((await BuyAsync(services)).Value is not null);
    }

    /// <summary>
    /// Karar 1 — an order closed while the ban runs neither makes it longer nor counts after
    /// it; the first one after its end is the first of a new count.
    /// </summary>
    [Fact]
    public async Task After_The_Ban_The_Count_Starts_From_Nothing()
    {
        await using var services = Closing();
        for (var i = 0; i < 5; i++) await WithdrawOneAsync(services);
        Clock.Advance(TimeSpan.FromHours(23));
        for (var i = 0; i < 5; i++) await WithdrawOneAsync(services);
        Assert.Equal(Until, (await AccountAsync(Buyer.Id)).BuyerBannedUntil);
        Assert.Equal((0, Until), await LeftAsync());

        Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal((5, null), await LeftAsync());
        // At the very end of the ban, and after it.
        await WithdrawOneAsync(services);
        Assert.Equal((5, null), await LeftAsync());
        Clock.Advance(TimeSpan.FromSeconds(1));
        for (var i = 4; i > 0; i--)
        {
            await WithdrawOneAsync(services);
            Assert.Equal((i, null), await LeftAsync());
        }
        await WithdrawOneAsync(services);
        Assert.Equal((0, Current.AddHours(24)), await LeftAsync());

        async Task<(int, DateTime?)> LeftAsync()
        {
            var standing = await StandingAsync(services, Buyer.Id);
            return (standing.RemainingWithdrawals, standing.BannedUntil);
        }
    }

    /// <summary>
    /// Doğrulama S4-7 (15, 37) — what ends at the very end of a ban belongs to it; a second later
    /// it is the first of a new count. Seen with a limit of one.
    /// </summary>
    [Theory]
    [InlineData(true, 0, false)]
    [InlineData(true, 1, true)]
    [InlineData(false, 0, false)]
    [InlineData(false, 1, true)]
    public async Task The_Last_Moment_Of_A_Ban_Still_Belongs_To_It(bool isSeller, int secondsAfter, bool isBanned)
    {
        foreach (var key in new[]
                 { "marketplace.seller_ban_distinct_buyers", "marketplace.seller_ban_event_count", "marketplace.buyer_preapproval_close_limit_new_account", "marketplace.buyer_preapproval_close_limit" })
            await SetAsync(key, "1");
        await using var services = Closing();
        var id = isSeller ? Seller.Id : Buyer.Id;
        await ChangeAccountAsync(a =>
        {
            if (isSeller) (a.SalesBannedUntil, a.SalesFaultsCountedFrom) = (Now, Now);
            else a.BuyerBannedUntil = Now;
        }, id);
        Clock.Advance(TimeSpan.FromSeconds(secondsAfter));

        await CloseAsync(services, (await WaitAsync()).Id, isSeller ? SELLER_REJECTED : BUYER_WITHDREW);

        var account = await AccountAsync(id);
        Assert.Equal(isBanned ? Current.AddHours(24) : Now, isSeller ? account.SalesBannedUntil : account.BuyerBannedUntil);
    }

    /// <summary>For T197, which ends the orders the buyer did not pay: the same ban, by the same count.</summary>
    [Fact]
    public async Task Unpaid_Orders_Ban_Through_The_Same_Door()
    {
        await SetAsync("marketplace.buyer_ban_hours", "48");
        await using var services = Closing();
        Task AskAsync() => InTransactionAsync(
            services, s => s.GetRequiredService<OrderClosings>().BanBuyerOverLimitAsync(Buyer.Id, Now, default));
        for (var i = 1; i < 3; i++) await SavePurchaseAsync(TransactionStatus.CANCELLED_TIMEOUT, Now.AddHours(-i));
        await AskAsync();
        Assert.Null((await AccountAsync(Buyer.Id)).BuyerBannedUntil);

        await SavePurchaseAsync(TransactionStatus.CANCELLED_TIMEOUT, Now.AddMinutes(-1));
        await AskAsync();
        Assert.Equal(Now.AddHours(48), (await AccountAsync(Buyer.Id)).BuyerBannedUntil);
    }

    // ---------------- the two channels ----------------

    /// <summary>O1: neither ban stops a private sale, on either side of it.</summary>
    [Fact]
    public async Task A_Private_Sale_Opens_Between_Two_People_Banned_From_The_Marketplace()
    {
        foreach (var id in new[] { Seller.Id, Buyer.Id })
            await ChangeAccountAsync(a => (a.SalesBannedUntil, a.SalesFaultsCountedFrom, a.BuyerBannedUntil) =
                (Until, Until, Until), id);
        await using var services = Closing();

        Assert.Equal(CreateTransactionStatus.Created, (await OpenP2PAsync(services)).Status);
    }

    /// <summary>O1: what went wrong in private sales counts for neither ban.</summary>
    [Fact]
    public async Task Cancelled_Private_Sales_Count_For_No_Ban()
    {
        await using var services = Closing();
        foreach (var status in new[]
                 { TransactionStatus.CANCELLED_SELLER, TransactionStatus.CANCELLED_BUYER, TransactionStatus.CANCELLED_TIMEOUT })
            for (var i = 0; i < 5; i++)
                await SavePurchaseAsync(status, Now.AddHours(-1), channel: TransactionChannel.P2P);

        Assert.False(await RejectOneAsync(services, Buyer.Id));
        await WithdrawOneAsync(services);

        Assert.Equal((4, null), ((await StandingAsync(services, Buyer.Id)).RemainingWithdrawals, (await AccountAsync(Buyer.Id)).BuyerBannedUntil));
        Assert.Null((await AccountAsync()).SalesBannedUntil);
    }
}
