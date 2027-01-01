using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Administration;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Application.Selling;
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
        var missing = count;
        var met = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Steam.Meanwhile = () =>
        {
            if (Interlocked.Decrement(ref missing) == 0) met.TrySetResult();
            // The limit only ends a test in which one of them never comes.
            return met.Task.WaitAsync(TimeSpan.FromMinutes(1));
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

    /// <summary>
    /// 03 §13.5 step 6 — somebody orders the listing in the middle of the first look: before
    /// its row is read, or between that and the question whether it is on sale. The answer is
    /// about now: taken by somebody else, or by this buyer's own other click.
    /// </summary>
    [Theory]
    [InlineData(BeforeTheRow, false)]
    [InlineData(BeforeTheRow, true)]
    [InlineData(BeforeIsItOnSale, false)]
    [InlineData(BeforeIsItOnSale, true)]
    public async Task Whoever_Comes_A_Moment_Too_Late_Hears_Who_Took_It(string text, bool isOwn)
    {
        var rival = isOwn ? Buyer.Id : (await SaveBuyerAsync(1)).Id;
        await using var plain = Buying();
        await using var services = Buying(
            null, new BeforeSql(text, async () => Placed(await BuyAsync(plain, rival)), times: 1));

        var answer = await BuyAsync(services);

        var order = await AssertOneOrderAsync();
        Assert.Equal(rival, order.BuyerId);
        Assert.Equal(isOwn ? "ORDER_PENDING_WITH_SELLER" : "LISTING_TAKEN", answer.Refusal?.Code);
        if (isOwn) Assert.Equal($"{order.Id}", (string?)Details(answer)!["orderId"]);
        Assert.Single(Steam.Purchases);
    }

    private const string BeforeTheRow = "INNER JOIN [MarketplaceProducts]";
    private const string BeforeIsItOnSale = "SELECT CASE";

    /// <summary>The same unforced: nobody waits for anybody, so the late ones arrive at every moment.</summary>
    [Fact]
    public async Task Of_Twenty_Buyers_Nineteen_Hear_That_It_Is_Taken()
    {
        var buyers = new List<Guid>();
        for (var i = 0; i < 20; i++) buyers.Add((await SaveBuyerAsync(i)).Id);
        await using var services = Buying();
        for (var round = 0; round < 3; round++)
        {
            var answers = await Task.WhenAll(buyers.Select(b => BuyAsync(services, b)));

            await AssertOneOrderAsync();
            Assert.Single(answers, a => a.IsNew);
            Assert.Equal(Enumerable.Repeat("LISTING_TAKEN", 19), answers.Where(a => a.Value is null).Select(a => a.Refusal?.Code));
            await PutBackOnSaleAsync();
        }
    }

    [Fact]
    public async Task A_Double_Click_Always_Hears_Of_Its_Own_Order()
    {
        await using var services = Buying();
        for (var round = 0; round < 15; round++)
        {
            var answers = await Task.WhenAll(BuyAsync(services), BuyAsync(services));

            var order = await AssertOneOrderAsync();
            Assert.Single(answers, a => a.IsNew);
            var refused = Assert.Single(answers, a => a.Value is null);
            Assert.Equal("ORDER_PENDING_WITH_SELLER", refused.Refusal?.Code);
            Assert.Equal($"{order.Id}", (string?)Details(refused)!["orderId"]);
            await PutBackOnSaleAsync();
        }
    }

    private async Task PutBackOnSaleAsync()
    {
        await ChangeOfferAsync(l => (l.Status, l.ActiveOrderId) = (MarketplaceListingStatus.ACTIVE, null));
        await ChangeAsync(db => db.Set<MarketplaceOrder>().ExecuteDeleteAsync());
        Outbox.Invocations.Clear();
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

    /// <summary>The seller's own request (T191).</summary>
    private async Task<bool> SetPriceAsync(ServiceProvider services, string price)
    {
        await using var scope = services.CreateAsyncScope();
        var answer = await scope.ServiceProvider.GetRequiredService<IListingPriceChanger>().ChangeAsync(
            Seller.Id, new(false, "SET", null, [new(Offer.Id, price, "50.00")], false), default);
        return Assert.Single(answer.Value!.Results).Outcome == "CHANGED";
    }

    private async Task<bool> TakeDownAsync(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IListingKeeper>()
            .RemoveAsync(Seller.Id, Offer.Id, default)).Value is not null;
    }

    /// <summary>What the rival does: the seller's and the admin's own requests, and the price job's step.</summary>
    private async Task<bool> RunAsync(ServiceProvider services, Rival rival) => rival switch
    {
        Rival.PriceChange => await SetPriceAsync(services, "49.00"),
        Rival.Removal => await TakeDownAsync(services),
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

    /// <summary>
    /// ⚠ PARA (T191, criterion 9) — the buyer pays the price he saw or nothing: whoever is
    /// first, the other one is refused.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Price_Change_And_A_Purchase_Never_Both_Succeed(bool buyerFirst)
    {
        await using var plain = Buying();
        Task<OrderAnswer<MarketOrderDto>>? buying = null;
        // The buyer comes before the seller has the lock, and nothing keeps him from finishing;
        // or while the seller is writing, and then he cannot finish before the seller has.
        await using var services = Buying(null, new BeforeSql(
            buyerFirst ? ShortWait.AccountLock : "[Price] =",
            () =>
            {
                buying = Task.Run(() => BuyAsync(plain));
                return buyerFirst ? buying : GiveWayToAsync(buying);
            }, times: 1));

        Assert.Equal(!buyerFirst, await SetPriceAsync(services, "60.00"));

        Assert.Equal(buyerFirst ? null : "ORDER_TOTAL_CHANGED", (await buying!).Refusal?.Code);
        var after = await ReadListingAsync(Offer.Id);
        Assert.Equal(
            buyerFirst ? (MarketplaceListingStatus.RESERVED, 50m) : (MarketplaceListingStatus.ACTIVE, 60m),
            (after.Status, after.Price));
        Assert.Equal(buyerFirst ? [50m] : [], (await OrdersAsync()).Select(o => o.Price));
    }

    /// <summary>The same without anybody being held: neither both nor none.</summary>
    [Fact]
    public async Task Many_Price_Changes_And_Purchases_Leave_One_Winner()
    {
        await using var services = Buying();
        for (var round = 0; round < 8; round++)
        {
            var change = SetPriceAsync(services, "60.00");
            var buy = BuyAsync(services);
            await Task.WhenAll(change, buy);

            var isBought = (await buy).Value is not null;
            Assert.NotEqual(await change, isBought);
            Assert.Equal(isBought ? 50m : 60m, (await ReadListingAsync(Offer.Id)).Price);
            Assert.Equal(isBought ? 1 : 0, await CountAsync<MarketplaceOrder>());

            await ChangeOfferAsync(l => (l.Status, l.ActiveOrderId, l.Price) = (MarketplaceListingStatus.ACTIVE, null, 50m));
            await ChangeAsync(db => db.Set<MarketplaceOrder>().ExecuteDeleteAsync());
        }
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

    private sealed class TakenNumber(int number, int times) : SaveChangesInterceptor
    {
        private int _left = times;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            foreach (var entry in eventData.Context!.ChangeTracker.Entries<MarketplaceOrder>())
                if (entry.State == EntityState.Added && _left-- > 0) entry.Entity.Number = number;
            return ValueTask.FromResult(result);
        }
    }

    // ---------------- the deadlock's victim ----------------

    /// <summary>
    /// 05 §12.5 — a plain read, too, waits for locks and may be the one SQL Server gives up.
    /// Each command of an order in turn, before, under and after the lock: the buyer notices
    /// nothing, and Steam is asked once.
    /// </summary>
    [Fact]
    public async Task Whichever_Command_Is_The_Victim_The_Order_Is_Placed_And_Steam_Asked_Once()
    {
        var command = 1;
        for (var reached = true; reached; command++)
        {
            var victim = new VictimAt(command);
            await using var services = Buying(null, victim);
            var answer = await BuyAsync(services);

            Assert.True(answer.Value is not null, $"command {command}: {answer.Refusal?.Code}");
            Assert.Equal((1, 1), (Steam.Purchases.Count, await CountAsync<MarketplaceOrder>()));
            reached = victim.WasReached;
            Steam.Purchases.Clear();
            await ChangeOfferAsync(l => (l.Status, l.ActiveOrderId) = (MarketplaceListingStatus.ACTIVE, null));
            await ChangeAsync(db => db.Set<MarketplaceOrder>().ExecuteDeleteAsync());
        }
        Assert.InRange(command, 40, 90);
    }

    [Fact]
    public async Task Whichever_Command_Is_The_Victim_The_Page_Is_Shown()
    {
        var command = 1;
        for (var reached = true; reached; command++)
        {
            var victim = new VictimAt(command);
            await using var services = Buying(null, victim);
            var answer = await CheckoutAsync(services);
            Assert.True(answer.Value is not null, $"command {command}: {answer.Refusal?.Code}");
            reached = victim.WasReached;
        }
        Assert.InRange(command, 10, 20);
    }

    /// <summary>The victim is the read of Steam itself: it may have cost a read, so it is not made again.</summary>
    [Fact]
    public async Task A_Victim_Inside_The_Steam_Read_Is_Busy_And_Costs_No_Second_Read()
    {
        await using var services = Buying();
        Steam.Meanwhile = () => throw VictimAt.Error();

        var answer = await BuyAsync(services);

        Assert.Equal(("MARKET_BUSY", 5), (answer.Refusal?.Code, answer.Refusal?.RetryAfterSeconds));
        Assert.Equal((1, 0, 0), (Steam.Purchases.Count, await CountAsync<MarketplaceOrder>(), BuyMemory.TakeFailed()));
    }

    // ---------------- somebody holds the lock ----------------

    /// <summary>⚠ PARA — "busy" must be true: nothing was written, and it is no failed attempt.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task When_The_Lock_Does_Not_Come_The_Answer_Is_Busy(bool sellersRow)
    {
        await using var holder = CreateContext();
        var row = sellersRow ? Seller.Id : Buyer.Id;
        Guid? held = null;
        // Only what waits for the held row is hurried, and only while it is held.
        await using var services = Buying(null, new ShortWait("[MarketplaceAccounts]", () => held));
        Steam.Meanwhile = async () =>
        {
            await holder.Database.BeginTransactionAsync();
            await new MarketplaceAccounts(holder, null!).LockAsync([row], default);
            held = row;
        };
        var answer = await BuyAsync(services);
        await holder.Database.RollbackTransactionAsync();
        held = null;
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
