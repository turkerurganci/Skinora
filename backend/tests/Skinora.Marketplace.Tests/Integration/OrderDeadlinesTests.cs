using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Timeouts;
using static Skinora.Shared.Enums.MarketplaceOrderCloseReason;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T194 (5, 8) — the 30-second job (05 §12.8) and the clock it reads: the end of the time to
/// the second, one reminder, what stops the clock, and a run that dies or is made twice.
/// </summary>
public class OrderDeadlinesTests : ClosingTestBase
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    // ---------------- the end of the time ----------------

    [Fact]
    public async Task An_Unanswered_Order_Closes_At_The_End_Of_Its_Time_And_Not_A_Second_Before()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        Clock.Advance(TimeSpan.FromMinutes(30) - Second);
        await RunDeadlinesAsync(services);
        Assert.Equal(MarketplaceOrderStatus.AWAITING_SELLER, (await ReadOrderAsync(order.Id)).Status);

        Clock.Advance(Second);
        await RunDeadlinesAsync(services);

        Assert.Equal(Current, (await AssertClosedOnceAsync(order.Id, SELLER_NO_RESPONSE)).ClosedAt);
        Assert.Equal(Current, (await AccountAsync()).NoResponseSince);
        // The listing is on sale again, and hidden until the seller says so.
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(order.ListingId)).Status);
        Assert.Empty(await VisibleAsync(services));
        // A second run finds nothing.
        await RunDeadlinesAsync(services);
        await AssertClosedOnceAsync(order.Id, SELLER_NO_RESPONSE);
        Assert.Single(await FaultsAsync());
    }

    /// <summary>Criterion 5: an approval that began in time gets two minutes, and then nobody is blamed.</summary>
    [Fact]
    public async Task An_Approval_On_Its_Way_Is_Waited_For_Two_Minutes()
    {
        await using var services = Closing();
        var order = await WaitAsync(change: o => (o.ApprovalStartedAt, o.ApprovalFirstAttemptedAt) =
            (o.ApprovalDeadline.AddSeconds(-10), o.ApprovalDeadline.AddSeconds(-10)));

        Clock.Advance(TimeSpan.FromMinutes(30) + TimeSpan.FromSeconds(109));
        await RunDeadlinesAsync(services);
        await AssertUntouchedAsync(order);

        Clock.Advance(Second);
        await RunDeadlinesAsync(services);
        await AssertClosedOnceAsync(order.Id, STEAM_UNAVAILABLE);
        Assert.Empty(await FaultsAsync());
        Assert.Null((await AccountAsync()).NoResponseSince);
    }

    /// <summary>One absence is one event; its buyer is the one whose time ran out first.</summary>
    [Fact]
    public async Task The_First_To_Run_Out_Is_The_One_That_Counts()
    {
        await using var services = Closing();
        var buyers = await SaveBuyersAsync(3);
        for (var i = 0; i < 3; i++)
        {
            var minutes = 30 - i;
            await WaitAsync(buyers[i], change: o => o.ApprovalDeadline = Now.AddMinutes(minutes));
        }
        Clock.Advance(TimeSpan.FromMinutes(30));

        await RunDeadlinesAsync(services);

        Assert.Equal(3, (await ClosedEventsAsync()).Count(e => e.CloseReason == SELLER_NO_RESPONSE));
        Assert.Equal(buyers[2], Assert.Single(await FaultsAsync()).BuyerId);
    }

    // ---------------- the reminder ----------------

    [Fact]
    public async Task The_Seller_Is_Reminded_Once_When_Half_Of_The_Time_Is_Gone()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        Clock.Advance(TimeSpan.FromMinutes(15) - Second);
        await RunDeadlinesAsync(services);
        Assert.Empty(await RemindersAsync());

        Clock.Advance(Second);
        await RunDeadlinesAsync(services);
        var reminder = Assert.Single(await RemindersAsync());
        Assert.Equal(
            (order.Id, Seller.Id, Product.MarketHashName, 15, Current),
            (reminder.OrderId, reminder.SellerId, reminder.ItemName, reminder.RemainingMinutes, reminder.OccurredAt));
        Assert.Equal(Current, (await ReadOrderAsync(order.Id)).ApprovalReminderSentAt);

        foreach (var minutes in new[] { 1, 5, 8 })
        {
            Clock.Advance(TimeSpan.FromMinutes(minutes));
            await RunDeadlinesAsync(services);
        }
        Assert.Single(await RemindersAsync());
    }

    /// <summary>Not beside a stopped clock, and not for an order that has just ended.</summary>
    [Fact]
    public async Task Nobody_Is_Reminded_Of_What_Cannot_Be_Answered()
    {
        await using var services = Closing();
        Stops.Now = PlatformStops.Unknown;
        await WaitAsync(change: o => (o.TimeoutFrozenAt, o.TimeoutFreezeReason, o.TimeoutRemainingSeconds) =
            (Now, TimeoutFreezeReason.MAINTENANCE, 1));
        await WaitAsync(change: o => o.ApprovalDeadline = Now.AddMinutes(16));
        Clock.Advance(TimeSpan.FromMinutes(16));

        await RunDeadlinesAsync(services);

        Assert.Empty(await RemindersAsync());
        Assert.Single(await ClosedEventsAsync());
    }

    private Task<List<MarketplaceOrderApprovalReminderEvent>> RemindersAsync() =>
        EventsAsync<MarketplaceOrderApprovalReminderEvent>();

    /// <summary>The stamp and the message are one: a run that dies in between reminds next time.</summary>
    [Fact]
    public async Task A_Reminder_That_Was_Not_Kept_Is_Sent_By_The_Next_Run()
    {
        var order = await WaitAsync();
        Clock.Advance(TimeSpan.FromMinutes(20));
        await using (var dying = Closing(null, new BeforeCommit(() => throw new TimeoutException())))
            await RunDeadlinesAsync(dying);
        Assert.Empty(await RemindersAsync());
        Assert.Null((await ReadOrderAsync(order.Id)).ApprovalReminderSentAt);

        await using var services = Closing();
        await RunDeadlinesAsync(services);
        Assert.Equal(10, Assert.Single(await RemindersAsync()).RemainingMinutes);
    }

    /// <summary>Doğrulama S4-7 (47) — a deadlock's victim is made again in the same run, and still reminds once.</summary>
    [Fact]
    public async Task A_Reminder_That_Was_A_Deadlocks_Victim_Is_Sent_By_The_Same_Run()
    {
        await using var services = Closing(null, new BeforeSql(
            "[ApprovalReminderSentAt] = @", () => throw VictimAt.Error(), times: 1));
        await WaitAsync();
        Clock.Advance(TimeSpan.FromMinutes(20));

        await RunDeadlinesAsync(services);

        Assert.Single(await RemindersAsync());
    }

    // ---------------- twice, or half ----------------

    /// <summary>Two backends at the same moment: every order closes once, the absence counts once, each reminder goes once.</summary>
    [Fact]
    public async Task Two_Runs_At_The_Same_Moment_Do_Everything_Once()
    {
        var buyers = await SaveBuyersAsync(4);
        var late = new List<MarketplaceOrder>();
        foreach (var buyer in buyers) late.Add(await WaitAsync(buyer));
        var half = new List<MarketplaceOrder>();
        var secondSeller = (await SaveSellerAsync(1)).Id;
        foreach (var buyer in buyers)
            half.Add(await WaitAsync(buyer, secondSeller, change: o => o.ApprovalDeadline = Now.AddMinutes(40)));
        await ChangeAsync(db => db.Set<MarketplaceOrder>().ExecuteUpdateAsync(s => s.SetProperty(o => o.CreatedAt, Now)));
        Clock.Advance(TimeSpan.FromMinutes(30));
        await using var first = Closing();
        await using var second = Closing();

        await Task.WhenAll(RunDeadlinesAsync(first), RunDeadlinesAsync(second), RunDeadlinesAsync(first));

        foreach (var order in late) await AssertClosedOnceAsync(order.Id, SELLER_NO_RESPONSE);
        Assert.Single(await FaultsAsync());
        Assert.Equal(half.Select(o => o.Id).Order(), (await RemindersAsync()).Select(r => r.OrderId).Order());
    }

    /// <summary>The process ends in the middle: what was closed is closed, the rest is as it was, and the next run goes on.</summary>
    [Fact]
    public async Task A_Run_That_Dies_Half_Way_Is_Finished_By_The_Next()
    {
        var orders = new List<MarketplaceOrder>();
        foreach (var buyer in await SaveBuyersAsync(3)) orders.Add(await WaitAsync(buyer));
        Clock.Advance(TimeSpan.FromMinutes(30));
        var commits = 0;
        await using (var dying = Closing(null, new BeforeCommit(() =>
                         Interlocked.Increment(ref commits) == 1 ? Task.CompletedTask : throw new OperationCanceledException())))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunDeadlinesAsync(dying));

        var closed = Assert.Single(await ClosedEventsAsync()).OrderId;
        foreach (var order in orders.Where(o => o.Id != closed)) await AssertUntouchedAsync(order);

        await using var services = Closing();
        await RunDeadlinesAsync(services);
        foreach (var order in orders) await AssertClosedOnceAsync(order.Id, SELLER_NO_RESPONSE);
        Assert.Single(await FaultsAsync());
    }

    /// <summary>One order that cannot be closed does not keep the others open.</summary>
    [Fact]
    public async Task An_Order_That_Fails_Does_Not_Stop_The_Others()
    {
        var buyers = await SaveBuyersAsync(3);
        var orders = new List<MarketplaceOrder>();
        for (var i = 0; i < 3; i++)
        {
            var minutes = 28 + i;
            orders.Add(await WaitAsync(buyers[i], change: o => o.ApprovalDeadline = Now.AddMinutes(minutes)));
        }
        Clock.Advance(TimeSpan.FromMinutes(30));
        var commits = 0;
        await using var services = Closing(null, new BeforeCommit(() =>
            Interlocked.Increment(ref commits) == 1 ? throw new TimeoutException() : Task.CompletedTask));

        await RunDeadlinesAsync(services);

        await AssertUntouchedAsync(orders[0]);
        await AssertClosedOnceAsync(orders[1].Id, SELLER_NO_RESPONSE);
        await AssertClosedOnceAsync(orders[2].Id, SELLER_NO_RESPONSE);
        await RunDeadlinesAsync(services);
        await AssertClosedOnceAsync(orders[0].Id, SELLER_NO_RESPONSE);
    }

    // ---------------- the marketplace is closed ----------------

    /// <summary>05 §12.13: everything that still waits, also under a stopped clock; nobody is blamed or charged.</summary>
    [Fact]
    public async Task When_The_Marketplace_Is_Closed_Every_Waiting_Order_Closes()
    {
        await using var services = Closing();
        var orders = new[]
        {
            await WaitAsync(),
            await WaitAsync(change: o => o.ApprovalDeadline = Now.AddMinutes(-1)),
            await WaitAsync(change: o => (o.TimeoutFrozenAt, o.TimeoutFreezeReason, o.TimeoutRemainingSeconds) =
                (Now, TimeoutFreezeReason.MAINTENANCE, 600)),
        };
        await SetAsync("marketplace.enabled", "false");

        await RunDeadlinesAsync(services);

        foreach (var order in orders)
        {
            await AssertClosedOnceAsync(order.Id, MARKETPLACE_CLOSED);
            Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(order.ListingId)).Status);
        }
        Assert.Empty(await FaultsAsync());
        Assert.Null((await AccountAsync()).NoResponseSince);
    }

    /// <summary>The marketplace opens again between the look and the lock: what is true then decides.</summary>
    [Fact]
    public async Task A_Marketplace_That_Has_Just_Opened_Again_Closes_Nothing()
    {
        var order = await WaitAsync();
        await SetAsync("marketplace.enabled", "false");
        await using var services = Closing(null, new BeforeSql(
            "[LockedAt] = @", () => SetAsync("marketplace.enabled", "true"), times: 1));

        await RunDeadlinesAsync(services);

        await AssertUntouchedAsync(order);
    }

    // ---------------- the clock stands still ----------------

    private Task FreezeAsync(ServiceProvider services, TimeoutFreezeReason reason) =>
        ClockAsync(services, t => t.FreezeAsync(reason, default));

    private Task ResumeAsync(ServiceProvider services, TimeoutFreezeReason reason) =>
        ClockAsync(services, t => t.ResumeAsync(reason, default));

    private static Task ClockAsync(ServiceProvider services, Func<IWaitingOrderTimeouts, Task> change) =>
        WithAsync<IWaitingOrderTimeouts, bool>(services, async timeouts =>
        {
            await change(timeouts);
            return true;
        });

    /// <summary>Criterion 8: hours of maintenance or of a Steam outage cost the seller nothing.</summary>
    [Theory]
    [InlineData(TimeoutFreezeReason.MAINTENANCE)]
    [InlineData(TimeoutFreezeReason.STEAM_OUTAGE)]
    public async Task After_A_Stop_The_Time_Goes_On_With_What_Was_Left(TimeoutFreezeReason reason)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        Clock.Advance(TimeSpan.FromMinutes(20) + Second);
        SetStop(reason, true);
        await FreezeAsync(services, reason);
        var frozen = await ReadOrderAsync(order.Id);
        Assert.Equal((Current, reason, 599), (frozen.TimeoutFrozenAt, frozen.TimeoutFreezeReason, frozen.TimeoutRemainingSeconds));

        Clock.Advance(TimeSpan.FromHours(5));
        await RunDeadlinesAsync(services);
        Assert.Equal(MarketplaceOrderStatus.AWAITING_SELLER, (await ReadOrderAsync(order.Id)).Status);
        Assert.Empty(await RemindersAsync());

        SetStop(reason, false);
        await ResumeAsync(services, reason);
        var running = await ReadOrderAsync(order.Id);
        Assert.Equal((Current.AddSeconds(599), null, null, null),
            (running.ApprovalDeadline, running.TimeoutFrozenAt, running.TimeoutFreezeReason, running.TimeoutRemainingSeconds));
        Clock.Advance(TimeSpan.FromSeconds(598));
        await RunDeadlinesAsync(services);
        Assert.Equal(MarketplaceOrderStatus.AWAITING_SELLER, (await ReadOrderAsync(order.Id)).Status);
        Clock.Advance(Second);
        await RunDeadlinesAsync(services);
        await AssertClosedOnceAsync(order.Id, SELLER_NO_RESPONSE);
    }

    private void SetStop(TimeoutFreezeReason reason, bool isOn) => Stops.Now = new PlatformStops(
        Maintenance: reason == TimeoutFreezeReason.MAINTENANCE && isOn,
        SteamOutage: reason == TimeoutFreezeReason.STEAM_OUTAGE && isOn);

    /// <summary>Maintenance ends an outage's stop as little as the other way round; the first one keeps the time.</summary>
    [Fact]
    public async Task Of_Two_Stops_The_First_Holds_And_Only_Its_End_Lets_Go()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await FreezeAsync(services, TimeoutFreezeReason.MAINTENANCE);
        Clock.Advance(TimeSpan.FromMinutes(5));
        await FreezeAsync(services, TimeoutFreezeReason.STEAM_OUTAGE);
        await ResumeAsync(services, TimeoutFreezeReason.STEAM_OUTAGE);

        var after = await ReadOrderAsync(order.Id);
        Assert.Equal((Now, TimeoutFreezeReason.MAINTENANCE, 1800),
            (after.TimeoutFrozenAt, after.TimeoutFreezeReason, after.TimeoutRemainingSeconds));
    }

    /// <summary>05 §12.6: a network's own trouble does not touch the seller's time; nor does it touch what has ended.</summary>
    [Fact]
    public async Task Only_The_Two_Stops_Stop_And_Only_What_Waits()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await FreezeAsync(services, TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION);
        await FreezeAsync(services, TimeoutFreezeReason.EMERGENCY_HOLD);
        await AssertUntouchedAsync(order);
        Assert.Null((await ReadOrderAsync(order.Id)).TimeoutFrozenAt);

        await CloseAsync(services, order.Id, BUYER_WITHDREW);
        var before = (await ReadOrderAsync(order.Id)).ApprovalDeadline;
        await FreezeAsync(services, TimeoutFreezeReason.MAINTENANCE);
        await ClockAsync(services, t => t.ExtendAsync(TimeSpan.FromHours(1), default));
        var after = await ReadOrderAsync(order.Id);
        Assert.Equal((null, before), (after.TimeoutFrozenAt, after.ApprovalDeadline));
    }

    /// <summary>The time had run out, but the job had not come by: the stop gives nothing back.</summary>
    [Fact]
    public async Task A_Stop_Gives_No_New_Time()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        Clock.Advance(TimeSpan.FromMinutes(31));
        await FreezeAsync(services, TimeoutFreezeReason.MAINTENANCE);
        Assert.Equal(0, (await ReadOrderAsync(order.Id)).TimeoutRemainingSeconds);
        Clock.Advance(TimeSpan.FromHours(1));

        // The end of the maintenance has not reached it either: the job sees that it is over.
        await RunDeadlinesAsync(services);

        await AssertClosedOnceAsync(order.Id, SELLER_NO_RESPONSE);
    }

    /// <summary>In whole seconds, never more than there was; also for a deadline moved far ahead by a long outage.</summary>
    [Theory]
    [InlineData(0, 1800)]
    [InlineData(1, 1799)]
    [InlineData(999, 1799)]
    [InlineData(1000, 1799)]
    [InlineData(1_799_400, 0)]
    public async Task What_Is_Left_Is_Not_Rounded_Up(int millisecondsGone, int secondsLeft)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        var far = await WaitAsync(change: o => o.ApprovalDeadline = order.ApprovalDeadline.AddDays(400));
        Clock.Advance(TimeSpan.FromMilliseconds(millisecondsGone));

        await FreezeAsync(services, TimeoutFreezeReason.MAINTENANCE);

        Assert.Equal(secondsLeft, (await ReadOrderAsync(order.Id)).TimeoutRemainingSeconds);
        Assert.Equal((400 * 86_400) + secondsLeft, (await ReadOrderAsync(far.Id)).TimeoutRemainingSeconds);
    }

    /// <summary>The backend was off for a while (02 §3.3): the time it was off is given back, but not to a stopped clock.</summary>
    [Fact]
    public async Task A_Restart_Gives_Back_The_Time_The_Backend_Was_Off()
    {
        await using var services = Closing();
        var running = await WaitAsync();
        var frozen = await WaitAsync(change: o => (o.TimeoutFrozenAt, o.TimeoutFreezeReason, o.TimeoutRemainingSeconds) =
            (Now, TimeoutFreezeReason.MAINTENANCE, 600));
        Clock.Advance(TimeSpan.FromHours(2));

        await ClockAsync(services, t => t.ExtendAsync(TimeSpan.FromHours(2) + TimeSpan.FromMilliseconds(1), default));

        Assert.Equal(running.ApprovalDeadline.AddHours(2).AddSeconds(1), (await ReadOrderAsync(running.Id)).ApprovalDeadline);
        Assert.Equal((frozen.ApprovalDeadline, 600),
            ((await ReadOrderAsync(frozen.Id)).ApprovalDeadline, (await ReadOrderAsync(frozen.Id)).TimeoutRemainingSeconds));
    }

    /// <summary>
    /// The time of the outage could not be given back: until it is, nobody has answered too
    /// late, whoever asks, and the job tries again at each run. Who came after the outage gets
    /// nothing; a clock that was stopped in between gets it when it starts again.
    /// </summary>
    [Fact]
    public async Task The_Time_Of_An_Outage_Is_Owed_Until_It_Is_Given_Back()
    {
        var isBroken = true;
        await using var services = Closing(null, new BeforeSql(
            "DATEADD(second", () => isBroken ? throw new TimeoutException() : Task.CompletedTask));
        var order = await WaitAsync();
        var withdrawn = await WaitAsync((await SaveBuyerAsync(1)).Id);
        var stopped = await WaitAsync((await SaveBuyerAsync(2)).Id);
        // Its clock stood all the while, so it lost nothing.
        var standing = await WaitAsync((await SaveBuyerAsync(4)).Id, change: o =>
            (o.TimeoutFrozenAt, o.TimeoutFreezeReason, o.TimeoutRemainingSeconds) =
                (Current, TimeoutFreezeReason.EMERGENCY_HOLD, 7));
        Clock.Advance(TimeSpan.FromHours(2));
        await ClockAsync(services, t => t.ExtendAsync(TimeSpan.FromHours(2), default));

        // The time has run out by the clock, but not by the seller's fault.
        await RunDeadlinesAsync(services);
        Assert.Equal(BUYER_WITHDREW, (await WithdrawAsync(services, withdrawn)).Value is null
            ? null : (await ReadOrderAsync(withdrawn.Id)).CloseReason);
        await AssertUntouchedAsync(order);
        Assert.Empty(await FaultsAsync());
        Assert.Empty(await RemindersAsync());

        Clock.Advance(TimeSpan.FromSeconds(20));
        var later = await WaitAsync((await SaveBuyerAsync(3)).Id);
        await ChangeAsync(db => db.Set<MarketplaceOrder>().Where(o => o.Id == stopped.Id).ExecuteUpdateAsync(s => s
            .SetProperty(o => o.TimeoutFrozenAt, Current)
            .SetProperty(o => o.TimeoutFreezeReason, TimeoutFreezeReason.EMERGENCY_HOLD)
            .SetProperty(o => o.TimeoutRemainingSeconds, 5)));
        isBroken = false;
        await RunDeadlinesAsync(services);
        await RunDeadlinesAsync(services);

        Assert.Equal(order.ApprovalDeadline.AddHours(2), (await ReadOrderAsync(order.Id)).ApprovalDeadline);
        Assert.Equal(later.ApprovalDeadline, (await ReadOrderAsync(later.Id)).ApprovalDeadline);
        Assert.Equal(7205, (await ReadOrderAsync(stopped.Id)).TimeoutRemainingSeconds);
        Assert.Equal(7, (await ReadOrderAsync(standing.Id)).TimeoutRemainingSeconds);
        Assert.Empty(await FaultsAsync());

        // Paid is paid: the time runs out like any other.
        Clock.Advance(TimeSpan.FromMinutes(30));
        await RunDeadlinesAsync(services);
        await AssertClosedOnceAsync(order.Id, SELLER_NO_RESPONSE);
    }

    /// <summary>Doğrulama S4-7 (23) — what was given back at once is not owed on top of it.</summary>
    [Fact]
    public async Task What_Was_Given_Back_Is_Not_Owed()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await ClockAsync(services, t => t.ExtendAsync(TimeSpan.FromHours(2), default));

        await RunDeadlinesAsync(services);

        Assert.Equal(order.ApprovalDeadline.AddHours(2), (await ReadOrderAsync(order.Id)).ApprovalDeadline);
    }

    /// <summary>Two runs at the same moment give the time back once.</summary>
    [Fact]
    public async Task What_Is_Owed_Is_Paid_Once()
    {
        var left = 1;
        await using var services = Closing(null, new BeforeSql("DATEADD(second", () =>
            Interlocked.Decrement(ref left) == 0 ? throw new TimeoutException() : Task.Delay(200)));
        var order = await WaitAsync();
        await ClockAsync(services, t => t.ExtendAsync(TimeSpan.FromHours(2), default));
        Assert.Equal(order.ApprovalDeadline, (await ReadOrderAsync(order.Id)).ApprovalDeadline);

        await Task.WhenAll(RunDeadlinesAsync(services), RunDeadlinesAsync(services), RunDeadlinesAsync(services));

        Assert.Equal(order.ApprovalDeadline.AddHours(2), (await ReadOrderAsync(order.Id)).ApprovalDeadline);
    }

    /// <summary>
    /// A stop that missed an order: it was placed during it, or the backend started again in the
    /// middle of an outage it only remembered. The job looks at what is true now.
    /// </summary>
    [Theory]
    [InlineData(TimeoutFreezeReason.MAINTENANCE)]
    [InlineData(TimeoutFreezeReason.STEAM_OUTAGE)]
    public async Task The_Job_Makes_Up_For_A_Missed_Stop_And_A_Missed_End(TimeoutFreezeReason reason)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        Clock.Advance(TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(30));
        SetStop(reason, true);
        await RunDeadlinesAsync(services);
        Clock.Advance(TimeSpan.FromHours(1));
        await RunDeadlinesAsync(services);
        Assert.Equal((reason, 30), ((await ReadOrderAsync(order.Id)).TimeoutFreezeReason, (await ReadOrderAsync(order.Id)).TimeoutRemainingSeconds));

        // Not known is not over.
        Stops.Now = PlatformStops.Unknown;
        await RunDeadlinesAsync(services);
        Assert.NotNull((await ReadOrderAsync(order.Id)).TimeoutFrozenAt);

        SetStop(reason, false);
        await RunDeadlinesAsync(services);
        Assert.Equal((null, Current.AddSeconds(30)),
            ((await ReadOrderAsync(order.Id)).TimeoutFrozenAt, (await ReadOrderAsync(order.Id)).ApprovalDeadline));
    }

    /// <summary>Maintenance during an outage: when one ends, the other takes over, with the same time left.</summary>
    [Fact]
    public async Task A_Stop_That_Outlives_The_First_Takes_Over()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await FreezeAsync(services, TimeoutFreezeReason.STEAM_OUTAGE);
        Clock.Advance(TimeSpan.FromMinutes(45));
        Stops.Now = new PlatformStops(Maintenance: true, SteamOutage: false);

        await RunDeadlinesAsync(services);

        var after = await ReadOrderAsync(order.Id);
        Assert.Equal((MarketplaceOrderStatus.AWAITING_SELLER, TimeoutFreezeReason.MAINTENANCE, 1800),
            (after.Status, after.TimeoutFreezeReason, after.TimeoutRemainingSeconds));
    }

    /// <summary>
    /// Doğrulama S4-3 — the maintenance is over, but a backend that has just started does not know
    /// Steam yet: the clock waits for the answer, whoever is told of the end. "Fine" starts it;
    /// an outage keeps it standing, for its own reason.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task The_End_Of_A_Maintenance_Waits_Until_Steam_Is_Known(bool byTheSwitch, bool isOutage)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        // Long ago it was not known either; that does not count against the wait now.
        Stops.Now = new PlatformStops(Maintenance: false, SteamOutage: null);
        await RunDeadlinesAsync(services);
        Stops.Now = new PlatformStops(Maintenance: true, SteamOutage: false);
        await RunDeadlinesAsync(services);
        Clock.Advance(TimeSpan.FromHours(1));

        Stops.Now = new PlatformStops(Maintenance: false, SteamOutage: null);
        if (byTheSwitch) await ResumeAsync(services, TimeoutFreezeReason.MAINTENANCE);
        else await RunDeadlinesAsync(services);
        Clock.Advance(TimeSpan.FromMinutes(3));
        await RunDeadlinesAsync(services);
        Assert.Equal((Now, TimeoutFreezeReason.MAINTENANCE, 1800), await StoppedAsync(order));

        Stops.Now = new PlatformStops(Maintenance: false, SteamOutage: isOutage);
        await RunDeadlinesAsync(services);

        Assert.Equal(isOutage ? (Current, TimeoutFreezeReason.STEAM_OUTAGE, 1800) : (null, null, null), await StoppedAsync(order));
        if (!isOutage) Assert.Equal(Current.AddMinutes(30), (await ReadOrderAsync(order.Id)).ApprovalDeadline);
    }

    /// <summary>Nobody watches Steam, or nobody can tell: the order does not wait for ever, only ten minutes.</summary>
    [Fact]
    public async Task A_Steam_That_Stays_Unknown_Holds_The_Clock_Ten_Minutes()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await FreezeAsync(services, TimeoutFreezeReason.MAINTENANCE);
        Clock.Advance(TimeSpan.FromHours(1));
        Stops.Now = new PlatformStops(Maintenance: false, SteamOutage: null);
        await RunDeadlinesAsync(services);
        Clock.Advance(TimeSpan.FromMinutes(10) - Second);
        await RunDeadlinesAsync(services);
        Assert.Equal((Now, TimeoutFreezeReason.MAINTENANCE, 1800), await StoppedAsync(order));

        Clock.Advance(Second);
        await RunDeadlinesAsync(services);

        Assert.Equal((null, null, null), await StoppedAsync(order));
        Assert.Equal(Current.AddMinutes(30), (await ReadOrderAsync(order.Id)).ApprovalDeadline);
    }

    /// <summary>The ten minutes count from when Steam was lost sight of, not from the end of the maintenance.</summary>
    [Fact]
    public async Task What_Was_Unknown_All_Along_Does_Not_Hold_The_Clock_Again()
    {
        await using var services = Closing();
        var order = await WaitAsync();
        Stops.Now = new PlatformStops(Maintenance: true, SteamOutage: null);
        await RunDeadlinesAsync(services);
        Clock.Advance(TimeSpan.FromHours(1));
        await RunDeadlinesAsync(services);

        Stops.Now = new PlatformStops(Maintenance: false, SteamOutage: null);
        await ResumeAsync(services, TimeoutFreezeReason.MAINTENANCE);

        Assert.Equal((null, null, null), await StoppedAsync(order));
    }

    private async Task<(DateTime?, TimeoutFreezeReason?, int?)> StoppedAsync(MarketplaceOrder order)
    {
        var now = await ReadOrderAsync(order.Id);
        return (now.TimeoutFrozenAt, now.TimeoutFreezeReason, now.TimeoutRemainingSeconds);
    }

    /// <summary>Inside the caller's transaction the stop belongs to it; outside, an error stays here (O1).</summary>
    [Fact]
    public async Task An_Error_Reaches_Only_A_Caller_With_A_Transaction()
    {
        var order = await WaitAsync();
        await using var failing = Closing(null, new BeforeSql("[MarketplaceOrders]", () => throw new InvalidDataException()));

        await FreezeAsync(failing, TimeoutFreezeReason.MAINTENANCE);
        await Assert.ThrowsAsync<InvalidDataException>(() => InTransactionAsync(failing, s =>
            s.GetRequiredService<IWaitingOrderTimeouts>().FreezeAsync(TimeoutFreezeReason.MAINTENANCE, default)));

        await using var services = Closing();
        await using (var scope = services.CreateAsyncScope())
        {
            await using var transaction = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.BeginTransactionAsync();
            await scope.ServiceProvider.GetRequiredService<IWaitingOrderTimeouts>().FreezeAsync(TimeoutFreezeReason.MAINTENANCE, default);
            await transaction.RollbackAsync();
        }
        Assert.Null((await ReadOrderAsync(order.Id)).TimeoutFrozenAt);
    }
}
