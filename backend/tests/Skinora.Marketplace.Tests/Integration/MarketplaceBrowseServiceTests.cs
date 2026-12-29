using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Application.Reputation;
using Skinora.Platform.Infrastructure.Reputation;
using Skinora.Users.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T189 — filters, search, order, pages and grouping of MK1–MK4 (07 §13.4).</summary>
public class MarketplaceBrowseServiceTests : MarketplaceBrowseTestBase
{
    protected override Task SeedAsync(AppDbContext context) => MarketplaceSeed.OpenAsync(context);

    // ---------------- MK1 ----------------

    [Fact]
    public async Task Status_Tells_The_Open_Networks_And_The_Terms()
    {
        await ChangeAsync(async db =>
        {
            await MarketplaceSeed.SetAsync(db, "commission_rate", "0.02");
            await MarketplaceSeed.SetAsync(db, "min_transaction_amount", "10");
            await MarketplaceSeed.SetAsync(db, "max_transaction_amount", "2900");
        });

        var status = await ReadAsync(b => b.GetStatusAsync(default));

        Assert.Equal([new MarketNetworkDto("ETHEREUM", true)], status.Networks);
        Assert.Equal(
            (true, true, 0.02m, 30, 60, 720, 30, 7, "10.00", "2900.00"),
            (status.IsOpen, status.AcceptsNewOrders, status.CommissionRate, status.ApprovalTimeoutMinutes,
                status.PaymentTimeoutMinutes, status.DeliveryTimeoutMinutes, status.ListingLifetimeDays,
                status.SettlementDays, status.MinPrice, status.MaxPrice));
    }

