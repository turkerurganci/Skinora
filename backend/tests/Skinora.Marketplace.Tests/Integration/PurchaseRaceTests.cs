using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Administration;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T193 (9, O2 — ⚠ PARA): "Buy" against itself and against everything that changes a listing,
/// forced and over a real SQL Server. Against P2P and against closing an account it is in
/// <see cref="TwoChannelRaceTests"/>.
/// </summary>
public class PurchaseRaceTests : BuyingTestBase
{
    /// <summary>Lets every purchase finish its first look before any of them goes on to the lock.</summary>
    private void MeetAtSteam(int count)
    {
        var arrived = new CountdownEvent(count);
        Steam.Meanwhile = async () =>
        {
            arrived.Signal();
            for (var i = 0; i < 300 && !arrived.IsSet; i++) await Task.Delay(50);
        };
    }

    // ---------------- buy against buy ----------------

    [Fact]
    public async Task Of_Many_Buyers_One_Gets_The_Item_And_The_Others_Get_The_Next_Offer()
    {
        const int count = 5;
        var next = await SaveAsync(OfferOf((await SaveSellerAsync(1)).Id, "555", 55m));
        var buyers = new List<Guid>();
        for (var i = 0; i < count; i++) buyers.Add((await SaveBuyerAsync(i)).Id);
        await using var services = Buying();
        MeetAtSteam(count);

        var answers = await Task.WhenAll(buyers.Select(b => BuyAsync(services, b)));

        var winner = Placed(Assert.Single(answers, a => a.Value is not null));
        Assert.Equal(winner.OrderId, (await AssertOneOrderAsync()).Id);
        Assert.Equal(count, Steam.Purchases.Count);
        Assert.All(answers.Where(a => a.Value is null), a =>
        {
            Assert.Equal("LISTING_TAKEN", a.Refusal?.Code);
            Assert.Equal($"{next.Id}", (string?)Details(a)!["nextOffer"]!["listingId"]);
        });
        Assert.Equal(0, BuyMemory.TakeFailed());
    }

    /// <summary>
    /// Criterion 8 with Redis off, so nothing holds the copies back: the database alone keeps
    /// them to one order, and each gets it.
    /// </summary>
    [Fact]
    public async Task Many_Copies_Of_One_Request_Place_One_Order_And_All_Get_It()
    {
        const int count = 6;
        BuyMemory.IsOn = false;
        await using var services = Buying();
        MeetAtSteam(count);
        var request = Purchase();

        var answers = await Task.WhenAll(Enumerable.Range(0, count).Select(_ => BuyAsync(services, request)));

        var order = await AssertOneOrderAsync();
        Assert.Single(answers, a => a.IsNew);
        Assert.All(answers, a => Assert.Equal(order.Id, a.Value?.OrderId));
        Assert.Equal(0, BuyMemory.TakeFailed());
    }

    /// <summary>Two clicks with an id each: two requests.</summary>
    [Fact]
    public async Task Two_Requests_Of_One_Buyer_For_One_Listing_Place_One_Order()
    {
        await using var services = Buying();
        MeetAtSteam(2);

        var answers = await Task.WhenAll(BuyAsync(services), BuyAsync(services));

        var order = await AssertOneOrderAsync();
        Assert.Single(answers, a => a.IsNew);
        var refused = Assert.Single(answers, a => a.Value is null);
        Assert.Equal("ORDER_PENDING_WITH_SELLER", refused.Refusal?.Code);
        Assert.Equal($"{order.Id}", (string?)Details(refused)!["orderId"]);
    }

    [Theory]
    [InlineData(true, "ORDER_PENDING_WITH_SELLER")]
    [InlineData(false, "OPEN_ORDER_LIMIT_REACHED")]
    public async Task Two_Purchases_Do_Not_Pass_A_Limit_Together(bool sameSeller, string code)
    {
        var sellerId = sameSeller ? Seller.Id : (await SaveSellerAsync(1)).Id;
        var second = await SaveAsync(OfferOf(sellerId, "555"));
        Steam.Items = [Item(Asset), Item("555")];
        // Two orders are open; there is room for one more.
        if (!sameSeller)
            for (var i = 2; i < 4; i++) await SaveOtherOrderAsync((await SaveSellerAsync(i)).Id);
        await using var services = Buying();
        MeetAtSteam(2);

        var answers = await Task.WhenAll(BuyAsync(services), BuyAsync(services, Purchase(listingId: second.Id)));

        Assert.Single(answers, a => a.IsNew);
        Assert.Equal(code, Assert.Single(answers, a => a.Value is null).Refusal?.Code);
        await using var db = CreateContext();
        Assert.Equal(1, await db.Set<MarketplaceListing>().CountAsync(l => l.Status == MarketplaceListingStatus.RESERVED));
    }

