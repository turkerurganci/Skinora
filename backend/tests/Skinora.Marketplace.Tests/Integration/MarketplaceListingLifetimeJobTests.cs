using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T191 (6, O3) — the end of a listing's time, and the one message before it (05 §12.8).</summary>
public class MarketplaceListingLifetimeJobTests : SellerPanelTestBase
{
    private static readonly DateTime Soon = Now.AddDays(3);

    private Task<MarketplaceListing> EndingAsync(string asset, DateTime end, Guid? sellerId = null) =>
        OnSaleAsync(asset, sellerId: sellerId, change: l => l.ExpiresAt = end);

    [Fact]
    public async Task What_Has_Run_Out_Closes_And_Nothing_Else_Does()
    {
        var over = await EndingAsync("101", Now);
        var notYet = await EndingAsync("102", Now.AddSeconds(1));
        var (reserved, order) = await SaveReservedAsync(asset: "103");
        await ChangeListingAsync(reserved.Id, l => l.ExpiresAt = Now.AddDays(-1));
        var inReview = await InReviewAsync("104");
        await using var services = Panel();

        await RunLifetimeAsync(services);
        await RunLifetimeAsync(services);

        var closed = await ReadListingAsync(over.Id);
        Assert.Equal((MarketplaceListingStatus.CLOSED, MarketplaceListingCloseReason.EXPIRED, Now),
            (closed.Status, closed.CloseReason, closed.ClosedAt));
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(notYet.Id)).Status);
        Assert.Equal(MarketplaceListingStatus.IN_REVIEW, (await ReadListingAsync(inReview.Id)).Status);
        // The order goes on; it decides when it ends.
        var held = await ReadListingAsync(reserved.Id);
        Assert.Equal((MarketplaceListingStatus.RESERVED, order.Id), (held.Status, held.ActiveOrderId));
    }

    /// <summary>Criterion 6: one message for all of a seller's listings, however often the job runs.</summary>
    [Fact]
    public async Task Each_Seller_Gets_One_Message()
    {
        await MakeBuyerASellerAsync();
        var (first, second, later) = (
            await EndingAsync("101", Now.AddDays(1)), await EndingAsync("102", Soon), await EndingAsync("103", Soon.AddSeconds(1)));
        await EndingAsync("201", Soon, Buyer.Id);
        await EndingAsync("104", Now);
        await SaveReservedAsync(asset: "105");
        await using var services = Panel();

        await RunLifetimeAsync(services);
        await RunLifetimeAsync(services);

        var sent = await EventsAsync<MarketplaceListingExpiringEvent>();
        Assert.Equal(
            new HashSet<(Guid, int, int)> { (Seller.Id, 2, 3), (Buyer.Id, 1, 3) },
            sent.Select(e => (e.SellerId, e.ListingCount, e.NoticeDays)).ToHashSet());
        Assert.Equal(2, sent.Count);
        Assert.Equal((Now, Now, null), (
            (await ReadListingAsync(first.Id)).ExpiryNoticeSentAt, (await ReadListingAsync(second.Id)).ExpiryNoticeSentAt,
            (await ReadListingAsync(later.Id)).ExpiryNoticeSentAt));
    }

    [Fact]
    public async Task An_Extended_Listing_Is_Announced_Again_At_Its_New_End()
    {
        await EndingAsync(Asset, Soon);
        await using var services = Panel();
        await RunLifetimeAsync(services);
        await ExtendAsync(services, new ExtendRequest(true, null));
        await RunLifetimeAsync(services);
        Assert.Single(await EventsAsync<MarketplaceListingExpiringEvent>());

        Clock.Advance(TimeSpan.FromDays(27));
        await RunLifetimeAsync(services);

        Assert.Equal(2, (await EventsAsync<MarketplaceListingExpiringEvent>()).Count);
    }

    /// <summary>The message counts everything that is about to end, also what an earlier one named.</summary>
    [Fact]
    public async Task A_Later_Message_Counts_The_Listings_Of_The_Earlier_One()
    {
        await EndingAsync("101", Soon);
        await EndingAsync("102", Soon.AddHours(2));
        await using var services = Panel();

        await RunLifetimeAsync(services);
        Clock.Advance(TimeSpan.FromHours(2));
        await RunLifetimeAsync(services);

        Assert.Equal([1, 2], (await EventsAsync<MarketplaceListingExpiringEvent>()).Select(e => e.ListingCount).Order());
    }

    /// <summary>O3 — the run dies between the stamp and the message, or right after both.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Run_That_Dies_Sends_The_Message_Neither_Never_Nor_Twice(bool beforeMessage)
    {
        var listing = await EndingAsync(Asset, Soon);
        await using (var dying = beforeMessage
            ? Panel(null, new BeforeSql("INTO [OutboxMessages]", () => throw new OperationCanceledException()))
            : Panel())
        {
            if (beforeMessage)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunLifetimeAsync(dying));
            else
                await RunLifetimeAsync(dying);
        }
        Assert.Equal(beforeMessage, (await ReadListingAsync(listing.Id)).ExpiryNoticeSentAt is null);
        await using var services = Panel();

        await RunLifetimeAsync(services);

        Assert.Single(await EventsAsync<MarketplaceListingExpiringEvent>());
    }

    /// <summary>One seller, or one listing, that fails leaves the others alone and is tried again.</summary>
    [Fact]
    public async Task A_Fault_Of_One_Does_Not_Stop_The_Others()
    {
        await MakeBuyerASellerAsync();
        await EndingAsync("101", Soon);
        await EndingAsync("201", Soon, Buyer.Id);
        var (over, alsoOver) = (await EndingAsync("102", Now), await EndingAsync("103", Now));
        var closings = 0;
        await using (var failing = Panel(null,
            new BeforeSql("INTO [OutboxMessages]", () => throw new InvalidOperationException(), times: 1),
            new BeforeSql("[CloseReason] =", () => ++closings == 1 ? throw new InvalidOperationException() : Task.CompletedTask)))
        {
            await RunLifetimeAsync(failing);
        }
        Assert.Single(await EventsAsync<MarketplaceListingExpiringEvent>());
        Assert.Single(await ListingsAsync(), l => l.Status == MarketplaceListingStatus.CLOSED);

        await using var services = Panel();
        await RunLifetimeAsync(services);

        Assert.Equal([Seller.Id, Buyer.Id],
            (await EventsAsync<MarketplaceListingExpiringEvent>()).Select(e => e.SellerId).OrderBy(id => id == Buyer.Id));
        Assert.All([await ReadListingAsync(over.Id), await ReadListingAsync(alsoOver.Id)],
            l => Assert.Equal(MarketplaceListingStatus.CLOSED, l.Status));
    }

    [Fact]
    public async Task More_Than_One_Batch_Is_Closed_In_One_Run()
    {
        await ChangeAsync(db =>
        {
            for (var i = 0; i < MarketplaceListingLifetimeJob.BatchSize + 3; i++)
            {
                var listing = Listing($"{5000 + i}");
                listing.ExpiresAt = Now.AddMinutes(-i);
                db.Add(listing);
            }
            return Task.CompletedTask;
        });
        await using var services = Panel();

        await RunLifetimeAsync(services);

        Assert.All(await ListingsAsync(), l => Assert.Equal(MarketplaceListingStatus.CLOSED, l.Status));
    }

    /// <summary>Who cannot extend is not told to; the message comes when he can. The end does not wait.</summary>
    [Theory]
    [InlineData("marketplace closed")]
    [InlineData("suspended")]
    [InlineData("deactivated")]
    public async Task Nobody_Is_Told_To_Extend_What_Cannot_Be_Extended(string why)
    {
        await EndingAsync("101", Soon);
        var over = await EndingAsync("102", Now);
        Task SetAsync(bool on) => why switch
        {
            "marketplace closed" => this.SetAsync("marketplace.enabled", on ? "false" : "true"),
            "suspended" => ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (on, on ? Now : null)),
            _ => ChangeSellerAsync(u => (u.IsDeactivated, u.DeactivatedAt) = (on, on ? Now : null)),
        };
        await using var services = Panel();

        await SetAsync(true);
        await RunLifetimeAsync(services);
        Assert.Empty(await EventsAsync<MarketplaceListingExpiringEvent>());
        Assert.Equal(MarketplaceListingStatus.CLOSED, (await ReadListingAsync(over.Id)).Status);

        await SetAsync(false);
        await RunLifetimeAsync(services);
        Assert.Single(await EventsAsync<MarketplaceListingExpiringEvent>());
        Assert.Empty(Steam.Reads);
    }
}
