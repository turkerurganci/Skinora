using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;
using static Skinora.Shared.Enums.MarketplaceOrderCloseReason;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T194 (10) — the seller refuses (MK23) and the buyer withdraws (MK24); 03 §13.8, §13.12, 07 §13.7.</summary>
public class OrderStopsTests : ClosingTestBase
{
    private static Task<OrderAnswer<OrderStoppedDto>> StopAsync(
        ServiceProvider services, bool bySeller, Guid userId, Guid orderId) =>
        WithAsync<IOrderStops, OrderAnswer<OrderStoppedDto>>(services, s => bySeller
            ? s.RejectAsync(userId, orderId, default) : s.WithdrawAsync(userId, orderId, default));

    private static MarketOrderDto Stopped(OrderAnswer<OrderStoppedDto> answer)
    {
        Assert.True(answer.Value is not null, answer.Refusal?.Code ?? "account gone");
        return answer.Value.Order;
    }

    [Fact]
    public async Task The_Seller_Refuses_And_Sees_What_Became_Of_The_Listing()
    {
        await using var services = Closing();
        var order = await WaitAsync();

        var view = Stopped(await RejectAsync(services, order));

        await AssertClosedOnceAsync(order.Id, SELLER_REJECTED);
        Assert.Equal(("SELLER", "CLOSED", "50.00", null), (view.Role, view.Stage, view.SellerReceives, view.RemainingWithdrawals));
        Assert.Equal(new OrderClosingDto("SELLER_REJECTED", null, null), view.Closing);
        Assert.Equal((order.ListingId, "CLOSED"), (view.Listing!.ListingId, view.Listing.Status));
        Assert.Empty(view.Listing.HiddenReasons);
        Assert.Empty(view.Actions);
        Assert.Equal(["ORDER_CREATED", "ORDER_CLOSED"], view.Log.Select(l => l.Code));
    }

    [Fact]
    public async Task The_Buyer_Withdraws_And_Reads_How_Often_More()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        var second = await WaitAsync(sellerId: (await SaveSellerAsync(1)).Id);

        var view = Stopped(await WithdrawAsync(services, order));