    [Fact]
    public async Task Status_Accepts_No_Orders_Only_When_Every_Network_Is_Shut()
    {
        await ChangeAsync(async db =>
        {
            await MarketplaceSeed.SetAsync(db, "marketplace.tron.enabled", "true");
            await MarketplaceSeed.SetAsync(db, "marketplace.tron.order_cap", "5");
        });
        Networks.Down.Add(BlockchainNetwork.TRON);

        var oneDown = await ReadAsync(b => b.GetStatusAsync(default));
        Assert.Equal([new MarketNetworkDto("TRON", false), new MarketNetworkDto("ETHEREUM", true)], oneDown.Networks);
        Assert.True(oneDown.AcceptsNewOrders);

        await ChangeAsync(db => db.Set<MarketplaceNetworkState>()
            .Where(s => s.Network == BlockchainNetwork.ETHEREUM)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.QueueClosedAt, DateTime.UtcNow)));
        Assert.False((await ReadAsync(b => b.GetStatusAsync(default))).AcceptsNewOrders);
    }

    // ---------------- MK2 ----------------

    [Fact]
    public async Task Products_Are_Grouped_With_The_Lowest_Price_And_The_Number_Of_Sellers()
    {
        var product = MarketplaceSeed.Product();
        await ChangeAsync(async db =>
        {
            var (ali, veli) = (await MarketplaceSeed.SellerAsync(db), await MarketplaceSeed.SellerAsync(db, "Veli"));
            db.AddRange(product,
                MarketplaceSeed.Listing(ali, product, 60m), MarketplaceSeed.Listing(ali, product, 50.5m),
                MarketplaceSeed.Listing(veli, product, 55m));
        });

        var list = await ListAsync(new());

        Assert.Equal(
            new MarketProductCardDto(
                "ak-47-redline-field-tested", "AK-47 | Redline", "FIELD_TESTED", false, false, "Classified",
                product.IconUrl, "50.50", 2),
            Assert.Single(list.Items));
        Assert.Equal((1, 1, 20), (list.TotalCount, list.Page, list.PageSize));
        Assert.Equal(new Dictionary<string, int> { ["FIELD_TESTED"] = 1 }, list.ExteriorCounts);
        Assert.Equal("products", Assert.Single(Observer.Seen).Endpoint);
    }

    [Fact]
    public async Task Each_Filter_Keeps_Only_What_Matches_It()
    {
        await SeedFilterDataAsync();

        async Task Check(string expected, ProductListRequest request) =>
            Assert.Equal((request, expected), (request, string.Join(" ", (await ListAsync(request)).Items.Select(i => i.ItemSlug).Order())));

        await Check("awp ex karambit redline-ft redline-mw", new());
        await Check("awp", new() { Category = "SNIPER_RIFLE" });
        await Check("karambit", new() { Weapon = "Karambit" });
        await Check("redline-mw", new() { Exterior = "MINIMAL_WEAR" });
        await Check("awp redline-mw", new() { Exterior = "MINIMAL_WEAR,FACTORY_NEW" });
        await Check("awp redline-mw", new() { WearMax = "0.1" });
        await Check("redline-ft", new() { WearMin = "0.2", WearMax = "0.3" });
        await Check("karambit", new() { PriceMin = "500" });
        await Check("ex redline-ft", new() { PriceMax = "20" });
        await Check("awp", new() { StatTrak = "true" });
        await Check("ex", new() { Souvenir = "true" });
        await Check("awp ex karambit redline-ft redline-mw", new() { StatTrak = "false", Souvenir = "false" });
        await Check("awp ex karambit redline-ft redline-mw", new() { Network = "ETHEREUM" });
        await Check("", new() { Network = "TRON" });
        // Sellers without the measure are left out.
        await Check("karambit", new() { MinReputation = "4.9" });
        await Check("karambit", new() { MinReputation = "4.8123456789" });
        await Check("karambit", new() { MinReputation = "0" });
        await Check("", new() { MinReputation = "4.91" });
        await Check("", new() { MinReputation = "5" });
        // More digits than the columns have, and the ends of the allowed ranges.
        await Check("awp ex karambit redline-ft redline-mw", new()
        {
            PriceMin = "0.12345678901234",
            PriceMax = "1000000000",
            WearMin = "0.00000000000001",
            WearMax = "1",
        });
        await Check("karambit", new() { MaxApprovalMinutes = "9" });
        await Check("", new() { MaxApprovalMinutes = "8" });
    }

    [Fact]
    public async Task Search_Looks_For_Every_Word_In_The_Item_Name_Only()
    {
        await SeedFilterDataAsync();

        async Task Check(string expected, string q) =>
            Assert.Equal((q, expected), (q, string.Join(" ", (await ListAsync(new() { Q = q })).Items.Select(i => i.ItemSlug).Order())));

        await Check("redline-ft redline-mw", "redline");
        await Check("redline-ft redline-mw", "AK-47 | Redline");
        await Check("redline-mw", "redline minimal");
        await Check("awp", "stattrak");
        await Check("", "Veli");               // a seller's name
        // Wildcards are ordinary characters.
        await Check("", "%%");
        await Check("", "__");
        await Check("", "re_line");
        await Check("", "[a-z]");
        await Check("ex", "100%");
        await Check("", "' OR 1=1 --");
    }

    /// <summary>All filters must hold for the same offer, not for the product as a whole.</summary>
    [Fact]
    public async Task A_Product_Needs_One_Offer_That_Passes_All_Filters()
    {
        await ChangeAsync(async db =>
        {
            var product = MarketplaceSeed.Product();
            var seller = await MarketplaceSeed.SellerAsync(db);
            db.AddRange(product,
                MarketplaceSeed.Listing(seller, product, 20m, l => l.WearValue = 0.3m),
                MarketplaceSeed.Listing(seller, product, 80m, l => l.WearValue = 0.16m));
        });

        Assert.Empty((await ListAsync(new() { PriceMax = "30", WearMax = "0.2" })).Items);
        Assert.Equal("80.00", Assert.Single((await ListAsync(new() { WearMax = "0.2" })).Items).LowestPrice);
    }

    [Fact]
    public async Task Exterior_Counts_Ignore_The_Exterior_Filter_And_Keep_The_Others()
    {
        await SeedFilterDataAsync();

        var list = await ListAsync(new() { Q = "redline", Exterior = "MINIMAL_WEAR" });

        Assert.Equal(1, list.TotalCount);
        Assert.Equal(
            new Dictionary<string, int> { ["MINIMAL_WEAR"] = 1, ["FIELD_TESTED"] = 1 }, list.ExteriorCounts);
        // An item without an exterior is counted in the total, not in the classes.
        var all = await ListAsync(new());
        Assert.Equal((5, 4), (all.TotalCount, all.ExteriorCounts.Values.Sum()));
    }

    [Fact]
    public async Task Order_And_Pages()
    {
        await SeedFilterDataAsync();

        async Task Check(string expected, string? sortBy, string? sortOrder, string? page = null, string? pageSize = null)
        {
            var list = await ListAsync(new() { SortBy = sortBy, SortOrder = sortOrder, Page = page, PageSize = pageSize });
            Assert.Equal(expected, string.Join(" ", list.Items.Select(i => i.ItemSlug)));
            Assert.Equal(5, list.TotalCount);
        }

        const string byPrice = "redline-ft ex redline-mw awp karambit";
        await Check(byPrice, null, null);
        await Check(byPrice, "price", "asc");
        await Check("karambit awp redline-mw ex redline-ft", "price", "desc");
        await Check("ex karambit awp redline-mw redline-ft", "publishedAt", "desc");
        // Unknown order = the default one (07 §2.7).
        await Check(byPrice, "SellerId; DROP TABLE", "sideways");
        await Check("redline-ft ex", null, null, "1", "2");
        await Check("redline-mw awp", null, null, "2", "2");
        await Check("karambit", null, null, "3", "2");
        await Check("", null, null, "4", "2");
        await Check("", null, null, "999999999999", "100");
        await Check(byPrice, null, null, "-3", "0x");
    }

    // ---------------- MK3 ----------------

    [Fact]
    public async Task Offers_Are_Ordered_By_Price_Then_Shown_Score_Then_Age()
    {
        var product = MarketplaceSeed.Product();
        await ChangeAsync(async db =>
        {
            db.Add(product);
            // 0.998 and 0.981 both show 4.9: equal on the screen, so the older listing is first.
            await AddOfferAsync(db, product, "score49-new", 50m, rate: 0.998m, daysOld: 1);
            await AddOfferAsync(db, product, "score49-old", 50m, rate: 0.981m, daysOld: 5);
            await AddOfferAsync(db, product, "score50", 50m, rate: 1m, daysOld: 1);
            await AddOfferAsync(db, product, "noscore-old", 50m, rate: null, daysOld: 20);
            await AddOfferAsync(db, product, "cheap", 49m, rate: null, daysOld: 1);
        });

        var page = (await ReadAsync(b => b.GetProductAsync(product.Slug, new(OfferSort.Price, Paging()), null, default)))!;

        Assert.Equal(
            ["cheap", "score50", "score49-old", "score49-new", "noscore-old"],
            page.Offers.Items.Select(o => o.Seller.DisplayName!));
        Assert.Equal([null, 5.0m, 4.9m, 4.9m, null], page.Offers.Items.Select(o => o.Seller.ReputationScore));
        Assert.Equal([true, false, false, false, false], page.Offers.Items.Select(o => o.IsCheapest));
        Assert.Equal(("cheap", "49.00"), (page.CheapestOffer!.Seller.DisplayName, page.CheapestOffer.Price));
    }

    [Fact]
    public async Task Other_Orders_Keep_The_Cheapest_Mark_On_The_Default_Orders_First_Offer()
    {
        var product = MarketplaceSeed.Product();
        await ChangeAsync(async db =>
        {
            db.Add(product);
            await AddOfferAsync(db, product, "aa", 10m, wear: 0.36m);
            await AddOfferAsync(db, product, "bb", 12m, wear: 0.16m, approvalSeconds: 600);
            await AddOfferAsync(db, product, "cc", 11m, wear: 0.26m, approvalSeconds: 60);
            await AddOfferAsync(db, product, "dd", 13m, wear: 0.26m, approvalSeconds: 5, approvalSamples: 2);
        });

        async Task Check(string expected, OfferSort sort, MarketPaging? paging = null, bool cheapestOnPage = true)
        {
            var page = (await ReadAsync(b => b.GetProductAsync(product.Slug, new(sort, paging ?? Paging()), null, default)))!;
            Assert.Equal(expected, string.Join(" ", page.Offers.Items.Select(o => o.Seller.DisplayName)));
            Assert.Equal("aa", page.CheapestOffer!.Seller.DisplayName);
            Assert.Equal(cheapestOnPage ? ["aa"] : [], page.Offers.Items.Where(o => o.IsCheapest).Select(o => o.Seller.DisplayName!));
            Assert.Equal((4, 4, 0.16m, 0.36m), (page.Offers.TotalCount, page.Product.SellerCount, page.Product.WearMin, page.Product.WearMax));
        }

        await Check("bb cc dd aa", OfferSort.Wear);
        await Check("cc bb aa dd", OfferSort.ApprovalTime);
        await Check("bb dd", OfferSort.Price, new(2, 2), cheapestOnPage: false);
        await Check("", OfferSort.Price, new(3, 2), cheapestOnPage: false);
    }

    [Fact]
    public async Task The_Cheapest_Offer_Is_Priced_On_The_Network_With_The_Lowest_Total()
    {
        var product = MarketplaceSeed.Product();
        Guid sellerId = default;
        await ChangeAsync(async db =>
        {
            await MarketplaceSeed.SetAsync(db, "marketplace.tron.enabled", "true");
            await MarketplaceSeed.SetAsync(db, "marketplace.tron.order_cap", "5");
            await MarketplaceSeed.SetAsync(db, "commission_rate", "0.02");
            var seller = await MarketplaceSeed.SellerAsync(db);
            sellerId = seller.Id;
            db.AddRange(product, MarketplaceSeed.Address(seller.Id, BlockchainNetwork.TRON, MarketplaceSeed.TronAddress),
                MarketplaceSeed.Listing(seller, product, 50m, l => l.Networks.Add(
                    new MarketplaceListingNetwork { ListingId = l.Id, Network = BlockchainNetwork.TRON })));
        });

        var both = (await ReadAsync(b => b.GetProductAsync(product.Slug, new(OfferSort.Price, Paging()), sellerId, default)))!;
        Assert.Equal(
            ("ETHEREUM", "1.00", "0.00", "51.00"),
            (both.CheapestOffer!.Network, both.CheapestOffer.CommissionAmount, both.CheapestOffer.NetworkFeeAmount, both.CheapestOffer.TotalAmount));
        Assert.Equal(["TRON", "ETHEREUM"], both.Offers.Items.Single().SellableNetworks);
        Assert.True(both.Offers.Items.Single().IsOwn);

        await ChangeAsync(db => MarketplaceSeed.SetAsync(db, "marketplace.ethereum.enabled", "false"));
        var tron = (await ReadAsync(b => b.GetProductAsync(product.Slug, new(OfferSort.Price, Paging()), null, default)))!;
        Assert.Equal(
            ("TRON", "3.25", "54.25"),
            (tron.CheapestOffer!.Network, tron.CheapestOffer.NetworkFeeAmount, tron.CheapestOffer.TotalAmount));
        Assert.False(tron.Offers.Items.Single().IsOwn);
    }

    [Fact]
    public async Task A_Product_Without_Offers_Still_Answers_And_An_Unknown_One_Does_Not()
    {
        var product = MarketplaceSeed.Product();
        await ChangeAsync(db => Task.FromResult(db.Add(product)));

        var page = (await ReadAsync(b => b.GetProductAsync(product.Slug, new(OfferSort.Price, Paging()), null, default)))!;
        Assert.Equal((0, 0), (page.Product.SellerCount, page.Offers.TotalCount));
        Assert.Null(page.CheapestOffer);
        Assert.Null(page.Product.WearMin);

        foreach (var slug in new[] { "nothing-like-it", "%", new string('a', 5000) })
            Assert.Null(await ReadAsync(b => b.GetProductAsync(slug, new(OfferSort.Price, Paging()), null, default)));
    }

    [Theory]
    [InlineData("""[{"name":"Titan | Katowice 2014","wear":0.12},{"name":"Crown (Foil)","wear":null}]""", 2)]
    [InlineData("not json", 0)]
    [InlineData(null, 0)]
    public async Task Stickers_Are_Shown_And_An_Unreadable_List_Is_Empty(string? stored, int expected)
    {
        var product = MarketplaceSeed.Product();
        await ChangeAsync(async db => db.AddRange(
            product, MarketplaceSeed.Listing(await MarketplaceSeed.SellerAsync(db), product, 50m, l => l.Stickers = stored)));

        var page = (await ReadAsync(b => b.GetProductAsync(product.Slug, new(OfferSort.Price, Paging()), null, default)))!;

        Assert.Equal(expected, page.Offers.Items.Single().Stickers.Count);
    }

    // ---------------- MK4 ----------------

    [Fact]
    public async Task The_Seller_Page_Shows_The_Measures_Labels_And_Listings()
    {
        var product = MarketplaceSeed.Product();
        MarketplaceAccount account = null!;
        await ChangeAsync(async db =>
        {
            var seller = await MarketplaceSeed.SellerAsync(db, "Ali skinsite.com",
                u =>
                {
                    u.CompletedTransactionCount = 40;
                    u.SuccessfulTransactionRate = 0.98m;
                    u.CreatedAt = new DateTime(2025, 3, 17, 5, 0, 0, DateTimeKind.Utc);
                },
                a =>
                {
                    account = a;
                    (a.CompletedSaleCount, a.ApprovalSampleCount, a.AverageApprovalSeconds) = (24, 3, 540);
                    (a.DeliverySampleCount, a.DeliveryRate) = (2, 0.98m);
                });
            db.AddRange(product, MarketplaceSeed.Listing(seller, product, 60m), MarketplaceSeed.Listing(seller, product, 50m));
        });

        var page = (await ReadAsync(b => b.GetSellerAsync(account.PublicId, new(1, 1), account.UserId, default)))!;

        // Two delivery samples are too few to show a rate.
        Assert.Equal(new SellerSummaryDto(account.PublicId, "Ali", "A", 4.9m, 24, 540, null), page.Seller);
        Assert.Equal("2025-03", page.MemberSince);
        Assert.Equal(["STEAM_SIGN_IN", "MOBILE_AUTHENTICATOR", "SELLING_NOW"], page.Labels);
        Assert.True(page.IsOwn);
        Assert.Equal((2, "50.00", "AK-47 | Redline"), (page.Listings.TotalCount, page.Listings.Items.Single().Price, page.Listings.Items.Single().Name));
    }

    /// <summary>07 §13.4 — why nothing is on sale is never told, and neither is that something hides it.</summary>
    [Fact]
    public async Task Every_Block_Gives_The_Same_Seller_Page()
    {
        var product = MarketplaceSeed.Product();
        var ids = new List<Guid>();
        await ChangeAsync(async db =>
        {
            db.Add(product);
            foreach (var (user, account) in new (Action<User>?, Action<MarketplaceAccount>?)[]
            {
                (null, a => a.IsSelling = false),
                (null, a => a.SalesBannedUntil = DateTime.UtcNow.AddDays(1)),
                (null, a => a.NoResponseSince = DateTime.UtcNow),
                (null, a => a.TradeEligibility = TradeEligibilitySnapshot.NOT_ELIGIBLE),
                (u => u.IsSuspended = true, null),
            })
            {
                var seller = await MarketplaceSeed.SellerAsync(db, "Ali", user, account);
                db.Add(MarketplaceSeed.Listing(seller, product));
                ids.Add((await db.Set<MarketplaceAccount>().SingleAsync(a => a.UserId == seller.Id)).PublicId);
            }

            var reviewed = await MarketplaceSeed.SellerAsync(db);
            var review = MarketplaceSeed.SellerReview(reviewed.Id);
            db.AddRange(MarketplaceSeed.Listing(reviewed, product), review);
            await db.SaveChangesAsync();
            var underReview = await db.Set<MarketplaceAccount>().SingleAsync(a => a.UserId == reviewed.Id);
            underReview.ActiveSellerReviewId = review.Id;
            ids.Add(underReview.PublicId);
        });

        var pages = new List<MarketSellerPageDto>();
        foreach (var id in ids)
            pages.Add((await ReadAsync(b => b.GetSellerAsync(id, Paging(), null, default)))!);

        Assert.Equal(6, pages.Count);
        Assert.All(pages, p => Assert.Equal(0, p.Listings.TotalCount));
        Assert.All(pages, p => Assert.Equal(["STEAM_SIGN_IN", "MOBILE_AUTHENTICATOR"], p.Labels));
        Assert.Single(pages.Select(p => p.Seller with { SellerId = default }).Distinct());
    }

    [Fact]
    public async Task Deleted_Closed_Unknown_And_Never_Selling_Accounts_Are_Not_Found()
    {
        var product = MarketplaceSeed.Product();
        var ids = new List<Guid> { Guid.NewGuid() };
        await ChangeAsync(async db =>
        {
            db.Add(product);
            foreach (var (change, sells) in new (Action<User>?, bool)[]
                { (u => u.IsDeleted = true, true), (u => u.IsDeactivated = true, true), (null, false) })
            {
                var seller = await MarketplaceSeed.SellerAsync(db, "Ali", change);
                if (sells) db.Add(MarketplaceSeed.Listing(seller, product));
                ids.Add((await db.Set<MarketplaceAccount>().SingleAsync(a => a.UserId == seller.Id)).PublicId);
                ids.Add(seller.Id);
            }
        });

        foreach (var id in ids)
            Assert.Null(await ReadAsync(b => b.GetSellerAsync(id, Paging(), null, default)));
    }

    /// <summary>02 §24.3 — sales of both channels, not purchases.</summary>
    [Fact]
    public async Task Completed_Sales_Of_Both_Channels_Are_Shown_And_Purchases_Are_Not()
    {
        var product = MarketplaceSeed.Product();
        User seller = null!;
        await ChangeAsync(async db =>
        {
            seller = await MarketplaceSeed.SellerAsync(db);
            var other = await MarketplaceSeed.SellerAsync(db, "Other");
            db.AddRange(product, MarketplaceSeed.Listing(seller, product),
                MarketplaceSeed.Sale(seller.Id, TransactionStatus.COMPLETED, TransactionChannel.P2P),
                MarketplaceSeed.Sale(seller.Id, TransactionStatus.COMPLETED, TransactionChannel.MARKETPLACE),
                MarketplaceSeed.Sale(seller.Id, TransactionStatus.COMPLETED, TransactionChannel.MARKETPLACE),
                MarketplaceSeed.Sale(seller.Id, TransactionStatus.REFUNDED, TransactionChannel.MARKETPLACE),
                MarketplaceSeed.Sale(other.Id, TransactionStatus.COMPLETED, TransactionChannel.MARKETPLACE, buyerId: seller.Id));
        });
        // The count is written when the row is opened; T197 keeps it up to date.
        await ChangeAsync(db => db.Set<MarketplaceAccount>().Where(a => a.UserId == seller.Id).ExecuteDeleteAsync());
        await using var services = new ServiceCollection().AddMarketplaceModule()
            .AddDbContext<AppDbContext>(o => o.UseSqlServer(ConnectionString)).BuildServiceProvider();
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IMarketplaceAccounts>().EnsureAsync(seller.Id, default);
        await ChangeAsync(db => db.Set<MarketplaceAccount>().Where(a => a.UserId == seller.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.TradeEligibility, TradeEligibilitySnapshot.ELIGIBLE)));

        var page = (await ReadAsync(b => b.GetProductAsync(product.Slug, new(OfferSort.Price, Paging()), null, default)))!;

        Assert.Equal(3, page.Offers.Items.Single().Seller.CompletedSaleCount);
    }

    /// <summary>The list sorts by a SQL copy of the score; it must equal the one every other screen shows.</summary>
    [Fact]
    public async Task The_Score_In_The_List_Is_The_Calculators_Score()
    {
        var product = MarketplaceSeed.Product();
        var expected = new Dictionary<Guid, decimal?>();
        await using (var db = CreateContext())
        {
            db.Add(product);
            var thresholds = await new ReputationThresholdsProvider(db).GetAsync(default);
            var calculator = new ReputationScoreCalculator(new ReputationThresholdsProvider(db));
            foreach (var rate in new decimal?[] { null, 0m, 0.0199m, 0.5m, 0.9799m, 0.98m, 0.9999m, 1m })
                foreach (var count in new[] { thresholds.MinCompletedTransactions - 1, thresholds.MinCompletedTransactions })
                    foreach (var age in new[] { thresholds.MinAccountAgeDays - 0.01, thresholds.MinAccountAgeDays + 0.01 })
                    {
                        var seller = await MarketplaceSeed.SellerAsync(db, "Ali", u =>
                        {
                            (u.SuccessfulTransactionRate, u.CompletedTransactionCount) = (rate, count);
                            u.CreatedAt = DateTime.UtcNow.AddDays(-age);
                        });
                        db.Add(MarketplaceSeed.Listing(seller, product));
                        expected[(await db.Set<MarketplaceAccount>().SingleAsync(a => a.UserId == seller.Id)).PublicId] =
                            await calculator.ComputeAsync(count, rate, seller.CreatedAt, DateTime.UtcNow, default);
                    }
            await db.SaveChangesAsync();
        }

        var page = (await ReadAsync(b => b.GetProductAsync(product.Slug, new(OfferSort.Price, new(1, 100)), null, default)))!;

        Assert.Equal(expected, page.Offers.Items.ToDictionary(o => o.Seller.SellerId, o => o.Seller.ReputationScore));
        Assert.Contains(expected.Values, s => s == 4.8m);
    }

    // ---------------- helpers ----------------

    private static MarketPaging Paging() => new(1, 20);

    private Task<MarketProductListDto> ListAsync(ProductListRequest request)
    {
        Assert.True(ProductListQuery.TryParse(request, out var query, out var error), error);
        return ReadAsync(b => b.ListProductsAsync(query, default));
    }

    private static async Task AddOfferAsync(
        AppDbContext db, MarketplaceProduct product, string name, decimal price, decimal? rate = null, int daysOld = 1,
        decimal wear = 0.2m, int? approvalSeconds = null, int approvalSamples = 5)
    {
        var seller = await MarketplaceSeed.SellerAsync(db, name,
            u => (u.CompletedTransactionCount, u.SuccessfulTransactionRate) = (50, rate),
            a => (a.ApprovalSampleCount, a.AverageApprovalSeconds) = (approvalSeconds is null ? 0 : approvalSamples, approvalSeconds));
        db.Add(MarketplaceSeed.Listing(seller, product, price, l =>
            (l.WearValue, l.PublishedAt) = (wear, DateTime.UtcNow.Date.AddDays(-daysOld))));
    }

    private Task SeedFilterDataAsync() => ChangeAsync(async db =>
    {
        // Good values, but from too few deals to count.
        var veli = await MarketplaceSeed.SellerAsync(db, "Veli",
            u => (u.CompletedTransactionCount, u.SuccessfulTransactionRate) = (1, 1m),
            a => (a.ApprovalSampleCount, a.AverageApprovalSeconds) = (2, 60));
        var good = await MarketplaceSeed.SellerAsync(db, "Good",
            u => (u.CompletedTransactionCount, u.SuccessfulTransactionRate) = (50, 0.98m),
            a => (a.ApprovalSampleCount, a.AverageApprovalSeconds) = (3, 540));

        void Add(User seller, string slug, string name, decimal price, decimal wear, int daysOld, Action<MarketplaceProduct> change)
        {
            var product = MarketplaceSeed.Product(name, p => { p.Slug = slug; change(p); });
            db.AddRange(product, MarketplaceSeed.Listing(seller, product, price, l =>
                (l.WearValue, l.PublishedAt) = (wear, DateTime.UtcNow.AddDays(-daysOld))));
        }

        Add(veli, "redline-ft", "AK-47 | Redline (Field-Tested)", 10m, 0.22m, 9, _ => { });
        Add(veli, "redline-mw", "AK-47 | Redline (Minimal Wear)", 30m, 0.09m, 8, p => p.Exterior = MarketplaceItemExterior.MINIMAL_WEAR);
        Add(veli, "awp", "StatTrak™ AWP | Asiimov (Factory New)", 100m, 0.01m, 7, p =>
            (p.Category, p.Weapon, p.Exterior, p.IsStatTrak) =
                (MarketplaceProductCategory.SNIPER_RIFLE, "AWP", MarketplaceItemExterior.FACTORY_NEW, true));
        Add(good, "karambit", "★ Karambit", 900m, 0.5m, 6, p =>
            (p.Category, p.Weapon, p.Exterior) = (MarketplaceProductCategory.KNIFE, "Karambit", null));
        Add(veli, "ex", "Souvenir P250 | 100% Sand (Battle-Scarred)", 20m, 0.7m, 5, p =>
            (p.Category, p.Weapon, p.Exterior, p.IsSouvenir) =
                (MarketplaceProductCategory.PISTOL, "P250", MarketplaceItemExterior.BATTLE_SCARRED, true));
    });
}