    // ---------------- buy against a change of the listing ----------------

    public enum Rival
    {
        PriceChange,
        Removal,
        AdminRemoval,
        PriceCheck,
    }

    /// <summary>What the rival does, with the seller's account locked as its own request locks it.</summary>
    private async Task<bool> RunAsync(ServiceProvider services, Rival rival) => rival switch
    {
        Rival.PriceChange => await TransitionAsync(
            services, t => t.ChangePriceAsync(Seller.Id, Offer.Id, 50m, 49m, null, Now, default)),
        Rival.Removal => await TransitionAsync(services, t => t.RemoveBySellerAsync(Seller.Id, Offer.Id, Now, default)),
        Rival.AdminRemoval => (await RemoveAsync(services, Admin, Offer.Id)).Value is not null,
        _ => await TransitionAsync(services, t => t.SendToReviewAsync(
            Offer.Id, 50m, new ListingReviewRequest(MarketplaceReviewReason.PRICE_ABOVE, 50m, 20m, Redline), Now, default)),
    };

    /// <summary>⚠ PARA — also a lower price is not the one the buyer agreed to.</summary>
    [Theory]
    [InlineData(Rival.PriceChange, "ORDER_TOTAL_CHANGED")]
    [InlineData(Rival.Removal, "LISTING_NOT_AVAILABLE")]
    [InlineData(Rival.AdminRemoval, "LISTING_NOT_AVAILABLE")]
    [InlineData(Rival.PriceCheck, "LISTING_NOT_AVAILABLE")]
    public async Task What_Changed_While_Steam_Was_Read_Stops_The_Order(Rival rival, string code)
    {
        await using var services = Buying();
        var (buy, letGo) = await StartBuyingAsync(services);

        Assert.True(await RunAsync(services, rival));
        letGo.TrySetResult();

        var refused = await buy;
        Assert.Equal(code, refused.Refusal?.Code);
        if (rival == Rival.PriceChange) Assert.Equal("49.98", (string?)Details(refused)!["totalAmount"]);
        Assert.Equal((0, 0), (await CountAsync<MarketplaceOrder>(), BuyMemory.TakeFailed()));
    }

    /// <summary>The rival arrives when every check has passed: it waits, and then meets the order.</summary>
    [Theory]
    [InlineData(Rival.PriceChange, false)]
    [InlineData(Rival.Removal, false)]
    [InlineData(Rival.AdminRemoval, true)]
    [InlineData(Rival.PriceCheck, true)]
    public async Task What_Comes_While_The_Order_Is_Written_Finds_The_Listing_Reserved(Rival rival, bool succeeds)
    {
        await using var services = Buying();
        Task<bool>? other = null;

        Placed(await BuyWithTheLockHeldAsync(() =>
        {
            other = Task.Run(() => RunAsync(services, rival));
            return GiveWayToAsync(other);
        }));

        // An admin's decision and a review are kept for after the order.
        Assert.Equal(succeeds, await other!);
        var order = await AssertOneOrderAsync();
        Assert.Equal((50m, 50m), (order.Price, (await ReadListingAsync(Offer.Id)).Price));
    }