        await AssertClosedOnceAsync(order.Id, BUYER_WITHDREW);
        Assert.Equal(("BUYER", "CLOSED", 4, null, null),
            (view.Role, view.Stage, view.RemainingWithdrawals, view.SellerReceives, view.Listing));
        Assert.Equal(new OrderClosingDto("BUYER_WITHDREW", null, null), view.Closing);
        Assert.Empty(view.Actions);
        // The offer is on sale again, for the same buyer too.
        Assert.Contains(order.ListingId, await VisibleAsync(services));
        Assert.Empty(await FaultsAsync());
        Assert.Equal(3, Stopped(await WithdrawAsync(services, second)).RemainingWithdrawals);
    }

    /// <summary>07 §13.3: before the approval neither learns who the other is; nor from the raw answer.</summary>
    [Fact]
    public async Task Neither_Answer_Names_The_Other_Party()
    {
        await using var services = Closing();
        await ChangeAsync(db => db.Set<User>().Where(u => u.Id == Buyer.Id).ExecuteUpdateAsync(s =>
            s.SetProperty(u => u.SteamAvatarUrl, "https://avatars.steamstatic.com/buyer.jpg")));
        var rejected = JsonSerializer.Serialize(Stopped(await RejectAsync(services, await WaitAsync())));
        var withdrawn = JsonSerializer.Serialize(Stopped(await WithdrawAsync(services, await WaitAsync())));

        foreach (var answer in new[] { rejected, withdrawn })
            Assert.All(
                new[]
                {
                    Seller.SteamId, Buyer.SteamId, $"{Seller.Id}", $"{Buyer.Id}", SellerPayout, BuyerRefund, TradeUrl, "AbCd1234",
                    Buyer.SteamDisplayName, "avatars",
                },
                secret => Assert.DoesNotContain(secret, answer, StringComparison.OrdinalIgnoreCase));
        // The seller reads of the buyer only the score.
        Assert.Equal(["ReputationScore"], JsonDocument.Parse(rejected).RootElement.GetProperty("Counterparty")
            .EnumerateObject().Select(p => p.Name));
    }

    /// <summary>The answer got lost and the client asks again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_Same_Request_Again_Gets_The_Same_Answer(bool bySeller)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        Task<OrderAnswer<OrderStoppedDto>> AskAsync() =>
            bySeller ? RejectAsync(services, order) : WithdrawAsync(services, order);
        var first = JsonSerializer.Serialize(Stopped(await AskAsync()));
        Clock.Advance(TimeSpan.FromMinutes(3));

        Assert.Equal(first, JsonSerializer.Serialize(Stopped(await AskAsync())));

        await AssertClosedOnceAsync(order.Id, bySeller ? SELLER_REJECTED : BUYER_WITHDREW);
        Assert.Equal(bySeller ? 1 : 0, (await FaultsAsync()).Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_The_Right_Party_May_And_A_Stranger_Learns_Nothing(bool bySeller)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        var stranger = (await SaveBuyerAsync(1)).Id;
        async Task<string?> CodeAsync(Guid userId, Guid orderId) =>
            (await StopAsync(services, bySeller, userId, orderId)).Refusal?.Code;

        Assert.Equal(bySeller ? "NOT_ORDER_SELLER" : "NOT_ORDER_BUYER", await CodeAsync(bySeller ? Buyer.Id : Seller.Id, order.Id));
        Assert.Equal("ORDER_NOT_FOUND", await CodeAsync(stranger, order.Id));
        Assert.Equal("ORDER_NOT_FOUND", await CodeAsync(bySeller ? Seller.Id : Buyer.Id, Guid.NewGuid()));
        await AssertUntouchedAsync(order);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_Has_Gone_On_Cannot_Be_Stopped(bool bySeller)
    {
        await using var services = Closing();
        var closed = await WaitAsync();
        await CloseAsync(services, closed.Id, bySeller ? BUYER_WITHDREW : SELLER_REJECTED);
        var approved = (await SaveReservedAsync(MarketplaceOrderStatus.CONVERTED)).Order;

        foreach (var order in new[] { closed, approved })
            Assert.Equal("ORDER_NOT_OPEN",
                (await StopAsync(services, bySeller, bySeller ? Seller.Id : Buyer.Id, order.Id)).Refusal?.Code);
        Assert.Equal(MarketplaceOrderStatus.CONVERTED, (await ReadOrderAsync(approved.Id)).Status);
    }

    /// <summary>
    /// The time is over but the job has not come by: the reason is the seller's silence, so a
    /// buyer who withdraws a second later is not charged and a seller cannot refuse late.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task After_The_End_Of_The_Time_It_Is_The_Time_That_Closed_It(bool bySeller)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        Clock.Advance(TimeSpan.FromMinutes(30));

        Assert.Equal("ORDER_NOT_OPEN",
            (await StopAsync(services, bySeller, bySeller ? Seller.Id : Buyer.Id, order.Id)).Refusal?.Code);

        await AssertClosedOnceAsync(order.Id, SELLER_NO_RESPONSE);
        Assert.Equal(MarketplaceSellerFaultKind.NO_RESPONSE, Assert.Single(await FaultsAsync()).Kind);
        Assert.Equal(5, (await StandingAsync(services, Buyer.Id)).RemainingWithdrawals);
    }

    /// <summary>A second before the end, and while the clock is stopped, it is still the party's own.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Before_The_End_And_Under_A_Stopped_Clock_It_Is_The_Partys(bool isFrozen)
    {
        await using var services = Closing();
        var order = await WaitAsync(change: o =>
        {
            if (isFrozen)
                (o.TimeoutFrozenAt, o.TimeoutFreezeReason, o.TimeoutRemainingSeconds) = (Now, TimeoutFreezeReason.MAINTENANCE, 1800);
        });
        Clock.Advance(isFrozen ? TimeSpan.FromHours(3) : TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));

        Stopped(await WithdrawAsync(services, order));

        await AssertClosedOnceAsync(order.Id, BUYER_WITHDREW);
    }

    /// <summary>07 §13.1: a closed marketplace takes no orders, but ends those there are.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Also_While_The_Marketplace_Is_Closed(bool bySeller)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await SetAsync("marketplace.enabled", "false");

        Stopped(await StopAsync(services, bySeller, bySeller ? Seller.Id : Buyer.Id, order.Id));

        await AssertClosedOnceAsync(order.Id, bySeller ? SELLER_REJECTED : BUYER_WITHDREW);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Suspended_Or_Closed_Account_Stops_Nothing(bool bySeller)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        var userId = bySeller ? Seller.Id : Buyer.Id;
        Task SetUserAsync(bool suspended, bool deactivated) => ChangeAsync(db => db.Set<User>().Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsSuspended, suspended).SetProperty(u => u.IsDeactivated, deactivated)));

        await SetUserAsync(suspended: true, deactivated: false);
        Assert.Equal("ACCOUNT_SUSPENDED", (await StopAsync(services, bySeller, userId, order.Id)).Refusal?.Code);
        await SetUserAsync(suspended: false, deactivated: true);
        Assert.True((await StopAsync(services, bySeller, userId, order.Id)).AccountGone);
        await AssertUntouchedAsync(order);
    }

    /// <summary>"Busy" must be true: nothing was written.</summary>
    [Fact]
    public async Task When_The_Lock_Does_Not_Come_The_Answer_Is_Busy()
    {
        var order = await WaitAsync();
        await using var holder = CreateContext();
        await holder.Database.BeginTransactionAsync();
        await new Skinora.Marketplace.Application.Accounts.MarketplaceAccounts(holder, null!).LockAsync([Seller.Id], default);
        await using var services = Closing(null, new ShortWait("[MarketplaceAccounts]"));

        var answer = await WithdrawAsync(services, order);
        await holder.Database.RollbackTransactionAsync();

        Assert.Equal(("MARKET_BUSY", 5), (answer.Refusal?.Code, answer.Refusal?.RetryAfterSeconds));
        await AssertUntouchedAsync(order);
        Stopped(await WithdrawAsync(services, order));
    }

    /// <summary>Doğrulama S4-7 (31) — 05 §12.5: each read outside the lock can be a deadlock's victim; nobody notices.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Whichever_Read_Is_The_Victim_The_Answer_Is_The_Same(bool bySeller)
    {
        var read = 1;
        for (var reached = true; reached; read++)
        {
            var order = await WaitAsync(
                (await SaveBuyerAsync(read)).Id, (await SaveSellerAsync(read)).Id);
            var victim = new PlainReadVictim(read, times: 1);
            await using var services = Closing(null, victim);

            var answer = bySeller ? await RejectAsync(services, order) : await WithdrawAsync(services, order);

            Assert.True(answer.Value is not null, $"read {read}: {answer.Refusal?.Code}: {victim.Text}");
            await AssertClosedOnceAsync(order.Id, bySeller ? SELLER_REJECTED : BUYER_WITHDREW);
            reached = victim.Text is not null;
        }
        Assert.InRange(read, 7, 100);
    }

    /// <summary>
    /// Doğrulama S4-7 (35) — a listing that came back after its last day is over for the seller
    /// though no job has closed it yet, like in the panel (07 §13.6).
    /// </summary>
    [Theory]
    [InlineData(0, "CLOSED")]
    [InlineData(1, "ACTIVE")]
    public async Task The_Seller_Sees_A_Listing_Closed_From_Its_Last_Moment(int secondsLeft, string status)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await CloseAsync(services, order.Id, BUYER_WITHDREW);
        await ChangeAsync(db => db.Set<MarketplaceListing>().Where(l => l.Id == order.ListingId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, Current.AddSeconds(secondsLeft))));

        var listing = (await WithAsync<OrderViews, MarketOrderDto>(services, v => v.ForSellerAsync(order.Id, default))).Listing!;

        Assert.Equal(status, listing.Status);
        Assert.Empty(listing.HiddenReasons);
    }

    /// <summary>"Buy" through to the refusal, both with the real code.</summary>
    [Fact]
    public async Task An_Order_That_Was_Just_Bought_Is_Withdrawn_And_Bought_Again()
    {
        await using var services = Closing();
        await SaveAsync(Offer);
        var first = Placed(await BuyAsync(services));

        Stopped(await StopAsync(services, bySeller: false, Buyer.Id, first.OrderId));
        var second = Placed(await BuyAsync(services, Purchase()));

        Assert.NotEqual(first.OrderId, second.OrderId);
        Assert.Equal(4, second.RemainingWithdrawals);
        Assert.Equal(second.OrderId, (await ReadListingAsync(Offer.Id)).ActiveOrderId);
    }
}
