using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Application.Account;
using Skinora.Users.Domain.Entities;
using static Skinora.Shared.Enums.MarketplaceOrderCloseReason;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T194 (9, O2 — ⚠ GÜVENLİK) — a closing against everything that wants the same order, listing
/// or counter, forced over a real SQL Server: one closing, one event, one counter.
/// </summary>
public class ClosingRaceTests : ClosingTestBase
{
    public enum Way
    {
        Withdrawal,
        Refusal,
        Time,
        Restriction,
    }

    private static MarketplaceOrderCloseReason ReasonOf(Way way) => way switch
    {
        Way.Withdrawal => BUYER_WITHDREW,
        Way.Refusal => SELLER_REJECTED,
        Way.Time => SELLER_NO_RESPONSE,
        _ => ACCOUNT_RESTRICTED,
    };

    /// <summary>The real request or job behind each way.</summary>
    private static async Task RunAsync(ServiceProvider services, Way way, MarketplaceOrder order)
    {
        switch (way)
        {
            case Way.Withdrawal:
                await WithdrawAsync(services, order);
                break;
            case Way.Refusal:
                await RejectAsync(services, order);
                break;
            case Way.Time:
                await RunDeadlinesAsync(services);
                break;
            default:
                await WithAsync<IRestrictedOrders, bool>(services, async orders =>
                {
                    await orders.CloseForUserAsync(order.SellerId, default);
                    return true;
                });
                break;
        }
    }

    /// <summary>
    /// The second comes when everything of the first is written and nothing is committed: it
    /// waits for the lock and then finds nothing to close. The time runs out in between, so
    /// for the second the end of the time is a reason too.
    /// </summary>
    [Theory]
    [InlineData(Way.Withdrawal, Way.Time)]
    [InlineData(Way.Time, Way.Withdrawal)]
    [InlineData(Way.Refusal, Way.Time)]
    [InlineData(Way.Time, Way.Refusal)]
    [InlineData(Way.Withdrawal, Way.Refusal)]
    [InlineData(Way.Refusal, Way.Withdrawal)]
    [InlineData(Way.Withdrawal, Way.Withdrawal)]
    [InlineData(Way.Refusal, Way.Refusal)]
    [InlineData(Way.Restriction, Way.Time)]
    [InlineData(Way.Time, Way.Restriction)]
    [InlineData(Way.Restriction, Way.Withdrawal)]
    [InlineData(Way.Restriction, Way.Refusal)]
    public async Task Whoever_Comes_Second_Finds_The_Order_Closed(Way first, Way second)
    {
        var order = await WaitAsync();
        // Before the end for the first; the job needs the end itself.
        Clock.Advance(TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(first == Way.Time ? 0 : 1));
        if (first == Way.Restriction) await SuspendSellerAsync();
        await using var plain = Closing();
        Task? rival = null;
        await using var services = Closing(null, new BeforeCommit(async () =>
        {
            if (Interlocked.CompareExchange(ref rival, Task.CompletedTask, null) is not null) return;
            Clock.Advance(TimeSpan.FromSeconds(1));
            // Another connection cannot see the first one's change yet.
            if (second == Way.Restriction) await SuspendSellerAsync();
            var other = Task.Run(() => RunAsync(plain, second, order));
            rival = other;
            await GiveWayToAsync(other);
        }));

        await RunAsync(services, first, order);
        await rival!;

        await AssertClosedOnceAsync(order.Id, ReasonOf(first));
        await AssertCountedOnceAsync(ReasonOf(first));
    }