    /// <summary>The job that ends listings holds no account lock: only the reservation itself can see it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Listing_That_Ends_Between_The_Check_And_The_Reservation_Is_Not_Ordered(bool steamStillRead)
    {
        await ChangeOfferAsync(l => l.ExpiresAt = Now.AddSeconds(1));
        await using var plain = Buying();
        async Task ExpireAsync()
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            await using var scope = plain.CreateAsyncScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<ListingTransitions>()
                .ExpireAsync(Offer.Id, Clock.GetUtcNow().UtcDateTime, default));
        }

        OrderAnswer<MarketOrderDto> answer;
        if (steamStillRead)
        {
            Steam.Meanwhile = ExpireAsync;
            answer = await BuyAsync(plain);
        }
        else
        {
            answer = await BuyWithTheLockHeldAsync(ExpireAsync);
        }

        Assert.Equal("LISTING_NOT_AVAILABLE", answer.Refusal?.Code);
        Assert.Equal(0, await CountAsync<MarketplaceOrder>());
        Assert.Equal(MarketplaceListingCloseReason.EXPIRED, (await ReadListingAsync(Offer.Id)).CloseReason);
    }

    /// <summary>06 §3.33: the number is picked at random, and one that is taken is picked again.</summary>
    [Fact]
    public async Task A_Row_In_The_Way_Is_Looked_At_Again_And_Then_The_Answer_Is_Busy()
    {
        var other = await SaveOtherOrderAsync((await SaveSellerAsync(1)).Id);
        await using var services = Buying(null, new TakenNumber(other.Number, times: 2));
        Placed(await BuyAsync(services));
        Assert.Single(Steam.Purchases);

        await ChangeOfferAsync(l => (l.Status, l.ActiveOrderId) = (MarketplaceListingStatus.ACTIVE, null));
        await ChangeAsync(db => db.Set<MarketplaceOrder>().Where(o => o.ListingId == Offer.Id).ExecuteDeleteAsync());
        await using var unlucky = Buying(null, new TakenNumber(other.Number, times: int.MaxValue));
        var answer = await BuyAsync(unlucky);

        Assert.Equal(("MARKET_BUSY", 0), (answer.Refusal?.Code, BuyMemory.TakeFailed()));
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(Offer.Id)).Status);
    }

    private sealed class TakenNumber(int number, int times) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private int _left = times;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            foreach (var entry in eventData.Context!.ChangeTracker.Entries<MarketplaceOrder>())
                if (entry.State == EntityState.Added && _left-- > 0) entry.Entity.Number = number;
            return ValueTask.FromResult(result);
        }
    }

    // ---------------- somebody holds the lock ----------------

    /// <summary>⚠ PARA — "busy" must be true: nothing was written, and it is no failed attempt.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task When_The_Lock_Does_Not_Come_The_Answer_Is_Busy(bool sellersRow)
    {
        await using var holder = CreateContext();
        await using var services = Buying(null, new ShortWait("[MarketplaceAccounts]"));
        Steam.Meanwhile = async () =>
        {
            await holder.Database.BeginTransactionAsync();
            await new MarketplaceAccounts(holder, null!).LockAsync([sellersRow ? Seller.Id : Buyer.Id], default);
        };
        var answer = await BuyAsync(services);
        await holder.Database.RollbackTransactionAsync();
        Steam.Meanwhile = null;

        Assert.Equal(("MARKET_BUSY", 5), (answer.Refusal?.Code, answer.Refusal?.RetryAfterSeconds));
        Assert.Equal((0, 0, 0), (await CountAsync<MarketplaceOrder>(), BuyMemory.TakeFailed(), BuyMemory.Running));
        Placed(await BuyAsync(services));
    }

    // ---------------- the volume rule ----------------

    /// <summary>Two buyers at the moment the seller has sold too much: one review, no order.</summary>
    [Fact]
    public async Task Two_Purchases_Over_The_Volume_Open_One_Review()
    {
        await SetAsync("marketplace.high_volume_order_count", "2");
        for (var i = 0; i < 3; i++) await SaveSaleAsync(TransactionChannel.P2P, Now.AddHours(-1));
        var other = await SaveBuyerAsync(1);
        await using var services = Buying();
        MeetAtSteam(2);

        var answers = await Task.WhenAll(BuyAsync(services), BuyAsync(services, other.Id));

        Assert.All(answers, a => Assert.Equal("LISTING_NOT_AVAILABLE", a.Refusal?.Code));
        Assert.Equal((1, 0), (await CountAsync<MarketplaceReview>(), await CountAsync<MarketplaceOrder>()));
    }
}
