using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T191 (1) — extending listings (MK10) and taking one down (MK11); 03 §13.4.</summary>
public class ListingKeeperTests : SellerPanelTestBase
{
    [Fact]
    public async Task All_Listings_Get_Thirty_Days_From_Now_And_The_Notice_Starts_Over()
    {
        await MakeBuyerASellerAsync();
        var (soon, hidden) = (
            await OnSaleAsync("101", change: l => (l.ExpiresAt, l.ExpiryNoticeSentAt) = (Now.AddDays(1), Now.AddDays(-2))),
            await OnSaleAsync("102", price: 5m));
        var (reserved, _) = await SaveReservedAsync(asset: "103");
        var inReview = await InReviewAsync("104");
        var overdue = await OnSaleAsync("105", change: l => l.ExpiresAt = Now);
        await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED, "106");
        var others = await OnSaleAsync("107", sellerId: Buyer.Id);
        await using var services = Panel();

        var answer = Value(await ExtendAsync(services, new ExtendRequest(true, null)));

        Assert.Equal((2, NewEnd), (answer.ExtendedCount, answer.ExpiresAt));
        Assert.Equal(
            new HashSet<NotExtendedDto> { new(reserved.Id, "HAS_ORDER"), new(inReview.Id, "IN_REVIEW") },
            answer.Skipped.ToHashSet());
        Assert.All([await ReadListingAsync(soon.Id), await ReadListingAsync(hidden.Id)],
            l => Assert.Equal((NewEnd, null), (l.ExpiresAt, l.ExpiryNoticeSentAt)));
        Assert.Equal(Now.AddDays(25), (await ReadListingAsync(others.Id)).ExpiresAt);
        Assert.Equal(Now, (await ReadListingAsync(overdue.Id)).ExpiresAt);

        // Sent again: the same end.
        Assert.Equal((2, NewEnd), Count(Value(await ExtendAsync(services, new ExtendRequest(true, null)))));
    }

    [Fact]
    public async Task Chosen_Listings_Say_Why_They_Were_Skipped()
    {
        await MakeBuyerASellerAsync();
        var chosen = await OnSaleAsync("101");
        var notChosen = await OnSaleAsync("102");
        var (reserved, _) = await SaveReservedAsync(asset: "103");
        var overdue = await OnSaleAsync("105", change: l => l.ExpiresAt = Now);
        var closed = await SaveClosedAsync(MarketplaceListingCloseReason.SELLER_REMOVED, "106");
        var others = await OnSaleAsync("107", sellerId: Buyer.Id);
        var unknown = Guid.NewGuid();
        await using var services = Panel();

        var answer = Value(await ExtendAsync(services, new ExtendRequest(
            null, [chosen.Id, reserved.Id, overdue.Id, closed.Id, others.Id, unknown, chosen.Id])));

        Assert.Equal(1, answer.ExtendedCount);
        Assert.Equal(
            new HashSet<NotExtendedDto>
            {
                new(reserved.Id, "HAS_ORDER"), new(overdue.Id, "LISTING_CLOSED"), new(closed.Id, "LISTING_CLOSED"),
                new(others.Id, "NOT_FOUND"), new(unknown, "NOT_FOUND"),
            },
            answer.Skipped.ToHashSet());
        Assert.Equal(Now.AddDays(25), (await ReadListingAsync(notChosen.Id)).ExpiresAt);

        Assert.Equal((0, null), Count(Value(await ExtendAsync(services, new ExtendRequest(false, [unknown])))));
    }

    /// <summary>More than one part, each in its own transaction, with one end for all.</summary>
    [Fact]
    public async Task More_Than_A_Hundred_Are_Extended_Together()
    {
        await ChangeAsync(db =>
        {
            for (var i = 0; i < 103; i++) db.Add(Listing($"{5000 + i}"));
            return Task.CompletedTask;
        });
        await using var services = Panel();

        Assert.Equal((103, NewEnd), Count(Value(await ExtendAsync(services, new ExtendRequest(true, null)))));
        Assert.All(await ListingsAsync(), l => Assert.Equal(NewEnd, l.ExpiresAt));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(null, 0)]
    [InlineData(null, 101)]
    [InlineData(false, null)]
    [InlineData(null, null)]
    public async Task One_Of_The_Two_Is_Asked_For(bool? all, int? ids)
    {
        await using var services = Panel();

        var answer = await ExtendAsync(services, new ExtendRequest(
            all, ids is { } n ? Enumerable.Range(0, n).Select(_ => Guid.NewGuid()).ToList() : null));

        Assert.Equal("VALIDATION_ERROR", answer.Refusal?.Code);
    }

    private static (int, DateTime?) Count(ExtendedDto answer) => (answer.ExtendedCount, answer.ExpiresAt);

    // ---------------- taking down ----------------

    [Fact]
    public async Task A_Listing_Is_Taken_Down_Once_And_The_Second_Request_Hears_The_First_Reason()
    {
        var (onSale, inReview) = (await OnSaleAsync("101"), await InReviewAsync("102"));
        var sold = await SaveClosedAsync(MarketplaceListingCloseReason.SOLD, "103");
        await using var services = Panel();
        // Also while the marketplace is closed: the seller takes the item back (07 §13.1).
        await SetAsync("marketplace.enabled", "false");

        foreach (var id in new[] { onSale.Id, inReview.Id, onSale.Id })
            Assert.Equal(new RemovedListingDto("CLOSED", "SELLER_REMOVED"), Value(await RemoveAsync(services, id)));
        Assert.Equal(new RemovedListingDto("CLOSED", "SOLD"), Value(await RemoveAsync(services, sold.Id)));

        Assert.Equal(MarketplaceReviewStatus.WITHDRAWN,
            (await ReadAsync<MarketplaceReview>(r => r.ListingId == inReview.Id)).Status);
    }

    [Fact]
    public async Task A_Listing_With_An_Order_Stays_And_Names_The_Order()
    {
        var (listing, order) = await SaveReservedAsync();
        await using var services = Panel();

        var refusal = (await RemoveAsync(services, listing.Id)).Refusal!;

        Assert.Equal("LISTING_HAS_ORDER", refusal.Code);
        Assert.Contains(order.Id.ToString(), refusal.Details!.ToString(), StringComparison.Ordinal);
        Assert.Equal(MarketplaceListingStatus.RESERVED, (await ReadListingAsync(listing.Id)).Status);
    }

    [Fact]
    public async Task Somebody_Elses_Listing_Is_As_Unknown_As_None()
    {
        await MakeBuyerASellerAsync();
        var others = await OnSaleAsync("107", sellerId: Buyer.Id);
        await using var services = Panel();

        foreach (var id in new Guid?[] { others.Id, Guid.NewGuid(), null })
            Assert.Equal("LISTING_NOT_FOUND", (await RemoveAsync(services, id)).Refusal?.Code);
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(others.Id)).Status);
    }
}
