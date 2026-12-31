using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;
using Skinora.Shared.Steam;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T191 (3, 4, 7) — "I am selling" (MK17), opening again (MK18) and telling the seller what was hidden.</summary>
public class SellerAvailabilityTests : SellerPanelTestBase
{
    private static readonly Guid Period = Guid.NewGuid();

    private Task HideAsync(bool noResponse = false, bool isPrivate = false, DateTime? readAt = null) => ChangeAccountAsync(a =>
    {
        if (noResponse) (a.NoResponseSince, a.NoResponsePeriodId) = (Now.AddHours(-2), Period);
        if (isPrivate) (a.InventoryPrivateSince, a.InventoryPrivatePeriodId) = (Now.AddHours(-1), Period);
        a.InventoryReadAt = readAt;
    });

    private Task<MarketplaceAccount> AccountAsync() => ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id);

    // ---------------- MK17 ----------------

    [Fact]
    public async Task The_Switch_Hides_Everything_And_Brings_It_Back()
    {
        var (first, second) = (await OnSaleAsync("101"), await OnSaleAsync("102"));
        var (reserved, order) = await SaveReservedAsync(asset: "103");
        await using var services = Panel();

        for (var i = 0; i < 2; i++)
        {
            var off = Value(await SwitchAsync(services, false));
            Assert.False(off.IsSelling);
            Assert.Equal(["NOT_SELLING"], off.HiddenReasons.Select(r => r.Code));
            Assert.Empty(await VisibleAsync(services));
        }
        // The listings themselves are untouched, and so is the order that was there before.
        Assert.All([await ReadListingAsync(first.Id), await ReadListingAsync(second.Id)], l =>
            Assert.Equal((MarketplaceListingStatus.ACTIVE, Now.AddDays(25)), (l.Status, l.ExpiresAt)));
        Assert.Equal(MarketplaceListingStatus.RESERVED, (await ReadListingAsync(reserved.Id)).Status);
        Assert.Equal(MarketplaceOrderStatus.AWAITING_SELLER, (await ReadAsync<MarketplaceOrder>(o => o.Id == order.Id)).Status);

        var on = Value(await SwitchAsync(services, true));
        Assert.True(on.IsSelling);
        Assert.Empty(on.HiddenReasons);
        Assert.Equal(new HashSet<Guid> { first.Id, second.Id }, (await VisibleAsync(services)).ToHashSet());
        // The seller's own doing needs no message (05 §12.12).
        Assert.Empty(await EventsAsync<MarketplaceListingsHiddenEvent>());
    }

    [Fact]
    public async Task The_Switch_Does_Not_Lift_Another_Reason()
    {
        await OnSaleAsync();
        await HideAsync(noResponse: true);
        await using var services = Panel();

        Assert.Equal(["NO_RESPONSE"], Value(await SwitchAsync(services, true)).HiddenReasons.Select(r => r.Code));
        Assert.Empty(await VisibleAsync(services));
        Assert.Equal("VALIDATION_ERROR", (await SwitchAsync(services, null)).Refusal?.Code);
    }

    // ---------------- MK18 ----------------

    [Fact]
    public async Task Not_Answering_Is_Lifted_Without_Asking_Steam()
    {
        await OnSaleAsync();
        await HideAsync(noResponse: true);
        await using var services = Panel();

        var answer = Value(await ReopenSellingAsync(services));

        Assert.Equal(1, answer.VisibleCount);
        Assert.Empty(answer.HiddenReasons);
        var account = await AccountAsync();
        Assert.Equal((null, null), (account.NoResponseSince, account.NoResponsePeriodId));
        Assert.Empty(Steam.Reads);
        // Again: nothing left to lift.
        Assert.Equal(1, Value(await ReopenSellingAsync(services)).VisibleCount);
    }

    /// <summary>Also a list Steam sent short: it could be read, so the inventory is not private.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_Inventory_That_Can_Be_Read_Again_Opens(bool isComplete)
    {
        await OnSaleAsync();
        await HideAsync(noResponse: true, isPrivate: true, readAt: Now);
        Steam.IsComplete = isComplete;
        await using var services = Panel();

        Assert.Equal(1, Value(await ReopenSellingAsync(services)).VisibleCount);

        var account = await AccountAsync();
        Assert.Equal((null, null, null, null), (account.InventoryPrivateSince, account.InventoryPrivatePeriodId,
            account.NoResponseSince, account.NoResponsePeriodId));
        Assert.Equal([true], Steam.Reads);
    }

    public static TheoryData<string, string> Unreadable => new()
    {
        { "private", "INVENTORY_PRIVATE" },
        { "unavailable", "STEAM_UNAVAILABLE" },
        { "blocked", "STEAM_UNAVAILABLE" },
        { "no inventory", "INVENTORY_NOT_FOUND" },
        { "busy", "MARKET_BUSY" },
        { "limit", "RATE_LIMIT_EXCEEDED" },
        { "closed", "MARKETPLACE_CLOSED" },
    };

    /// <summary>Criterion 4: only an inventory that was really read opens; otherwise no reason goes, not even the other one.</summary>
    [Theory]
    [MemberData(nameof(Unreadable))]
    public async Task Anything_Else_Lifts_Nothing(string read, string code)
    {
        await OnSaleAsync();
        await HideAsync(noResponse: true, isPrivate: true);
        Steam.Answer = read switch
        {
            "private" => MarketRead<SellerInventory>.Of(SellerInventory.Private(Now)),
            "unavailable" => MarketRead<SellerInventory>.Of(SellerInventory.Unavailable),
            "blocked" => MarketRead<SellerInventory>.Of(SellerInventory.Blocked(30)),
            "no inventory" => MarketRead<SellerInventory>.Of(SellerInventory.NoInventory(Now)),
            "busy" => MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.Busy, 9),
            "limit" => MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.LimitReached, 9),
            _ => MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.Closed),
        };
        await using var services = Panel();

        var answer = await ReopenSellingAsync(services);

        Assert.Equal(code, answer.Refusal?.Code);
        Assert.Equal(read is "busy" or "limit" ? 9 : 0, answer.RetryAfterSeconds);
        var account = await AccountAsync();
        Assert.Equal((Period, Period), (account.InventoryPrivatePeriodId, account.NoResponsePeriodId));
        Assert.Empty(await VisibleAsync(services));
    }

    /// <summary>The scan reads too: found private after this request had read it, or hidden while it looked elsewhere.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Later_Private_Read_Is_Not_Overruled(bool wasPrivateBefore)
    {
        await OnSaleAsync();
        await HideAsync(noResponse: true, isPrivate: wasPrivateBefore);
        await using var plain = Panel();
        Task ScanAsync() => RefreshAsync(plain, Seller.Id, SellerInventory.Private(Now.AddSeconds(1)));
        if (wasPrivateBefore) Steam.Meanwhile = ScanAsync;
        await using var services = wasPrivateBefore
            ? Panel()
            : Panel(null, new BeforeSql("SET [m].[LockedAt]", ScanAsync, times: 1));

        var answer = await ReopenSellingAsync(services);

        Assert.Equal("MARKET_BUSY", answer.Refusal?.Code);
        var account = await AccountAsync();
        Assert.NotNull(account.InventoryPrivateSince);
        Assert.NotNull(account.NoResponseSince);
    }

    [Fact]
    public async Task Other_Reasons_Stay_And_Are_Named()
    {
        await OnSaleAsync();
        await HideAsync(noResponse: true);
        await ChangeAccountAsync(a => a.SalesBannedUntil = Now.AddHours(3));
        await using var services = Panel();

        var answer = Value(await ReopenSellingAsync(services));

        Assert.Equal(0, answer.VisibleCount);
        Assert.Equal([new("SALES_BAN", Now.AddHours(3), null, [], false)], answer.HiddenReasons.Select(r => r with { Conditions = [] }),
            Comparer);
    }

    private static readonly IEqualityComparer<HiddenReasonDto> Comparer = EqualityComparer<HiddenReasonDto>.Create(
        (a, b) => (a!.Code, a.Until, a.Count, a.CanReopen) == (b!.Code, b.Until, b.Count, b.CanReopen));

    // ---------------- telling the seller ----------------

    /// <summary>One message for one period, in the transaction that opened it.</summary>
    [Fact]
    public async Task The_First_Private_Read_Tells_The_Seller()
    {
        await OnSaleAsync();
        await using var services = Panel();

        for (var i = 0; i < 3; i++)
            await RefreshAsync(services, Seller.Id, SellerInventory.Private(Now.AddMinutes(i)));

        var sent = Assert.Single(await EventsAsync<MarketplaceListingsHiddenEvent>());
        Assert.Equal((Seller.Id, MarketplaceListingsHiddenReason.INVENTORY_PRIVATE, null, Now),
            (sent.SellerId, sent.Reason, sent.HiddenUntil, sent.OccurredAt));

        // Opened again, private again: a new period.
        Clock.Advance(TimeSpan.FromMinutes(10));
        await ChangeAccountAsync(a => (a.InventoryPrivateSince, a.InventoryPrivatePeriodId) = (null, null));
        await RefreshAsync(services, Seller.Id, SellerInventory.Private(Now.AddMinutes(10)));
        Assert.Equal(2, (await EventsAsync<MarketplaceListingsHiddenEvent>()).Count);
    }

    [Fact]
    public async Task A_Stamp_Whose_Message_Is_Not_Saved_Is_Not_Written_Either()
    {
        await OnSaleAsync();
        await using var services = Panel(null, new BeforeSql("INTO [OutboxMessages]", () => throw new InvalidOperationException()));

        await Assert.ThrowsAnyAsync<Exception>(() => RefreshAsync(services, Seller.Id, SellerInventory.Private(Now)));

        Assert.Null((await AccountAsync()).InventoryPrivateSince);
        Assert.Empty(await EventsAsync<MarketplaceListingsHiddenEvent>());
    }

    /// <summary>Nothing was on sale, or the whole marketplace is closed: nobody was hidden by this.</summary>
    [Theory]
    [InlineData("reserved only")]
    [InlineData("marketplace closed")]
    public async Task Nothing_Hidden_Nothing_Said(string why)
    {
        if (why == "reserved only") await SaveReservedAsync();
        else await OnSaleAsync();
        await using var services = Panel();
        if (why == "marketplace closed") await SetAsync("marketplace.enabled", "false");

        await RefreshAsync(services, Seller.Id, SellerInventory.Private(Now));

        Assert.NotNull((await AccountAsync()).InventoryPrivateSince);
        Assert.Empty(await EventsAsync<MarketplaceListingsHiddenEvent>());
    }

    [Fact]
    public async Task Losing_The_Right_To_Trade_Is_Told_Once()
    {
        await OnSaleAsync();
        TradeProbe.Result = SteamAccountLimitedProbeResult.Limited;
        await using var services = Panel();

        foreach (var hours in new[] { 25, 1, 1 })
        {
            Clock.Advance(TimeSpan.FromHours(hours));
            Assert.Equal("STEAM_ACCOUNT_LIMITED", (await PublishAsync(services, (Second, "50.00"))).Refusal?.Code);
        }

        Assert.Equal(MarketplaceListingsHiddenReason.ACCOUNT_CONDITION,
            Assert.Single(await EventsAsync<MarketplaceListingsHiddenEvent>()).Reason);
        Assert.Equal(TradeEligibilitySnapshot.NOT_ELIGIBLE, (await AccountAsync()).TradeEligibility);
    }

    // ---------------- suspension and flag ----------------

    private readonly HashSet<Guid> _processed = [];

    private ServiceProvider Consumers() => Panel(s =>
    {
        var store = new Mock<IProcessedEventStore>();
        store.Setup(p => p.ExistsAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, string _, CancellationToken _) => _processed.Contains(id));
        store.Setup(p => p.MarkAsProcessedAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((Guid id, string _, CancellationToken _) => _processed.Add(id)).Returns(Task.CompletedTask);
        s.AddSingleton(store.Object);
        s.AddScoped<HiddenByAccountConditionConsumer>();
    });

    private static async Task DeliverAsync(ServiceProvider services, Func<HiddenByAccountConditionConsumer, Task> handle)
    {
        await using var scope = services.CreateAsyncScope();
        await handle(scope.ServiceProvider.GetRequiredService<HiddenByAccountConditionConsumer>());
        // The outbox dispatcher does this.
        await scope.ServiceProvider.GetRequiredService<Skinora.Shared.Persistence.AppDbContext>().SaveChangesAsync();
    }

    private AccountSuspendedEvent Suspended() => new(Guid.NewGuid(), Seller.Id, "reason", null, Now);

    private FraudFlagCreatedEvent Flagged(FraudFlagScope scope = FraudFlagScope.ACCOUNT_LEVEL) => new(
        Guid.NewGuid(), Guid.NewGuid(), Seller.Id, null, scope, FraudFlagType.MULTI_ACCOUNT, false, Now);

    [Fact]
    public async Task A_Suspension_Tells_The_Seller_Once()
    {
        await OnSaleAsync();
        await using var services = Consumers();
        var suspended = Suspended();

        // Lifted before the event came.
        await DeliverAsync(services, c => c.Handle(Suspended(), default));
        Assert.Empty(await EventsAsync<MarketplaceListingsHiddenEvent>());

        await ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, Now));
        await DeliverAsync(services, c => c.Handle(suspended, default));
        await DeliverAsync(services, c => c.Handle(suspended, default));

        var sent = Assert.Single(await EventsAsync<MarketplaceListingsHiddenEvent>());
        Assert.Equal((Seller.Id, MarketplaceListingsHiddenReason.ACCOUNT_CONDITION), (sent.SellerId, sent.Reason));
    }

    [Fact]
    public async Task Only_The_Flag_That_Hides_The_Listings_Tells_The_Seller()
    {
        await OnSaleAsync();
        await using var services = Consumers();

        // Lifted before the event was delivered.
        await DeliverAsync(services, c => c.Handle(Flagged(), default));
        Assert.Empty(await EventsAsync<MarketplaceListingsHiddenEvent>());

        await FlagAsync(Seller.Id);
        // The suspension has hidden them already.
        await ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, Now));
        await DeliverAsync(services, c => c.Handle(Flagged(), default));
        Assert.Empty(await EventsAsync<MarketplaceListingsHiddenEvent>());
        await ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (false, null));

        await DeliverAsync(services, c => c.Handle(Flagged(FraudFlagScope.TRANSACTION_PRE_CREATE), default));
        Assert.Empty(await EventsAsync<MarketplaceListingsHiddenEvent>());
        await DeliverAsync(services, c => c.Handle(Flagged(), default));
        Assert.Single(await EventsAsync<MarketplaceListingsHiddenEvent>());

        await FlagAsync(Seller.Id);
        await DeliverAsync(services, c => c.Handle(Flagged(), default));
        Assert.Single(await EventsAsync<MarketplaceListingsHiddenEvent>());
    }

    /// <summary>O1 — the same event carries P2P's own message; the marketplace's trouble is not its trouble.</summary>
    [Fact]
    public async Task A_Fault_Stays_Inside()
    {
        await OnSaleAsync();
        await ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, Now));
        await using var services = Panel(s =>
        {
            s.AddSingleton(Mock.Of<IProcessedEventStore>());
            s.AddScoped<HiddenByAccountConditionConsumer>();
        }, new BeforeSql("[MarketplaceListings]", () => throw new InvalidOperationException()));

        await DeliverAsync(services, c => c.Handle(Suspended(), default));

        Assert.Empty(await EventsAsync<MarketplaceListingsHiddenEvent>());
    }
}
