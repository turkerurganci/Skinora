using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T191 (9, O2) — two changes of one listing at the same moment, forced and over a real
/// SQL Server. "Buy" is <c>ListingTransitions.ReserveAsync</c> under the account lock, which
/// is what T193 will call.
/// </summary>
public class ListingManagementRaceTests : SellerPanelTestBase
{
    /// <summary>
    /// Services whose request stops once, right before <paramref name="text"/>, until
    /// <paramref name="rival"/> had the time to finish.
    /// </summary>
    private ServiceProvider Against(string text, Func<Task> rival) =>
        Panel(null, new BeforeSql(text, () => GiveWayToAsync(rival()), times: 1));

    private Task<bool> BuyListingAsync(ServiceProvider services, Guid listingId, decimal priceSeen) => Task.Run(() =>
        StepAsync(services, l => l.ReserveAsync(listingId, Guid.NewGuid(), priceSeen, Now, default)));

    /// <summary>
    /// ⚠ PARA, criterion 9 — the buyer pays the price he saw or nothing: whoever is first,
    /// the other one is refused.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Price_Change_And_A_Purchase_Never_Both_Succeed(bool buyerFirst)
    {
        var listing = await OnSaleAsync();
        await using var plain = Panel();
        Task<bool>? buying = null;
        // The buyer comes before the seller has the lock, or while the seller is writing.
        await using var services = Against(
            buyerFirst ? "SET [m].[LockedAt]" : "[Price] =", () => buying = BuyListingAsync(plain, listing.Id, 50m));

        var row = await SetPriceAsync(services, listing.Id, "60.00");

        Assert.Equal(buyerFirst, await buying!);
        Assert.Equal(buyerFirst ? ("UNCHANGED", "HAS_ORDER") : ("CHANGED", null), (row.Outcome, row.Reason));
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal(
            buyerFirst ? (MarketplaceListingStatus.RESERVED, 50m) : (MarketplaceListingStatus.ACTIVE, 60m),
            (after.Status, after.Price));
    }

    [Fact]
    public async Task Many_Price_Changes_And_Purchases_Leave_One_Winner()
    {
        await using var services = Panel();
        for (var round = 0; round < 8; round++)
        {
            var listing = await OnSaleAsync($"{300 + round}");
            var change = SetPriceAsync(services, listing.Id, "60.00");
            var buy = BuyListingAsync(services, listing.Id, 50m);
            await Task.WhenAll(change, buy);

            Assert.NotEqual((await change).Outcome == "CHANGED", await buy);
            Assert.Equal(await buy ? 50m : 60m, (await ReadListingAsync(listing.Id)).Price);
        }
    }

    /// <summary>Two windows of one seller: the second one was looking at a price that is gone.</summary>
    [Fact]
    public async Task The_Second_Price_Change_Does_Not_Overwrite_The_First()
    {
        var listing = await OnSaleAsync();
        await using var plain = Panel();
        await using var services = Against("SET [m].[LockedAt]", () => SetPriceAsync(plain, listing.Id, "70.00"));

        Assert.Equal("PRICE_CHANGED", (await SetPriceAsync(services, listing.Id, "60.00")).Reason);
        Assert.Equal(70m, (await ReadListingAsync(listing.Id)).Price);
    }

    // ---------------- the lifetime job, which holds no account lock ----------------