    private Task SuspendSellerAsync() => ChangeAsync(db => db.Set<User>().Where(u => u.Id == Seller.Id)
        .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsSuspended, true).SetProperty(u => u.SuspendedAt, Now)));

    private async Task AssertCountedOnceAsync(MarketplaceOrderCloseReason reason)
    {
        Assert.Equal(reason is SELLER_REJECTED or SELLER_NO_RESPONSE ? 1 : 0, (await FaultsAsync()).Count);
        await using var services = Closing();
        Assert.Equal(reason == BUYER_WITHDREW ? 4 : 5, (await StandingAsync(services, Buyer.Id)).RemainingWithdrawals);
    }

    /// <summary>The same without anybody being held, everybody at once.</summary>
    [Fact]
    public async Task Everybody_At_Once_Closes_It_Once()
    {
        await using var services = Closing();
        for (var round = 0; round < 6; round++)
        {
            var order = await WaitAsync();
            Clock.Advance(TimeSpan.FromMinutes(30));
            await Task.WhenAll(
                WithdrawAsync(services, order), RejectAsync(services, order), RunDeadlinesAsync(services),
                WithdrawAsync(services, order), RunDeadlinesAsync(services));
            // The time was over for all of them.
            await AssertClosedOnceAsync(order.Id, SELLER_NO_RESPONSE);
        }
        Assert.Single(await FaultsAsync());
    }

    // ---------------- the counters ----------------

    /// <summary>
    /// Two refusals at the same moment, by two buyers, each the third event if the other is
    /// there: the ban must not be missed by both.
    /// </summary>
    [Fact]
    public async Task Two_Closings_At_Once_Do_Not_Both_Miss_The_Third_Event()
    {
        var buyers = await SaveBuyersAsync(3);
        var orders = new List<MarketplaceOrder>();
        foreach (var buyer in buyers) orders.Add(await WaitAsync(buyer));
        await using var plain = Closing();
        await CloseAsync(plain, orders[0].Id, SELLER_REJECTED);
        Task? rival = null;
        await using var services = Closing(null, new BeforeCommit(() =>
            GiveWayToAsync(rival ??= Task.Run(() => RejectAsync(plain, orders[1])))));

        await RejectAsync(services, orders[2]);
        await rival!;

        Assert.Equal((Now.AddHours(24), 3), ((await AccountAsync()).SalesBannedUntil, (await FaultsAsync()).Count));
        foreach (var order in orders) await AssertClosedOnceAsync(order.Id, SELLER_REJECTED);
    }

    /// <summary>The buyer's last two withdrawals at once, from two sellers: the ban is written.</summary>
    [Fact]
    public async Task Two_Withdrawals_At_Once_Do_Not_Both_Miss_The_Limit()
    {
        await using var plain = Closing();
        for (var i = 0; i < 3; i++) await CloseAsync(plain, (await WaitAsync()).Id, BUYER_WITHDREW);
        var first = await WaitAsync();
        var second = await WaitAsync(sellerId: (await SaveSellerAsync(1)).Id);
        Task? rival = null;
        await using var services = Closing(null, new BeforeCommit(() =>
            GiveWayToAsync(rival ??= Task.Run(() => WithdrawAsync(plain, second)))));

        await WithdrawAsync(services, first);
        await rival!;

        Assert.Equal(Now.AddHours(24), (await AccountAsync(Buyer.Id)).BuyerBannedUntil);
        await AssertClosedOnceAsync(first.Id, BUYER_WITHDREW);
        await AssertClosedOnceAsync(second.Id, BUYER_WITHDREW);
    }

    /// <summary>
    /// 05 §12.5 — while somebody has the account of either party, a closing waits for it and
    /// holds nothing: the order can still be read. Taken later, the two would wait for each other.
    /// </summary>
    [Theory]
    [InlineData(true, SELLER_REJECTED)]
    [InlineData(false, SELLER_REJECTED)]
    [InlineData(true, BUYER_WITHDREW)]
    [InlineData(false, BUYER_WITHDREW)]
    public async Task A_Closing_Takes_Both_Accounts_Before_The_Order(bool sellersIsHeld, MarketplaceOrderCloseReason reason)
    {
        var order = await WaitAsync();
        await using var services = Closing();
        await using var holder = CreateContext();
        await using var held = await holder.Database.BeginTransactionAsync();
        await new MarketplaceAccounts(holder, null!).LockAsync([sellersIsHeld ? Seller.Id : Buyer.Id], default);

        var closing = Task.Run(() => CloseAsync(services, order.Id, reason));
        Assert.NotSame(closing, await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(2))));
        await using (var reader = CreateContext())
        {
            reader.Database.SetCommandTimeout(TimeSpan.FromSeconds(3));
            Assert.Equal(
                MarketplaceOrderStatus.AWAITING_SELLER,
                (await reader.Set<MarketplaceOrder>().AsNoTracking().SingleAsync(o => o.Id == order.Id)).Status);
        }
        await held.CommitAsync();
        await closing;

        await AssertClosedOnceAsync(order.Id, reason);
    }

    /// <summary>Two people who order from each other end both orders at once: the locks are taken in one order.</summary>
    [Fact]
    public async Task Orders_In_Opposite_Directions_Do_Not_Deadlock()
    {
        await ChangeAsync(db => MakeSellerAsync(db, Buyer));
        await using var services = Closing();
        for (var round = 0; round < 5; round++)
        {
            var one = await WaitAsync(Buyer.Id, Seller.Id);
            var other = await WaitAsync(Seller.Id, Buyer.Id);
            await Task.WhenAll(
                CloseAsync(services, one.Id, STEAM_UNAVAILABLE), CloseAsync(services, other.Id, STEAM_UNAVAILABLE));
            await AssertClosedOnceAsync(one.Id, STEAM_UNAVAILABLE);
            await AssertClosedOnceAsync(other.Id, STEAM_UNAVAILABLE);
        }
    }

    /// <summary>
    /// 05 §12.5, doğrulama S4-1 — what other sellers ask is read before the accounts are held,
    /// and nothing is read for a decision once the first row is written. Somebody who holds
    /// another seller's account does not keep this order open, and is still named as the next offer.
    /// </summary>
    [Theory]
    [InlineData(SELLER_REJECTED)]
    [InlineData(SELLER_NO_RESPONSE)]
    [InlineData(BUYER_WITHDREW)]
    public async Task A_Closing_Holds_Nothing_While_It_Looks_At_Others(MarketplaceOrderCloseReason reason)
    {
        var order = await WaitAsync();
        var other = await SaveSellerAsync(1);
        await OnSaleAsync(other.Id, 55m);
        await using var holder = CreateContext();
        await using var services = Closing(null, new BeforeSql("[LockedAt] = @", async () =>
        {
            if (holder.Database.CurrentTransaction is not null) return;
            await holder.Database.BeginTransactionAsync();
            await new MarketplaceAccounts(holder, null!).LockAsync([other.Id], default);
        }));

        var closing = CloseAsync(services, order.Id, reason);
        Assert.Same(closing, await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(20))));
        await closing;
        await holder.Database.RollbackTransactionAsync();

        await AssertClosedOnceAsync(order.Id, reason);
        Assert.Equal(reason == BUYER_WITHDREW ? null : 55m, Assert.Single(await ClosedEventsAsync()).NextOfferPrice);
    }

    // ---------------- the listing ----------------

    /// <summary>⚠ PARA — the offer comes back to somebody who is already pressing "Buy": one order at a time.</summary>
    [Fact]
    public async Task A_Purchase_Of_The_Offer_That_Comes_Back_Waits_For_The_Closing()
    {
        await SaveAsync(Offer);
        await using var plain = Closing();
        var first = await ReadOrderAsync(Placed(await BuyAsync(plain)).OrderId);
        var next = (await SaveBuyerAsync(1)).Id;
        Task<OrderAnswer<MarketOrderDto>>? buying = null;
        await using var services = Closing(null, new BeforeCommit(() =>
            GiveWayToAsync(buying ??= Task.Run(() => BuyAsync(plain, Purchase(), next)))));

        await WithdrawAsync(services, first);
        var answer = await buying!;

        await using var db = CreateContext();
        var waiting = await db.Set<MarketplaceOrder>().AsNoTracking()
            .Where(o => o.Status == MarketplaceOrderStatus.AWAITING_SELLER).ToListAsync();
        var listing = await ReadListingAsync(Offer.Id);
        Assert.Equal((MarketplaceOrderStatus.CLOSED, BUYER_WITHDREW),
            ((await ReadOrderAsync(first.Id)).Status, (await ReadOrderAsync(first.Id)).CloseReason));
        // It saw the listing taken, or it waited and got it; the listing always belongs to the one order there is.
        if (answer.Value is null)
        {
            Assert.Equal("LISTING_TAKEN", answer.Refusal?.Code);
            Assert.Empty(waiting);
            Assert.Equal((MarketplaceListingStatus.ACTIVE, null), (listing.Status, listing.ActiveOrderId));
        }
        else
        {
            Assert.Equal((next, Offer.Id), (Assert.Single(waiting).BuyerId, waiting[0].ListingId));
            Assert.Equal((MarketplaceListingStatus.RESERVED, waiting[0].Id), (listing.Status, listing.ActiveOrderId));
        }
    }

    [Fact]
    public async Task Many_Closings_And_Purchases_Leave_The_Listing_With_Its_Order()
    {
        await SaveAsync(Offer);
        await using var services = Closing();
        for (var round = 0; round < 6; round++)
        {
            var (first, second) = ((await SaveBuyerAsync(2 * round)).Id, (await SaveBuyerAsync(2 * round + 1)).Id);
            var order = await ReadOrderAsync(Placed(await BuyAsync(services, Purchase(), first)).OrderId);

            var buying = BuyAsync(services, Purchase(), second);
            await Task.WhenAll(WithdrawAsync(services, order), buying);

            await using var db = CreateContext();
            var waiting = await db.Set<MarketplaceOrder>().AsNoTracking()
                .Where(o => o.Status == MarketplaceOrderStatus.AWAITING_SELLER).ToListAsync();
            var listing = await ReadListingAsync(Offer.Id);
            Assert.Equal((await buying).Value is null ? 0 : 1, waiting.Count);
            Assert.Equal(waiting.SingleOrDefault()?.Id, listing.ActiveOrderId);
            Assert.Equal(waiting.Count == 1 ? MarketplaceListingStatus.RESERVED : MarketplaceListingStatus.ACTIVE, listing.Status);
            if (waiting.Count == 1) await CloseAsync(services, waiting[0].Id, STEAM_UNAVAILABLE);
        }
    }

    /// <summary>The seller takes the listing down while its order ends: refused before, done after; never an order without its listing.</summary>
    [Theory]
    [InlineData(BUYER_WITHDREW)]
    [InlineData(SELLER_REJECTED)]
    public async Task Taking_The_Listing_Down_Waits_For_The_Closing(MarketplaceOrderCloseReason reason)
    {
        var order = await WaitAsync();
        await using var plain = Closing();
        Task<bool>? removal = null;
        await using var services = Closing(null, new BeforeCommit(() =>
            GiveWayToAsync(removal ??= Task.Run(() => WithAsync<IListingKeeper, bool>(plain, async k =>
                (await k.RemoveAsync(Seller.Id, order.ListingId, default)).Value is not null)))));

        await CloseAsync(services, order.Id, reason);
        await removal!;

        await AssertClosedOnceAsync(order.Id, reason);
        var listing = await ReadListingAsync(order.ListingId);
        Assert.Equal(
            reason == SELLER_REJECTED ? MarketplaceListingCloseReason.SELLER_REJECTED_ORDER
                : await removal! ? MarketplaceListingCloseReason.SELLER_REMOVED : null,
            listing.CloseReason);
    }

    // ---------------- the account ----------------

    /// <summary>An account with a waiting order is not deleted; one whose order has just ended is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_An_Account_Waits_For_The_Closing(bool deletesSeller)
    {
        var order = await WaitAsync();
        var userId = deletesSeller ? Seller.Id : Buyer.Id;
        await using var plain = Closing();
        Task<AccountDeleteOutcome>? deletion = null;
        await using var services = Closing(null, new BeforeCommit(() =>
            GiveWayToAsync(deletion ??= Task.Run(() => DeleteAccountAsync(plain, userId)))));

        await CloseAsync(services, order.Id, BUYER_WITHDREW);
        var outcome = await deletion!;

        await AssertClosedOnceAsync(order.Id, BUYER_WITHDREW);
        Assert.True(outcome is AccountDeleteOutcome.Success or AccountDeleteOutcome.HasActiveTransactions);
        var user = await ReadAsync<User>(u => u.Id == userId);
        Assert.Equal(outcome is AccountDeleteOutcome.Success, user.IsDeleted || user.IsDeactivated);
        // A deleted seller leaves nothing on sale, also not what the closing has just given back.
        if (deletesSeller && outcome is AccountDeleteOutcome.Success)
            Assert.Equal(MarketplaceListingStatus.CLOSED, (await ReadListingAsync(order.ListingId)).Status);
    }

    /// <summary>
    /// ⚠ GÜVENLİK — "Buy" has read the sanctions list, then the address is listed and the scan
    /// finds no order yet. The order appears after it, and the next run of the job closes it.
    /// </summary>
    [Fact]
    public async Task An_Order_That_Slips_Past_The_Scan_Is_Closed_By_The_Job()
    {
        await SaveAsync(Offer);
        await using var plain = Closing();
        await using var services = Closing(null, new BeforeSql("INSERT INTO [MarketplaceOrders]", async () =>
        {
            await SaveAsync(new SanctionedAddress
            {
                Id = Guid.NewGuid(),
                Address = BuyerRefund,
                Network = BlockchainNetwork.ETHEREUM,
                Source = "MANUAL",
                ListedAt = Now,
            });
            await WithAsync<IRestrictedOrders, bool>(plain, async orders =>
            {
                await orders.CloseForAddressAsync(BlockchainNetwork.ETHEREUM, BuyerRefund, default);
                return true;
            });
        }, times: 1));
        var order = Placed(await BuyAsync(services));

        await RunDeadlinesAsync(plain);

        await AssertClosedOnceAsync(order.OrderId, ACCOUNT_RESTRICTED);
    }

    /// <summary>
    /// 05 §12.5 — a deadlock's victim starts over from the beginning. Each command of a closing
    /// in turn: the order closes once, with one fault and one event.
    /// </summary>
    [Fact]
    public async Task Whichever_Command_Is_The_Victim_The_Order_Closes_Once()
    {
        var command = 1;
        for (var reached = true; reached; command++)
        {
            await ChangeAccountAsync(a => (a.NoResponseSince, a.NoResponsePeriodId, a.SalesFaultsCountedFrom) = (null, null, Now));
            var order = await WaitAsync();
            var victim = new VictimAt(command);
            await using var services = Closing(null, victim);

            Assert.True(await CloseAsync(services, order.Id, SELLER_NO_RESPONSE) == SELLER_NO_RESPONSE, $"command {command}");

            await AssertClosedOnceAsync(order.Id, SELLER_NO_RESPONSE);
            Assert.Single(await FaultsAsync(), f => f.OrderId == order.Id);
            reached = victim.WasReached;
        }
        Assert.InRange(command, 12, 60);
    }
}
