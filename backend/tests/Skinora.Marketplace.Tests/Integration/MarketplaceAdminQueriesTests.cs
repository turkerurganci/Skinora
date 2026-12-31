using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Administration;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T192 (6) — AD53, AD54 and AD58 (07 §13.8).</summary>
public class MarketplaceAdminQueriesTests : AdministrationTestBase
{
    private const string Second = "27348562892";
    private static readonly MarketPaging FirstPage = MarketPaging.Parse(null, null);

    private async Task<T> QueryAsync<T>(Func<IMarketplaceAdminQueries, Task<T>> ask)
    {
        await using var services = Administration();
        return await AskAsync(services, ask);
    }

    private async Task<List<AdminListingDto>> FindAsync(string? q = null, string? status = null, string? network = null) =>
        (await QueryAsync(x => x.ListListingsAsync(
            new AdminListingsRequest { Q = q, Status = status, Network = network }, default)))!.Items.ToList();

    /// <summary>Rows are stamped with the real clock; the tests' day is another.</summary>
    private Task OpenedAsync(Guid reviewId, DateTime at) => ChangeAsync(db => db.Set<MarketplaceReview>()
        .Where(r => r.Id == reviewId).ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, at)));

    private async Task<MarketplaceListing> SaveOnSaleAsync(string asset = Asset, Action<MarketplaceListing>? change = null)
    {
        await ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE);
        var listing = Listing(asset);
        listing.Networks.Add(new MarketplaceListingNetwork { ListingId = listing.Id, Network = BlockchainNetwork.ETHEREUM });
        change?.Invoke(listing);
        return await SaveAsync(listing);
    }

    // ---------------- AD53 ----------------

    [Fact]
    public async Task A_Waiting_Listing_Review_Shows_What_The_Admin_Decides_On()
    {
        var removed = await SaveClosedAsync(MarketplaceListingCloseReason.ADMIN_REMOVED, change: l =>
            (l.ItemTraceKey, l.ClosedByAdminId, l.CloseNote) = ("trace", Admin.Id, "Stolen item report."));
        await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED, change: l => l.ItemTraceKey = "trace");
        await SaveClosedAsync(MarketplaceListingCloseReason.ADMIN_REMOVED, Second); // another item
        var (listing, review) = await SaveInReviewAsync(change: r =>
            r.Reasons = MarketplaceReviewReason.PRICE_ABOVE | MarketplaceReviewReason.PREVIOUSLY_REMOVED);
        await OpenedAsync(review.Id, Now.AddMinutes(-90));

        var page = await QueryAsync(x => x.ListListingReviewsAsync(null, FirstPage, default));

        var row = Assert.Single(page!.Items);
        Assert.Equal((1, review.Id, listing.Id, "IN_REVIEW", Redline),
            (page.TotalCount, row.ReviewId, row.Listing.ListingId, row.Listing.Status, row.Listing.ItemName));
        Assert.Equal((Seller.Id, "76561198000001841", "seller-1841"), (row.Seller.UserId, row.Seller.SteamId, row.Seller.DisplayName));
        Assert.Equal(("50.00", "20.00", 1.5m, 5400L), (row.Price, row.SteamPrice, row.DeviationRatio, row.WaitingSeconds));
        Assert.Equal(["PRICE_ABOVE", "PREVIOUSLY_REMOVED"], row.Reasons);
        Assert.Equal(
            new AdminPreviousRemovalDto(removed.Id, "Stolen item report.", Now.AddHours(-1), Admin.Id, "admin-1921"),
            Assert.Single(row.PreviousRemovals));
    }

    [Fact]
    public async Task Each_Item_Of_A_Seller_Shows_Only_Its_Own_Removals()
    {
        var ids = new List<(Guid Listing, Guid Removed)>();
        foreach (var (asset, trace) in new[] { (Asset, "trace-1"), (Second, "trace-2") })
        {
            var removed = await SaveClosedAsync(MarketplaceListingCloseReason.ADMIN_REMOVED, asset, l => l.ItemTraceKey = trace);
            var (listing, _) = await SaveInReviewAsync(asset);
            await ChangeAsync(db => db.Set<MarketplaceListing>().Where(l => l.Id == listing.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.ItemTraceKey, trace)));
            ids.Add((listing.Id, removed.Id));
        }

        var page = await QueryAsync(x => x.ListListingReviewsAsync(null, FirstPage, default));

        Assert.Equal(
            ids.Order(),
            page!.Items.Select(r => (r.Listing.ListingId, Assert.Single(r.PreviousRemovals).ListingId)).Order());
    }

    [Fact]
    public async Task The_Longest_Waiting_Comes_First_And_The_State_Is_A_Filter()
    {
        var (_, late) = await SaveInReviewAsync(change: r => r.SteamPriceAtOpen = null);
        var (_, early) = await SaveInReviewAsync(Second);
        await SaveSellerReviewAsync(); // not in this list
        await OpenedAsync(late.Id, Now.AddMinutes(-1));
        await OpenedAsync(early.Id, Now.AddHours(-1));

        var page = (await QueryAsync(x => x.ListListingReviewsAsync("PENDING", FirstPage, default)))!;
        Assert.Equal([early.Id, late.Id], page.Items.Select(r => r.ReviewId));
        Assert.Equal((null, null), (page.Items[1].SteamPrice, page.Items[1].DeviationRatio));
        var second = (await QueryAsync(x => x.ListListingReviewsAsync(null, MarketPaging.Parse("2", "1"), default)))!;
        Assert.Equal((2, late.Id), (second.TotalCount, Assert.Single(second.Items).ReviewId));

        await using var services = Administration();
        await RejectAsync(services, Admin, late.Id);
        Assert.Equal(early.Id, Assert.Single((await QueryAsync(x => x.ListListingReviewsAsync(null, FirstPage, default)))!.Items).ReviewId);
        var rejected = Assert.Single((await QueryAsync(x => x.ListListingReviewsAsync("REJECTED", FirstPage, default)))!.Items);
        Assert.Equal((late.Id, Note, 60L), (rejected.ReviewId, rejected.Note, rejected.WaitingSeconds));
        foreach (var unknown in new[] { "pending", "1", "OPEN" })
        {
            Assert.Null(await QueryAsync(x => x.ListListingReviewsAsync(unknown, FirstPage, default)));
            Assert.Null(await QueryAsync(x => x.ListSellerReviewsAsync(unknown, FirstPage, default)));
        }
    }

    /// <summary>The admin took down the very listing under review: that is no removal "before" it.</summary>
    [Fact]
    public async Task A_Listings_Own_Removal_Is_Not_A_Previous_One()
    {
        var (listing, review) = await SaveInReviewAsync();
        await using var services = Administration();
        await RemoveAsync(services, Admin, listing.Id);

        var row = Assert.Single((await QueryAsync(x => x.ListListingReviewsAsync("WITHDRAWN", FirstPage, default)))!.Items);

        Assert.Equal((review.Id, 0), (row.ReviewId, row.PreviousRemovals.Count));
    }

    /// <summary>Rows of the same moment have one order: the one the pages are cut by.</summary>
    [Theory]
    [InlineData("PENDING")]
    [InlineData("REJECTED")]
    [InlineData("listings")]
    public async Task Rows_Of_The_Same_Moment_Keep_One_Order(string list)
    {
        await using var services = Administration();
        for (var i = 0; i < 8; i++)
        {
            var (_, review) = await SaveInReviewAsync($"2734860000{i}");
            if (list == "REJECTED") await RejectAsync(services, Admin, review.Id);
        }
        await ChangeAsync(async db =>
        {
            await db.Set<MarketplaceReview>().ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, Now));
            await db.Set<MarketplaceListing>().ExecuteUpdateAsync(s => s.SetProperty(l => l.CreatedAt, Now));
        });

        async Task<List<Guid>> PageAsync(string page, string size) => list == "listings"
            ? (await QueryAsync(x => x.ListListingsAsync(new AdminListingsRequest { Page = page, PageSize = size }, default)))!
                .Items.Select(r => r.ListingId).ToList()
            : (await QueryAsync(x => x.ListListingReviewsAsync(list, MarketPaging.Parse(page, size), default)))!
                .Items.Select(r => r.ReviewId).ToList();

        var together = await PageAsync("1", "20");
        var oneByOne = new List<Guid>();
        for (var page = 1; page <= 8; page++) oneByOne.AddRange(await PageAsync($"{page}", "1"));

        Assert.Equal(8, together.Distinct().Count());
        Assert.Equal(oneByOne, together);
    }

    // ---------------- AD54 ----------------

    [Fact]
    public async Task A_Seller_Review_Shows_Both_Channels_As_They_Were()
    {
        await SaveSaleAsync(TransactionChannel.P2P, Now.AddHours(-3), 700m);
        await SaveSaleAsync(TransactionChannel.P2P, Now.AddHours(-2), 100m);
        await SaveSaleAsync(TransactionChannel.MARKETPLACE, Now.AddHours(-1), 51.5m);
        await SaveSaleAsync(TransactionChannel.P2P, Now.AddHours(1), 9m); // after the review
        await SaveOnSaleAsync();
        await SaveInReviewAsync(Second);
        var review = await SaveSellerReviewAsync();
        await OpenedAsync(review.Id, Now);
        foreach (var (reason, closedAt) in new[]
                 {
                     (MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW, Now.AddSeconds(-1)),
                     (MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW, Now.AddDays(-3)), // an earlier review's
                     (MarketplaceOrderCloseReason.BUYER_WITHDREW, Now),
                 })
        {
            var listing = await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED, "27348563001");
            var order = Order(listing, MarketplaceOrderStatus.CLOSED);
            (order.CloseReason, order.ClosedAt) = (reason, closedAt);
            await SaveAsync(order);
        }

        var row = Assert.Single((await QueryAsync(x => x.ListSellerReviewsAsync(null, FirstPage, default)))!.Items);

        Assert.Equal((review.Id, Seller.SteamId), (row.ReviewId, row.Seller.SteamId));
        Assert.Equal((2, "800.00", 1, "51.50"), (row.P2pOrderCount, row.P2pAmount, row.MarketOrderCount, row.MarketAmount));
        Assert.Equal((20, "10000.00", 1, 1), (row.ThresholdCount, row.ThresholdAmount, row.HiddenListingCount, row.ClosedOrderCount));

        await using var services = Administration();
        await DecideAsync(services, Admin, review.Id, "REJECT");
        Assert.Empty((await QueryAsync(x => x.ListSellerReviewsAsync(null, FirstPage, default)))!.Items);
        var rejected = Assert.Single((await QueryAsync(x => x.ListSellerReviewsAsync("REJECTED", FirstPage, default)))!.Items);
        Assert.Equal((Note, 1, 1), (rejected.Note, rejected.HiddenListingCount, rejected.ClosedOrderCount));
    }

    // ---------------- AD58 ----------------

    [Fact]
    public async Task Listings_Are_Found_By_Item_Seller_And_Number()
    {
        var onSale = await SaveOnSaleAsync();
        var (waiting, _) = await SaveInReviewAsync(Second);
        User other = null!;
        await ChangeAsync(async db =>
        {
            other = await MarketplaceSeed.SellerAsync(db, "100%_[x]");
            var product = MarketplaceSeed.Product("AWP | Asiimov (Battle-Scarred)");
            db.AddRange(product, MarketplaceSeed.Listing(other, product, change: l =>
            {
                l.Networks.Clear();
                l.Networks.Add(new MarketplaceListingNetwork { ListingId = l.Id, Network = BlockchainNetwork.TRON });
            }));
        });

        Assert.Equal(3, (await FindAsync()).Count);
        Assert.Equal(2, (await FindAsync("redline")).Count);
        Assert.Equal(other.Id, Assert.Single(await FindAsync(" asiimov ")).Seller.UserId);
        Assert.Equal(2, (await FindAsync("seller-1841")).Count);
        Assert.Equal(2, (await FindAsync(Seller.SteamId)).Count);
        Assert.Empty(await FindAsync(Seller.SteamId[..10])); // a SteamID is written in full
        Assert.Equal(waiting.Id, Assert.Single(await FindAsync(waiting.Id.ToString())).ListingId);
        Assert.Equal(other.Id, Assert.Single(await FindAsync("0%_[x")).Seller.UserId);
        Assert.Empty(await FindAsync("0%x")); // the sign itself, not "anything"

        Assert.Equal(waiting.Id, Assert.Single(await FindAsync(status: "IN_REVIEW")).ListingId);
        Assert.Equal(["TRON"], Assert.Single(await FindAsync(network: "TRON")).Networks);
        Assert.Equal(onSale.Id, Assert.Single(await FindAsync("redline", "ACTIVE", "ETHEREUM")).ListingId);

        foreach (var broken in new[]
                 {
                     new AdminListingsRequest { Status = "active" }, new AdminListingsRequest { Status = "1" },
                     new AdminListingsRequest { Network = "BITCOIN" }, new AdminListingsRequest { Q = new string('a', 101) },
                 })
            Assert.Null(await QueryAsync(x => x.ListListingsAsync(broken, default)));
    }

    public static TheoryData<string, string?> Hiding => new()
    {
        { "nothing", null },
        { "not selling", "NOT_SELLING" },
        { "review", "SELLER_REVIEW" },
        { "ban", "SALES_BAN" },
        { "authenticator", "ACCOUNT_CONDITION" },
        { "deleted", "ACCOUNT_CONDITION" },
        { "closed marketplace", "MARKETPLACE_CLOSED" },
        { "network", "NO_SELLABLE_NETWORK" },
        { "overdue", MarketplaceAdminQueries.Expired },
        { "other sale", MarketplaceAdminQueries.ItemInOtherSale },
        { "waiting order", MarketplaceAdminQueries.ItemInOtherSale },
    };

    /// <summary>
    /// No reason here means the buyers see it, and the other way round: the answer is held
    /// against the publication rule itself.
    /// </summary>
    [Theory]
    [MemberData(nameof(Hiding))]
    public async Task Why_A_Listing_Is_Not_Seen_Agrees_With_The_Publication_Rule(string cause, string? reason)
    {
        var listing = await SaveOnSaleAsync(change: l => l.ExpiresAt = cause == "overdue" ? Now : Now.AddDays(5));
        switch (cause)
        {
            case "not selling": await ChangeAccountAsync(a => a.IsSelling = false); break;
            case "review": await SaveSellerReviewAsync(); break;
            case "ban": await ChangeAccountAsync(a => a.SalesBannedUntil = Now.AddHours(1)); break;
            case "authenticator": await ChangeSellerAsync(u => u.MobileAuthenticatorVerified = false); break;
            case "deleted":
                await ChangeAsync(db => db.Set<User>().Where(u => u.Id == Seller.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.IsDeleted, true).SetProperty(u => u.DeletedAt, Now)));
                break;
            case "closed marketplace": await SetAsync("marketplace.enabled", "false"); break;
            case "network": await SetAsync("marketplace.ethereum.enabled", "false"); break;
            case "other sale":
                await SaveAsync(MarketplaceSeed.Sale(Seller.Id, TransactionStatus.CREATED, TransactionChannel.P2P, Asset));
                break;
            case "waiting order": await SaveAsync(Order(listing)); break;
        }

        var row = Assert.Single(await FindAsync());

        Assert.Equal(reason is null ? [] : [reason], row.HiddenReasons);
        await using var services = Administration();
        await using var scope = services.CreateAsyncScope();
        var terms = await scope.ServiceProvider.GetRequiredService<IMarketplaceTermsProvider>().GetAsync(default);
        var isSeen = await scope.ServiceProvider.GetRequiredService<IListingPublication>().PublishedListings(terms).AnyAsync();
        Assert.Equal(isSeen, row.HiddenReasons.Count == 0);
    }

    [Fact]
    public async Task All_Reasons_Are_Named_And_Only_For_A_Listing_On_Sale()
    {
        await SaveOnSaleAsync();
        var (reserved, order) = await SaveReservedAsync(asset: Second);
        await ChangeAccountAsync(a => (a.IsSelling, a.SalesBannedUntil) = (false, Now.AddHours(1)));
        await using (var services = Administration()) await RemoveAsync(services, Admin, reserved.Id);

        Assert.Equal(["NOT_SELLING", "SALES_BAN"], Assert.Single(await FindAsync(status: "ACTIVE")).HiddenReasons);
        var row = Assert.Single(await FindAsync(status: "RESERVED"));
        Assert.Empty(row.HiddenReasons);
        Assert.Equal((order.Id, "ADMIN_REMOVED", null), (row.ActiveOrderId, row.PendingCloseReason, row.CloseReason));
    }
}