    /// <summary>
    /// The seller's request began in time and has written; the job, a moment past the end,
    /// waits for it. An extended listing stays; one with only a new price still ends.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_Job_Closes_By_The_End_It_Finds_After_Waiting(bool extend)
    {
        var listing = await OnSaleAsync(change: l => l.ExpiresAt = Now.AddMinutes(1));
        await using var plain = Panel();
        Task<bool>? job = null;
        await using var services = Panel(null, new BeforeCommit(() => GiveWayToAsync(job = Task.Run(async () =>
        {
            await using var scope = plain.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ListingTransitions>()
                .ExpireAsync(listing.Id, Now.AddMinutes(2), default);
        }))));

        if (extend) Assert.Equal(1, Value(await ExtendAsync(services, new ExtendRequest(null, [listing.Id]))).ExtendedCount);
        else Assert.Equal("CHANGED", (await SetPriceAsync(services, listing.Id, "60.00")).Outcome);

        Assert.Equal(!extend, await job!);
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal(
            extend ? (MarketplaceListingStatus.ACTIVE, NewEnd, 50m) : (MarketplaceListingStatus.CLOSED, Now.AddMinutes(1), 60m),
            (after.Status, after.ExpiresAt, after.Price));
    }

    public static TheoryData<string> Requests => ["price", "review", "extend", "remove"];

    /// <summary>The request has seen the listing on sale; before it writes, the job closes it.</summary>
    [Theory]
    [MemberData(nameof(Requests))]
    public async Task A_Listing_The_Job_Has_Just_Closed_Stays_Closed(string request)
    {
        await SetSteamPriceAsync(50m);
        var listing = await OnSaleAsync();
        await using var plain = Panel();
        var text = request switch { "price" => "[Price] =", "review" => "[Status] =", "extend" => "[ExpiresAt] =", _ => "[CloseReason] =" };
        await using var services = Against(text, async () =>
        {
            await using var scope = plain.CreateAsyncScope();
            Assert.True(await scope.ServiceProvider
                .GetRequiredService<ListingTransitions>()
                .ExpireAsync(listing.Id, Now.AddDays(26), default));
        });

        switch (request)
        {
            case "price":
                Assert.Equal("LISTING_CLOSED", (await SetPriceAsync(services, listing.Id, "60.00")).Reason);
                break;
            case "review":
                Assert.Equal("LISTING_CLOSED", (await SetPriceAsync(services, listing.Id, "200.00", review: true)).Reason);
                break;
            case "extend":
                Assert.Equal("LISTING_CLOSED",
                    Assert.Single(Value(await ExtendAsync(services, new ExtendRequest(null, [listing.Id]))).Skipped).Reason);
                break;
            default:
                // Whoever closed it first is the reason.
                Assert.Equal("EXPIRED", Value(await RemoveAsync(services, listing.Id)).CloseReason);
                break;
        }

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((MarketplaceListingStatus.CLOSED, MarketplaceListingCloseReason.EXPIRED, 50m),
            (after.Status, after.CloseReason, after.Price));
        Assert.Equal(0, await CountAsync<MarketplaceReview>());
    }

    /// <summary>O3 — two copies of the job, both past choosing the seller.</summary>
    [Fact]
    public async Task Two_Runs_At_Once_Send_One_Message()
    {
        await MakeBuyerASellerAsync();
        await OnSaleAsync("101", change: l => l.ExpiresAt = Now.AddDays(2));
        await OnSaleAsync("102", change: l => l.ExpiresAt = Now);
        await OnSaleAsync("201", sellerId: Buyer.Id, change: l => l.ExpiresAt = Now.AddDays(2));
        await using var plain = Panel();
        await using var services = Against("SET [m].[LockedAt]", () => RunLifetimeAsync(plain));

        await RunLifetimeAsync(services);

        Assert.Equal(new[] { Seller.Id, Buyer.Id }.Order(),
            (await EventsAsync<MarketplaceListingExpiringEvent>()).Select(e => e.SellerId).Order());
    }

    /// <summary>The job has found the seller; the seller extends before it takes the lock.</summary>
    [Fact]
    public async Task What_Was_Extended_In_Time_Is_Not_Announced()
    {
        var listing = await OnSaleAsync(change: l => l.ExpiresAt = Now.AddDays(2));
        await using var plain = Panel();
        await using var services = Against("SET [m].[LockedAt]", () => ExtendAsync(plain, new ExtendRequest(true, null)));

        await RunLifetimeAsync(services);

        Assert.Empty(await EventsAsync<MarketplaceListingExpiringEvent>());
        Assert.Null((await ReadListingAsync(listing.Id)).ExpiryNoticeSentAt);
    }

    // ---------------- the switch, and taking down ----------------

    /// <summary>Off and on at once: the answers, the row and the list agree on the one that came last.</summary>
    [Fact]
    public async Task The_Last_Turn_Of_The_Switch_Counts()
    {
        var listing = await OnSaleAsync();
        await using var plain = Panel();
        Task<SellingAnswer<AvailabilityDto>>? on = null;
        await using var services = Against("[IsSelling] =", () => on = SwitchAsync(plain, true));

        Assert.Equal(["NOT_SELLING"], Value(await SwitchAsync(services, false)).HiddenReasons.Select(r => r.Code));
        Assert.Empty(Value(await on!).HiddenReasons);

        Assert.True((await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id)).IsSelling);
        Assert.Equal([listing.Id], await VisibleAsync(plain));
    }

    /// <summary>
    /// Taking down and opening again: whichever comes second finds the state the first one
    /// left. The item is never in two open listings.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Taking_Down_And_Opening_Again_Follow_Each_Other(bool removeSecond)
    {
        var listing = await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED);
        await using var plain = Panel();
        Task<SellingAnswer<RemovedListingDto>>? removal = null;
        // Second: it waits for the reopening's lock. First: it finds the listing closed already.
        await using var services = Against(
            removeSecond ? "[CloseReason] =" : "SET [m].[LockedAt]", () => removal = RemoveAsync(plain, listing.Id));

        Assert.Equal("PUBLISHED", (await ReopenOneAsync(services, listing.Id)).Outcome);

        Assert.Equal(removeSecond ? "SELLER_REMOVED" : "EXPIRED", Value(await removal!).CloseReason);
        Assert.Equal(removeSecond ? MarketplaceListingStatus.CLOSED : MarketplaceListingStatus.ACTIVE,
            (await ReadListingAsync(listing.Id)).Status);
    }

    /// <summary>The marketplace closes, or an admin suspends the seller, after the first look: nothing is written.</summary>
    [Theory]
    [InlineData("MARKETPLACE_CLOSED")]
    [InlineData("ACCOUNT_SUSPENDED")]
    public async Task What_Changed_Before_The_Lock_Counts(string code)
    {
        var listing = await OnSaleAsync();
        await ChangeAccountAsync(a => a.NoResponseSince = Now);
        Task Change(bool on) => code == "MARKETPLACE_CLOSED"
            ? SetAsync("marketplace.enabled", on ? "false" : "true")
            : ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (on, on ? Now : null));

        async Task<string?> AskAsync<T>(Func<ServiceProvider, Task<SellingAnswer<T>>> ask) where T : class
        {
            await using var services = Against("SET [m].[LockedAt]", () => Change(true));
            var refusal = (await ask(services)).Refusal?.Code;
            await Change(false);
            return refusal;
        }

        Assert.Equal(code, await AskAsync(s => ChangePricesAsync(s, SetPrice(listing.Id, "60.00"))));
        Assert.Equal(code, await AskAsync(s => ExtendAsync(s, new ExtendRequest(true, null))));
        Assert.Equal(code, await AskAsync(s => SwitchAsync(s, false)));
        Assert.Equal(code, await AskAsync(ReopenSellingAsync));
        if (code == "ACCOUNT_SUSPENDED")
            Assert.Equal(code, await AskAsync(s => RemoveAsync(s, listing.Id)));

        var (after, account) = (
            await ReadListingAsync(listing.Id), await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id));
        Assert.Equal((50m, Now.AddDays(25), MarketplaceListingStatus.ACTIVE), (after.Price, after.ExpiresAt, after.Status));
        Assert.True(account.IsSelling);
        Assert.NotNull(account.NoResponseSince);
    }
}
