using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Shared.Steam;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;
using static Skinora.Shared.Enums.MarketplaceListingCloseReason;
using static Skinora.Shared.Enums.MarketplaceListingStatus;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T190 (2–7) — MK8 and MK12 over a real SQL Server (07 §13.5, 02 §24.2, §24.6).</summary>
public class ListingPublisherTests : SellingTestBase
{
    private const string Second = "27348562892";
    private const string Third = "27348562893";
    private const MarketplaceReviewReason None = 0;

    private static (string Outcome, string? Reason) Result(PublishRowDto row) => (row.Outcome, row.Reason);

    private static (string Outcome, string? Reason) Result(ReopenRowDto row) => (row.Outcome, row.Reason);

    // ---------------- going on sale ----------------

    [Fact]
    public async Task An_Item_Goes_On_Sale_With_Everything_The_Listing_Must_Hold()
    {
        await SetSteamPriceAsync(40m);
        await using var services = Selling();

        var row = await PublishOneAsync(services);

        Assert.Equal(("PUBLISHED", null), Result(row));
        Assert.Empty(row.HiddenReasons);
        Assert.Empty(row.ReviewReasons);
        var listing = Assert.Single(await ListingsAsync());
        var item = SellableItem.Of(Item(Asset)).Listed!;
        Assert.Equal((row.ListingId, Seller.Id, Product.Id), (listing.Id, listing.SellerId, listing.ProductId));
        Assert.Equal((ACTIVE, Now, Now.AddDays(30)), (listing.Status, listing.PublishedAt, listing.ExpiresAt));
        Assert.Equal((50m, 50m), (listing.Price, listing.PriceCheckedPrice));
        Assert.Equal(
            (Asset, "310776001", "302028390", item.Certificate, item.TraceKey),
            (listing.ItemAssetId, listing.ItemClassId, listing.ItemInstanceId, listing.ItemCertificate, listing.ItemTraceKey));
        Assert.Equal((item.Wear, item.PaintSeed), (listing.WearValue, listing.PaintSeed));
        Assert.Equal([BlockchainNetwork.ETHEREUM], listing.Networks.Select(n => n.Network));
        await AssertVisibleAsync(services, listing.Id);
    }

    /// <summary>Criterion 6: no Steam price is no reason to wait. The check stays open for the price's arrival (T192).</summary>
    [Theory]
    [InlineData(null, 0)]
    [InlineData(1.0, 49)] // too old to use
    public async Task Without_A_Usable_Steam_Price_It_Goes_On_Sale_Unchecked(double? steamPrice, int ageHours)
    {
        await SetSteamPriceAsync((decimal?)steamPrice, TimeSpan.FromHours(ageHours));
        await using var services = Selling();

        Assert.Equal("PUBLISHED", (await PublishOneAsync(services)).Outcome);

        Assert.Null(Assert.Single(await ListingsAsync()).PriceCheckedPrice);
    }

    [Fact]
    public async Task A_Product_Nobody_Has_Sold_Gets_Its_Row()
    {
        const string name = "★ StatTrak™ Karambit | Doppler (Factory New)";
        Steam.Items = [Item(Asset, name, type: "★ Covert Knife"), Item(Second, name, type: "★ Covert Knife")];
        await using var services = Selling();

        var answer = await PublishAsync(services, (Asset, "900"), (Second, "901"));

        Assert.All(answer.Value!.Results, r => Assert.Equal("PUBLISHED", r.Outcome));
        var product = await ReadAsync<MarketplaceProduct>(p => p.MarketHashName == name);
        Assert.Equal(
            ("stattrak-karambit-doppler-factory-new", MarketplaceProductCategory.KNIFE, "Karambit", MarketplaceItemExterior.FACTORY_NEW),
            (product.Slug, product.Category, product.Weapon, product.Exterior));
        Assert.All(await ListingsAsync(), l => Assert.Equal(product.Id, l.ProductId));
    }

    /// <summary>Criterion 3: each row is its own.</summary>
    [Fact]
    public async Task Every_Item_Gets_Its_Own_Answer()
    {
        await SetAsync("marketplace.tron.enabled", "true");
        await SetAsync("marketplace.tron.order_cap", "5");
        await SetAsync("blockchain.tron.min_transaction_amount_usdt", "50");
        var listed = await SaveAsync(Listing("100"));
        await SaveAsync(Listing("98"));
        await SaveAsync(MarketplaceSeed.Sale(Seller.Id, TransactionStatus.CREATED, TransactionChannel.P2P, "101", Buyer.Id));
        await SaveAsync(MarketplaceSeed.Sale(Seller.Id, TransactionStatus.COMPLETED, TransactionChannel.P2P, "106", Buyer.Id));
        Steam.Items =
        [
            Item("100"), Item("101"), Item("102", tradeable: false), Item("103", traced: false), Item("104"), Item("105"), Item("106"),
        ];
        await using var services = Selling();

        var request = Request(
            ("99", "50"), ("100", "50"), ("101", "50"), ("102", "50"), ("103", "50"), ("104", "9.99"), ("104", "50"),
            ("105", "2900.01"), ("106", "10"), ("98", "50"));
        var answer = await PublishAsync(services, request);

        Assert.Equal(
        [
            ("99", "NOT_PUBLISHED", "ITEM_NOT_IN_INVENTORY"),
            ("100", "NOT_PUBLISHED", "ITEM_ALREADY_LISTED"),
            ("101", "NOT_PUBLISHED", "ITEM_IN_PRIVATE_SALE"),
            ("102", "NOT_PUBLISHED", "ITEM_NOT_TRADEABLE"),
            ("103", "NOT_PUBLISHED", "ITEM_NOT_TRACEABLE"),
            ("104", "NOT_PUBLISHED", "DUPLICATE_ITEM"),
            ("104", "NOT_PUBLISHED", "DUPLICATE_ITEM"),
            ("105", "NOT_PUBLISHED", "PRICE_OUT_OF_RANGE"),
            ("106", "PUBLISHED", null),
            // Still listed, but he no longer has it: the listing is not named as if all were well.
            ("98", "NOT_PUBLISHED", "ITEM_NOT_IN_INVENTORY"),
        ], answer.Value!.Results.Select(r => (r.AssetId, r.Outcome, r.Reason)));
        Assert.Equal(listed.Id, answer.Value.Results[1].ListingId);
        Assert.Equal(3, await CountAsync<MarketplaceListing>());

        // The network's own minimum: one accepted network that takes the price is enough.
        var tron = await PublishAsync(services, new PublishRequest(["TRON"], [new("104", "49.99"), new("105", "50")]));
        Assert.Equal([("NOT_PUBLISHED", "NETWORK_MIN_AMOUNT_NOT_MET"), ("PUBLISHED", null)], tron.Value!.Results.Select(Result));
        var both = await PublishAsync(services, new PublishRequest(["TRON", "ETHEREUM"], [new("104", "49.99")]));
        Assert.Equal([("PUBLISHED", null)], both.Value!.Results.Select(Result));
        Assert.Equal(2, (await ListingsAsync()).Single(l => l.ItemAssetId == "104").Networks.Count);
    }

    /// <summary>
    /// ⚠ PARA — an order that waits for the seller holds the item by itself, whatever its
    /// listing says; one that has ended does not.
    /// </summary>
    [Theory]
    [InlineData(MarketplaceOrderStatus.AWAITING_SELLER, "ITEM_IN_PRIVATE_SALE")]
    [InlineData(MarketplaceOrderStatus.CLOSED, null)]
    public async Task An_Item_In_A_Waiting_Order_Is_Taken(MarketplaceOrderStatus status, string? reason)
    {
        var closed = await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED);
        await SaveAsync(Order(closed, status));
        await using var services = Selling();

        Assert.Equal(reason, (await ReopenOneAsync(services, closed.Id)).Reason);
        await ChangeAsync(db => db.Set<MarketplaceListing>().Where(l => l.Status != MarketplaceListingStatus.CLOSED)
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Status, MarketplaceListingStatus.CLOSED)
                .SetProperty(l => l.CloseReason, MarketplaceListingCloseReason.SELLER_REMOVED)
                .SetProperty(l => l.ClosedAt, Now)));
        Assert.Equal(reason, (await PublishOneAsync(services)).Reason);
    }

    [Fact]
    public async Task The_Price_Limits_Themselves_Are_Allowed()
    {
        Steam.Items = [Item(Asset), Item(Second)];
        await using var services = Selling();

        var answer = await PublishAsync(services, (Asset, "10.00"), (Second, "2900"));

        Assert.All(answer.Value!.Results, r => Assert.Equal("PUBLISHED", r.Outcome));
    }

    // ---------------- the request ----------------

    public static TheoryData<string> BrokenPrices =>
    [
        "50.005", "50,00", "1,000", "5e1", "+50", "-50", " 50", "50 ", "50.", ".5", "050", "0x32", "NaN", "", "٥٠", "5٠", "50.00\n",
        new string('9', 13), new string('5', 100_000),
    ];

    /// <summary>Criterion 4a: one broken price stops the whole request, before Steam is asked.</summary>
    [Theory]
    [MemberData(nameof(BrokenPrices))]
    public async Task A_Price_That_Is_Not_Written_As_Documented_Is_400(string price)
    {
        Steam.Items = [Item(Asset), Item(Second)];
        await using var services = Selling();

        var answer = await PublishAsync(services, (Asset, "50.00"), (Second, price));

        Assert.Equal("VALIDATION_ERROR", answer.Refusal?.Code);
        await AssertNothingHappenedAsync();
    }

    [Fact]
    public async Task A_Request_That_Makes_No_Sense_Is_400()
    {
        await using var services = Selling();
        PublishRequest?[] requests =
        [
            null,
            new(null, [new(Asset, "50")]),
            new([], [new(Asset, "50")]),
            new(["ETHEREUM"], null),
            new(["ETHEREUM"], []),
            new(["ETHEREUM"], [null]),
            new(["ETHEREUM"], [new(null, "50")]),
            new(["ETHEREUM"], [new("", "50")]),
            new(["ETHEREUM"], [new("12a", "50")]),
            new(["ETHEREUM"], [new(new string('1', 21), "50")]),
            new(["ETHEREUM"], [new(Asset, null)]),
            new(["ETHEREUM", "ETHEREUM"], [new(Asset, "50")]),
            new(["BITCOIN"], [new(Asset, "50")]),
            new(["0"], [new(Asset, "50")]),
            new([null], [new(Asset, "50")]),
            new(["ETHEREUM"], Enumerable.Range(1, 101).Select(i => new PublishItemRequest($"{i}", "50")).ToList()),
        ];
        foreach (var request in requests)
            Assert.Equal("VALIDATION_ERROR", (await PublishAsync(services, request)).Refusal?.Code);
        await using (var scope = services.CreateAsyncScope())
        {
            var publisher = scope.ServiceProvider.GetRequiredService<IListingPublisher>();
            foreach (var request in new ReopenRequest?[]
                { null, new(null), new([]), new(Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToList()) })
                Assert.Equal("VALIDATION_ERROR", (await publisher.ReopenAsync(Seller.Id, request, default)).Refusal?.Code);
        }
        await AssertNothingHappenedAsync();
    }

    private async Task AssertNothingHappenedAsync()
    {
        Assert.Empty(Steam.Reads);
        Assert.Equal(0, TradeProbe.Asked);
        Assert.Equal(0, await CountAsync<MarketplaceListing>());
        Assert.Equal(1, await CountAsync<MarketplaceProduct>());
    }

    // ---------------- review ----------------

    /// <summary>
    /// Criterion 5: all reasons at once, no end, and the dormant rule is not named. The
    /// thresholds themselves pass (Steam 100: 40–200).
    /// </summary>
    [Theory]
    [InlineData("200.00", false, false, None, "")]
    [InlineData("200.01", false, false, MarketplaceReviewReason.PRICE_ABOVE, "PRICE")]
    [InlineData("40.00", false, false, None, "")]
    [InlineData("39.99", false, false, MarketplaceReviewReason.PRICE_BELOW, "PRICE")]
    [InlineData("150", true, false, MarketplaceReviewReason.PREVIOUSLY_REMOVED, "PREVIOUSLY_REMOVED")]
    [InlineData("150", false, true, MarketplaceReviewReason.DORMANT_ACCOUNT, "GENERAL")]
    [InlineData("149", false, true, None, "")]
    [InlineData("201", true, true, MarketplaceReviewReason.PRICE_ABOVE | MarketplaceReviewReason.PREVIOUSLY_REMOVED
        | MarketplaceReviewReason.DORMANT_ACCOUNT, "PRICE,PREVIOUSLY_REMOVED,GENERAL")]
    public async Task What_An_Admin_Must_See_First_Waits_With_Every_Reason(
        string price, bool removedBefore, bool dormant, MarketplaceReviewReason expected, string shown)
    {
        await SetSteamPriceAsync(100m);
        if (removedBefore)
            // Another number: it was traded away and came back. The trace is what stays.
            await SaveClosedAsync(ADMIN_REMOVED, "11111", l => l.ItemTraceKey = TraceOf(Asset));
        if (dormant)
        {
            await SetAsync("dormant_account_min_age_days", "30");
            await SetAsync("dormant_account_value_threshold", "149");
        }
        await using var services = Selling();

        var row = await PublishOneAsync(services, price);

        var listing = (await ListingsAsync()).Single(l => l.Id == row.ListingId);
        Assert.Equal(shown, string.Join(',', row.ReviewReasons));
        if (expected == 0)
        {
            Assert.Equal(("PUBLISHED", ACTIVE), (row.Outcome, listing.Status));
            Assert.Equal(0, await CountAsync<MarketplaceReview>());
            return;
        }
        Assert.Equal(("IN_REVIEW", IN_REVIEW, null, null), (row.Outcome, listing.Status, listing.ExpiresAt, listing.PublishedAt));
        var review = await ReadAsync<MarketplaceReview>(r => r.ListingId == listing.Id);
        Assert.Equal((expected, listing.Price, 100m), (review.Reasons, review.PriceAtOpen, review.SteamPriceAtOpen));
        var aboutPrice = shown.Contains("PRICE", StringComparison.Ordinal);
        Assert.Equal(aboutPrice ? null : listing.Price, listing.PriceCheckedPrice);
        Outbox.Verify(o => o.PublishAsync(It.Is<MarketplaceReviewOpenedEvent>(e => e.Reasons == expected),
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.False(await IsVisibleAsync(services, listing.Id));
    }

    [Fact]
    public async Task Another_Sellers_Removal_Or_Another_Close_Reason_Is_No_Reason()
    {
        await SaveClosedAsync(SELLER_REMOVED, "11111", l => l.ItemTraceKey = TraceOf(Asset));
        await SaveClosedAsync(ADMIN_REMOVED, "11112", l => (l.SellerId, l.ItemTraceKey) = (Buyer.Id, TraceOf(Asset)));
        await SaveClosedAsync(ADMIN_REMOVED, "11113");
        await using var services = Selling();

        Assert.Equal("PUBLISHED", (await PublishOneAsync(services)).Outcome);
    }

    /// <summary>The marketplace counts the completed transactions of both channels (06 §9.10).</summary>
    [Fact]
    public async Task One_Completed_Transaction_On_Either_Channel_Is_Not_Dormant()
    {
        await SetAsync("dormant_account_min_age_days", "30");
        await SetAsync("dormant_account_value_threshold", "40");
        await ChangeSellerAsync(u => (u.CompletedTransactionCount, u.P2PCompletedTransactionCount) = (1, 0));
        await using var services = Selling();

        Assert.Equal("PUBLISHED", (await PublishOneAsync(services)).Outcome);
    }

    // ---------------- the seller ----------------

    public static TheoryData<string, string> Blocked => new()
    {
        { "banned", "MARKET_SALES_BANNED" },
        { "in review", "SELLER_UNDER_REVIEW" },
        { "review rejected", "SELLER_REVIEW_REJECTED" },
        { "limit", "LISTING_LIMIT_REACHED" },
        { "no address", "SELLER_WALLET_ADDRESS_MISSING" },
        { "unusable address", "SELLER_WALLET_ADDRESS_MISSING" },
        { "new address", "PAYOUT_ADDRESS_COOLDOWN_ACTIVE" },
        { "congested", "MARKET_CONGESTED" },
        { "no authenticator", "MOBILE_AUTHENTICATOR_REQUIRED" },
        { "flagged", "ACCOUNT_FLAGGED" },
        { "sanctioned", "SANCTIONS_MATCH" },
        { "suspended", "ACCOUNT_SUSPENDED" },
        { "trade restricted", "STEAM_ACCOUNT_LIMITED" },
        { "too new for Steam", "STEAM_ACCOUNT_TOO_NEW" },
        { "Steam does not say", "STEAM_UNAVAILABLE" },
        { "network closed", "NETWORK_NOT_SELLABLE" },
    };

    /// <summary>
    /// Criterion 4 — a problem of the seller stops the request with 07's code and
    /// details; the inventory is not read for it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Blocked))]
    public async Task What_Is_Wrong_With_The_Seller_Stops_The_Request(string problem, string code)
    {
        var details = "";
        Action<IServiceCollection>? configure = null;
        switch (problem)
        {
            case "banned":
                await ChangeAccountAsync(a => a.SalesBannedUntil = Now.AddDays(3));
                details = "{\"bannedUntil\":\"2027-01-01T12:00:00Z\"}";
                break;
            case "in review" or "review rejected":
                var review = MarketplaceSeed.SellerReview(Seller.Id);
                if (problem == "review rejected")
                    (review.Status, review.DecidedAt, review.DecidedByAdminId, review.DecisionNote) =
                        (MarketplaceReviewStatus.REJECTED, Now, Buyer.Id, "note");
                await SaveAsync(review);
                await ChangeAccountAsync(a => a.ActiveSellerReviewId = review.Id);
                break;
            case "limit":
                await SetAsync("marketplace.listing_limit", "2");
                await SaveAsync(Listing("1"));
                await SaveAsync(Listing("2", IN_REVIEW));
                details = "{\"limit\":2,\"current\":2}";
                break;
            case "no address":
                await ChangeAddressAsync(a => a.Network = BlockchainNetwork.TRON, remove: true);
                details = "{\"networks\":[\"ETHEREUM\"]}";
                break;
            case "unusable address":
                await ChangeAddressAsync(a => a.Address = "0x1234");
                details = "{\"networks\":[\"ETHEREUM\"]}";
                break;
            case "new address":
                await SetAsync("wallet.payout_address_cooldown_hours", "24");
                await ChangeAddressAsync(a => a.ChangedAt = Now.AddHours(-23));
                details = "{\"network\":\"ETHEREUM\",\"availableAt\":\"2026-12-29T13:00:00Z\"}";
                break;
            case "congested":
                await ChangeAsync(db => db.Set<MarketplaceNetworkState>()
                    .ExecuteUpdateAsync(s => s.SetProperty(n => n.QueueClosedAt, Now)));
                break;
            case "no authenticator":
                await ChangeSellerAsync(u => u.MobileAuthenticatorVerified = false);
                break;
            case "flagged":
                configure = s => s.Replace(ServiceDescriptor.Scoped<IFlaggedAccountsQuery>(
                    sp => new EveryoneFlagged(sp.GetRequiredService<AppDbContext>())));
                break;
            case "sanctioned":
                configure = s => s.Replace(ServiceDescriptor.Singleton(Mock.Of<IWalletSanctionsCheck>(c =>
                    c.EvaluateAsync(It.IsAny<BlockchainNetwork>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
                        == Task.FromResult(WalletSanctionsDecision.Match("list")))));
                details = "{\"network\":\"ETHEREUM\"}";
                break;
            case "suspended":
                await ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, Now));
                break;
            case "trade restricted":
                TradeProbe.Result = SteamAccountLimitedProbeResult.Limited;
                break;
            case "too new for Steam":
                await ChangeSellerAsync(u => u.SteamAccountCreatedAt = Now.AddDays(-10));
                details = "{\"remainingDays\":5}";
                break;
            case "Steam does not say":
                TradeProbe.Result = SteamAccountLimitedProbeResult.Unavailable;
                break;
            case "network closed":
                await SetAsync("marketplace.ethereum.enabled", "false");
                details = "{\"network\":\"ETHEREUM\"}";
                break;
        }
        var closed = await SaveClosedAsync(EXPIRED);
        var before = await CountAsync<MarketplaceListing>();
        await using var services = Selling(configure);

        var publish = await PublishAsync(services, (Asset, "50"));

        Assert.Equal(code, publish.Refusal?.Code);
        Assert.Equal(details, publish.Refusal?.Details is { } given ? JsonSerializer.Serialize(given) : "");
        Assert.Empty(Steam.Reads);
        Assert.Equal(before, await CountAsync<MarketplaceListing>());

        var reopen = await ReopenAsync(services, closed.Id);
        // No network is named there: with none open, no new sale is possible at all.
        Assert.Equal(problem == "network closed" ? "MARKET_CONGESTED" : code, reopen.Refusal?.Code);
    }

    private Task ChangeAddressAsync(Action<UserWalletAddress> change, bool remove = false) => ChangeAsync(async db =>
    {
        var address = await db.Set<UserWalletAddress>().SingleAsync(
            a => a.UserId == Seller.Id && a.Network == BlockchainNetwork.ETHEREUM);
        if (remove) db.Remove(address);
        else change(address);
    });

    /// <summary>
    /// It is the person who is sanctioned: an address on a network open here stops the
    /// sale also when that network was not chosen. On a closed one it cannot be paid to.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Sanctioned_Address_On_Another_Open_Network_Stops_The_Sale(bool isOpen)
    {
        await SetAsync("marketplace.tron.enabled", isOpen ? "true" : "false");
        await SetAsync("marketplace.tron.order_cap", "5");
        await using var services = Selling(s => s.Replace(ServiceDescriptor.Singleton(Mock.Of<IWalletSanctionsCheck>(c =>
            c.EvaluateAsync(BlockchainNetwork.TRON, It.IsAny<string>(), It.IsAny<CancellationToken>())
                == Task.FromResult(WalletSanctionsDecision.Match("list"))
            && c.EvaluateAsync(BlockchainNetwork.ETHEREUM, It.IsAny<string>(), It.IsAny<CancellationToken>())
                == Task.FromResult(WalletSanctionsDecision.NoMatch())))));
        Steam.Items = [Item(Asset)];

        var answer = await PublishAsync(services, new PublishRequest(["ETHEREUM"], [new(Asset, "100")]));

        if (isOpen)
        {
            Assert.Equal("SANCTIONS_MATCH", answer.Refusal?.Code);
            Assert.Equal("{\"network\":\"TRON\"}", JsonSerializer.Serialize(answer.Refusal!.Details));
            await AssertNothingHappenedAsync();
        }
        else
        {
            Assert.Equal([("PUBLISHED", null)], answer.Value!.Results.Select(Result));
        }
    }

    /// <summary>Two market names that make one address: the second gets a suffix, and both go on sale.</summary>
    [Fact]
    public async Task Two_Product_Names_With_One_Slug_Are_Two_Products()
    {
        const string name = "M4A1-S | Printstream (Minimal Wear)";
        const string lookalike = "M4A1-S Printstream (Minimal Wear)";
        Assert.Equal(ProductNames.Slug(name), ProductNames.Slug(lookalike));
        Steam.Items = [Item(Asset, name), Item(Second, lookalike)];
        await using var services = Selling();

        var answer = await PublishAsync(services, (Asset, "300"), (Second, "310"));

        Assert.Equal([("PUBLISHED", null), ("PUBLISHED", null)], answer.Value!.Results.Select(Result));
        var first = await ReadAsync<MarketplaceProduct>(p => p.MarketHashName == name);
        var second = await ReadAsync<MarketplaceProduct>(p => p.MarketHashName == lookalike);
        Assert.Equal("m4a1-s-printstream-minimal-wear", first.Slug);
        Assert.Equal(ProductNames.SlugWithSuffix(first.Slug, lookalike), second.Slug);
        Assert.Equal(
            [(Asset, first.Id), (Second, second.Id)],
            (await ListingsAsync()).Select(l => (l.ItemAssetId, l.ProductId)).Order());
    }

    /// <summary>The trade answer is kept for a day, so publishing does not ask Steam every time.</summary>
    [Fact]
    public async Task The_Trade_Check_Is_Asked_Once_A_Day_And_Its_Answer_Decides_What_Is_Visible()
    {
        Steam.Items = [Item(Asset), Item(Second), Item(Third)];
        await using var services = Selling();
        await PublishOneAsync(services);
        await PublishOneAsync(services, asset: Second);
        Assert.Equal(1, TradeProbe.Asked);
        Assert.Equal(TradeEligibilitySnapshot.ELIGIBLE, (await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id)).TradeEligibility);

        // Steam not answering says nothing: what was known stays, and the listings with it.
        Clock.Advance(TimeSpan.FromHours(24));
        TradeProbe.Result = SteamAccountLimitedProbeResult.Unavailable;
        Assert.Equal("STEAM_UNAVAILABLE", (await PublishAsync(services, (Third, "50"))).Refusal?.Code);
        Assert.Equal(TradeEligibilitySnapshot.ELIGIBLE, (await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id)).TradeEligibility);

        // A restriction is a fact: it hides them, and is not asked about again for ten minutes.
        TradeProbe.Result = SteamAccountLimitedProbeResult.Limited;
        for (var i = 0; i < 2; i++)
            Assert.Equal("STEAM_ACCOUNT_LIMITED", (await PublishAsync(services, (Third, "50"))).Refusal?.Code);
        Assert.Equal(3, TradeProbe.Asked);
        Assert.False(await IsVisibleAsync(services, (await ListingsAsync())[0].Id));

        Clock.Advance(TimeSpan.FromMinutes(10));
        TradeProbe.Result = SteamAccountLimitedProbeResult.Clear;
        Assert.Equal("PUBLISHED", (await PublishOneAsync(services, asset: Third)).Outcome);
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 2)]
    public async Task The_Listing_Limit_Is_Exact_And_Smaller_For_A_New_Account(bool isNew, int limit)
    {
        await SetAsync("marketplace.listing_limit", "3");
        await SetAsync("marketplace.listing_limit_new_account", "2");
        await SetAsync("new_account_period_days", "30");
        await ChangeAsync(db => db.Set<User>().Where(u => u.Id == Seller.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.CreatedAt, Now.AddDays(isNew ? -29 : -31))));
        // Neither a closed one nor one whose time has run out takes a place.
        await SaveClosedAsync(EXPIRED, "1");
        await SaveOverdueAsync("2");
        Steam.Items = Enumerable.Range(10, 4).Select(i => Item($"{i}")).ToList();
        await using var services = Selling();

        var answer = await PublishAsync(services, ("10", "50"), ("11", "50"), ("12", "50"), ("13", "50"));

        Assert.Equal(
            Enumerable.Range(0, 4).Select(i => i < limit ? ("PUBLISHED", null) : ("NOT_PUBLISHED", "LISTING_LIMIT_REACHED")),
            answer.Value!.Results.Select(Result));
    }

    /// <summary>One usable network is enough; the other joins later (03 §13.2 step 5).</summary>
    [Fact]
    public async Task One_Of_Two_Networks_In_Its_Waiting_Time_Does_Not_Stop_The_Sale()
    {
        await SetAsync("marketplace.tron.enabled", "true");
        await SetAsync("marketplace.tron.order_cap", "5");
        await SetAsync("wallet.payout_address_cooldown_hours", "24");
        await ChangeAsync(db => db.Set<UserWalletAddress>()
            .Where(a => a.UserId == Seller.Id && a.Network == BlockchainNetwork.TRON)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ChangedAt, Now.AddHours(-1))));
        Steam.Items = [Item(Asset), Item(Second)];
        await using var services = Selling();

        var both = await PublishAsync(services, new PublishRequest(["ETHEREUM", "TRON"], [new(Asset, "100")]));
        Assert.Equal([("PUBLISHED", null)], both.Value!.Results.Select(Result));
        // On that network alone there is nothing to sell with yet.
        var tron = await PublishAsync(services, new PublishRequest(["TRON"], [new(Second, "100")]));
        Assert.Equal("PAYOUT_ADDRESS_COOLDOWN_ACTIVE", tron.Refusal?.Code);
    }

    /// <summary>A listing must not promise a network the seller could not be paid on.</summary>
    [Fact]
    public async Task Every_Chosen_Network_Needs_An_Address()
    {
        await SetAsync("marketplace.tron.enabled", "true");
        await SetAsync("marketplace.tron.order_cap", "5");
        await ChangeAsync(db => db.Set<UserWalletAddress>()
            .Where(a => a.UserId == Seller.Id && a.Network == BlockchainNetwork.TRON).ExecuteDeleteAsync());
        await using var services = Selling();

        var both = await PublishAsync(services, new PublishRequest(["ETHEREUM", "TRON"], [new(Asset, "100")]));

        Assert.Equal("SELLER_WALLET_ADDRESS_MISSING", both.Refusal?.Code);
        await AssertNothingHappenedAsync();
        // The network without one is not needed when it is not chosen.
        var one = await PublishAsync(services, new PublishRequest(["ETHEREUM"], [new(Asset, "100")]));
        Assert.Equal([("PUBLISHED", null)], one.Value!.Results.Select(Result));
    }

    /// <summary>03 §13.2 step 9: it goes on sale, and the seller hears why nobody sees it yet.</summary>
    [Fact]
    public async Task A_Seller_Who_Is_Hidden_Hears_It()
    {
        await ChangeAccountAsync(a => (a.IsSelling, a.NoResponseSince) = (false, Now));
        await using var services = Selling();

        var row = await PublishOneAsync(services);

        Assert.Equal("PUBLISHED_HIDDEN", row.Outcome);
        Assert.Equal(["NO_RESPONSE", "NOT_SELLING"], row.HiddenReasons);
        Assert.False(await IsVisibleAsync(services, row.ListingId!.Value));
    }

    // ---------------- Steam ----------------

    public static TheoryData<string, string, int> Unread => new()
    {
        { "busy", "MARKET_BUSY", 17 },
        { "limit", "RATE_LIMIT_EXCEEDED", 90 },
        { "closed", "MARKETPLACE_CLOSED", 0 },
        { "private", "INVENTORY_PRIVATE", 0 },
        { "none", "INVENTORY_NOT_FOUND", 0 },
        { "unavailable", "STEAM_UNAVAILABLE", 0 },
    };

    /// <summary>Criterion 6: without the inventory nothing goes on sale.</summary>
    [Theory]
    [MemberData(nameof(Unread))]
    public async Task An_Inventory_That_Was_Not_Read_Stops_Everything(string answer, string code, int retryAfter)
    {
        Steam.Answer = answer switch
        {
            "busy" => MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.Busy, 17),
            "limit" => MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.LimitReached, 90),
            "closed" => MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.Closed),
            "private" => MarketRead<SellerInventory>.Of(SellerInventory.Private(Now)),
            "none" => MarketRead<SellerInventory>.Of(SellerInventory.NoInventory(Now)),
            _ => MarketRead<SellerInventory>.Of(SellerInventory.Unavailable),
        };
        var closed = await SaveClosedAsync(EXPIRED);
        await using var services = Selling();

        var publish = await PublishAsync(services, (Asset, "50"));
        var reopen = await ReopenAsync(services, closed.Id);

        Assert.Equal((code, retryAfter), (publish.Refusal?.Code, publish.RetryAfterSeconds));
        Assert.Equal((code, retryAfter), (reopen.Refusal?.Code, reopen.RetryAfterSeconds));
        Assert.Equal(CLOSED, Assert.Single(await ListingsAsync()).Status);
    }

    /// <summary>
    /// 05 §12.9 — Steam sent fewer items than it states. What is seen is there; about the
    /// rest nothing is known, and the seller must not hear that it is gone.
    /// </summary>
    [Theory]
    [InlineData(false, "STEAM_UNAVAILABLE")]
    [InlineData(true, "ITEM_NOT_IN_INVENTORY")]
    public async Task An_Item_Missing_From_A_List_Is_Gone_Only_When_The_List_Is_Complete(bool isComplete, string reason)
    {
        var closed = await SaveClosedAsync(EXPIRED, Second);
        Steam.Items = [Item(Asset)];
        Steam.IsComplete = isComplete;
        await using var services = Selling();

        var publish = await PublishAsync(services, (Asset, "50"), (Second, "50"));
        var reopen = await ReopenAsync(services, closed.Id);

        Assert.Equal([("PUBLISHED", null), ("NOT_PUBLISHED", reason)], publish.Value!.Results.Select(Result));
        Assert.Equal([("NOT_PUBLISHED", reason)], reopen.Value!.Results.Select(Result));
        Assert.Equal(CLOSED, (await ReadListingAsync(closed.Id)).Status);
    }

    /// <summary>The same request again hears that the item is on sale, though this list does not show it.</summary>
    [Fact]
    public async Task An_Unseen_Item_That_Is_On_Sale_Is_Named_As_Such()
    {
        var open = await SaveAsync(Listing());
        (Steam.Items, Steam.IsComplete) = ([Item(Second)], false);
        await using var services = Selling();

        var row = await PublishOneAsync(services);

        Assert.Equal(("ITEM_ALREADY_LISTED", open.Id), (row.Reason, row.ListingId));
    }

    // ---------------- repeats ----------------

    /// <summary>Criterion 7: the answer was lost, the client sends it again — even when it used up the limit.</summary>
    [Fact]
    public async Task The_Same_Request_Again_Opens_Nothing_New_And_Changes_No_Price()
    {
        await SetAsync("marketplace.listing_limit", "2");
        Steam.Items = [Item(Asset), Item(Second)];
        await using var services = Selling();
        var first = await PublishAsync(services, (Asset, "50"), (Second, "60"));

        var again = await PublishAsync(services, (Asset, "50"), (Second, "60"));
        var otherPrice = await PublishAsync(services, (Asset, "70"));

        Assert.All(again.Value!.Results, r => Assert.Equal(("NOT_PUBLISHED", "ITEM_ALREADY_LISTED"), Result(r)));
        Assert.Equal(first.Value!.Results.Select(r => r.ListingId), again.Value.Results.Select(r => r.ListingId));
        Assert.Equal(first.Value.Results[0].ListingId, Assert.Single(otherPrice.Value!.Results).ListingId);
        Assert.Equal([50m, 60m], (await ListingsAsync()).Select(l => l.Price).Order());
    }

    // ---------------- while it runs ----------------

    [Fact]
    public async Task One_Items_Unexpected_Error_Stays_Its_Own_And_Is_Logged_Without_The_Item()
    {
        Steam.Items = [Item(Asset), Item(Second), Item(Third)];
        var log = new LogLines();
        await using var services = Selling(
            s => s.AddSingleton<ILoggerProvider>(log), new FailsFor(Second));

        var answer = await PublishAsync(services, (Asset, "50"), (Second, "50"), (Third, "50"));

        Assert.Equal(
            [("PUBLISHED", null), ("NOT_PUBLISHED", "UNEXPECTED_ERROR"), ("PUBLISHED", null)],
            answer.Value!.Results.Select(Result));
        Assert.Equal([Asset, Third], (await ListingsAsync()).Select(l => l.ItemAssetId).Order());
        var line = Assert.Single(log.Lines, l => l.StartsWith(typeof(ListingPublisher).FullName!, StringComparison.Ordinal));
        Assert.Contains(nameof(DbUpdateException), line, StringComparison.Ordinal);
        Assert.DoesNotContain(Second, line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_The_Database_Gone_The_Rest_Is_Not_Tried()
    {
        Steam.Items = Enumerable.Range(10, 10).Select(i => Item($"{i}")).ToList();
        var fails = new FailsFor("");
        await using var services = Selling(null, fails);

        var answer = await PublishAsync(services, Enumerable.Range(10, 10).Select(i => ((string?)$"{i}", (string?)"50")).ToArray());

        Assert.All(answer.Value!.Results, r => Assert.Equal(("NOT_PUBLISHED", "UNEXPECTED_ERROR"), Result(r)));
        Assert.Equal(3, fails.Times);
    }

    /// <summary>Three errors, but never three in a row: the database is there, and the rest is tried.</summary>
    [Fact]
    public async Task An_Item_That_Goes_On_Sale_Ends_The_Row_Of_Errors()
    {
        Steam.Items = Enumerable.Range(11, 5).Select(i => Item($"{i}")).ToList();
        await using var services = Selling(null, new FailsFor("11"), new FailsFor("12"), new FailsFor("14"));

        var answer = await PublishAsync(services, Enumerable.Range(11, 5).Select(i => ((string?)$"{i}", (string?)"50")).ToArray());

        Assert.Equal(
            ["UNEXPECTED_ERROR", "UNEXPECTED_ERROR", null, "UNEXPECTED_ERROR", null],
            answer.Value!.Results.Select(r => r.Reason));
        Assert.Equal(["13", "15"], (await ListingsAsync()).Select(l => l.ItemAssetId).Order());
    }

    public static TheoryData<string, string> StoppedMidway => new()
    {
        { "closed", "MARKETPLACE_CLOSED" },
        { "suspended", "ACCOUNT_SUSPENDED" },
        { "banned", "MARKET_SALES_BANNED" },
    };

    /// <summary>
    /// The seller's situation changes while Steam is read: nothing goes on sale and the
    /// whole request says why. Later, what is on sale stays and the other rows say why.
    /// </summary>
    [Theory]
    [MemberData(nameof(StoppedMidway))]
    public async Task What_Changes_Meanwhile_Is_Seen_Under_The_Lock(string change, string code)
    {
        Task ChangeAsyncOnce() => change switch
        {
            "closed" => SetAsync("marketplace.enabled", "false"),
            "suspended" => ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, Now)),
            _ => ChangeAccountAsync(a => a.SalesBannedUntil = Now.AddDays(1)),
        };
        Steam.Items = [Item(Asset), Item(Second), Item(Third)];
        // Between the first item's commit and the second's lock.
        var locks = 0;
        await using (var midway = Selling(null, new BeforeSql(
            "SET [m].[LockedAt]", () => ++locks == 2 ? ChangeAsyncOnce() : Task.CompletedTask)))
        {
            var answer = await PublishAsync(midway, (Asset, "50"), (Second, "50"), (Third, "50"));
            Assert.Equal(
                [("PUBLISHED", null), ("NOT_PUBLISHED", code), ("NOT_PUBLISHED", code)], answer.Value!.Results.Select(Result));
            Assert.Equal(2, locks);
        }

        await SetAsync("marketplace.enabled", "true");
        await ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (false, null));
        await ChangeAccountAsync(a => a.SalesBannedUntil = null);
        Steam.Meanwhile = ChangeAsyncOnce;
        await using var services = Selling();
        Assert.Equal(code, (await PublishAsync(services, (Second, "50"))).Refusal?.Code);
        Assert.Equal(1, await CountAsync<MarketplaceListing>());
    }

    [Fact]
    public async Task An_Account_Closed_Meanwhile_Sells_Nothing()
    {
        await using var services = Selling();
        Steam.Meanwhile = () => ChangeSellerAsync(u => (u.IsDeactivated, u.DeactivatedAt) = (true, Now));

        var answer = await PublishAsync(services, (Asset, "50"));

        Assert.True(answer.AccountGone);
        Assert.Equal(0, await CountAsync<MarketplaceListing>());
        Assert.True((await PublishAsync(services, (Asset, "50"))).AccountGone);
        Assert.True((await PublishAsync(services, Request((Asset, "50")), Guid.NewGuid())).AccountGone);
    }

    // ---------------- closed marketplace (O5) ----------------

    [Fact]
    public async Task While_Closed_Nothing_Is_Asked_Or_Written()
    {
        await SetAsync("marketplace.enabled", "false");
        var closed = await SaveClosedAsync(EXPIRED);
        // A user the previous version signed up has no marketplace row: not even that is opened.
        await ChangeAsync(db => db.Set<MarketplaceAccount>().Where(a => a.UserId == Buyer.Id).ExecuteDeleteAsync());
        await using var services = Selling();

        Assert.Equal("MARKETPLACE_CLOSED", (await PublishAsync(services, (Asset, "50"))).Refusal?.Code);
        Assert.Equal("MARKETPLACE_CLOSED", (await PublishAsync(services, (PublishRequest?)null)).Refusal?.Code);
        Assert.Equal("MARKETPLACE_CLOSED", (await PublishAsync(services, Request((Asset, "50")), Buyer.Id)).Refusal?.Code);
        Assert.Equal("MARKETPLACE_CLOSED", (await ReopenAsync(services, closed.Id)).Refusal?.Code);

        Assert.Empty(Steam.Reads);
        Assert.Equal(0, TradeProbe.Asked);
        Assert.Equal(1, await CountAsync<MarketplaceAccount>());
        Assert.Equal(CLOSED, Assert.Single(await ListingsAsync()).Status);
    }

    [Fact]
    public async Task A_Seller_Without_A_Marketplace_Row_Gets_One()
    {
        await ChangeAsync(db => db.Set<MarketplaceAccount>().Where(a => a.UserId == Seller.Id).ExecuteDeleteAsync());
        await using var services = Selling();

        Assert.Equal("PUBLISHED", (await PublishOneAsync(services)).Outcome);
    }

    // ---------------- reopening ----------------

    [Fact]
    public async Task Every_Listing_To_Open_Again_Gets_Its_Own_Answer()
    {
        Steam.Items = [Item("1"), Item("2"), Item("3"), Item("4"), Item("5", tradeable: false), Item("6"), Item("7"), Item("8")];
        var expired = await SaveClosedAsync(EXPIRED, "1");
        var sold = await SaveClosedAsync(SOLD, "2");
        var open = await SaveAsync(Listing("3"));
        var others = await SaveClosedAsync(EXPIRED, "4", l => l.SellerId = Buyer.Id);
        var othersSold = await SaveClosedAsync(SOLD, "10", l => l.SellerId = Buyer.Id);
        var locked = await SaveClosedAsync(EXPIRED, "5");
        var twice = await SaveClosedAsync(EXPIRED, "6");
        var older = await SaveClosedAsync(EXPIRED, "7");
        var newer = await SaveClosedAsync(EXPIRED, "7");
        var gone = await SaveClosedAsync(EXPIRED, "9");
        var tooCheap = await SaveClosedAsync(EXPIRED, "8", l => l.Price = 9m);
        var unknown = Guid.NewGuid();
        await using var services = Selling();

        var answer = await ReopenAsync(services, expired.Id, sold.Id, open.Id, others.Id, othersSold.Id, unknown, locked.Id,
            twice.Id, twice.Id, older.Id, newer.Id, gone.Id, tooCheap.Id);

        Assert.Equal(
        [
            (expired.Id, "PUBLISHED", null),
            (sold.Id, "NOT_PUBLISHED", "LISTING_NOT_REOPENABLE"),
            (open.Id, "NOT_PUBLISHED", "ITEM_ALREADY_LISTED"),
            // Whether it is somebody else's or no listing at all is not said.
            (others.Id, "NOT_PUBLISHED", "NOT_FOUND"),
            (othersSold.Id, "NOT_PUBLISHED", "NOT_FOUND"),
            (unknown, "NOT_PUBLISHED", "NOT_FOUND"),
            (locked.Id, "NOT_PUBLISHED", "ITEM_NOT_TRADEABLE"),
            (twice.Id, "NOT_PUBLISHED", "DUPLICATE_ITEM"),
            (twice.Id, "NOT_PUBLISHED", "DUPLICATE_ITEM"),
            (older.Id, "PUBLISHED", null),
            (newer.Id, "NOT_PUBLISHED", "ITEM_ALREADY_LISTED"),
            (gone.Id, "NOT_PUBLISHED", "ITEM_NOT_IN_INVENTORY"),
            (tooCheap.Id, "NOT_PUBLISHED", "PRICE_OUT_OF_RANGE"),
        ], answer.Value!.Results.Select(r => (r.ListingId, r.Outcome, r.Reason)));
        var after = await ReadListingAsync(expired.Id);
        Assert.Equal((ACTIVE, 50m, Now.AddDays(30)), (after.Status, after.Price, after.ExpiresAt));
        await AssertVisibleAsync(services, expired.Id);
        Assert.Equal(CLOSED, (await ReadListingAsync(others.Id)).Status);

        // The same request again: nothing to ask Steam for, nothing new.
        Steam.Reads.Clear();
        var again = await ReopenAsync(services, expired.Id, sold.Id, unknown);
        Assert.Equal(
            [("NOT_PUBLISHED", "ITEM_ALREADY_LISTED"), ("NOT_PUBLISHED", "LISTING_NOT_REOPENABLE"), ("NOT_PUBLISHED", "NOT_FOUND")],
            again.Value!.Results.Select(Result));
        Assert.Empty(Steam.Reads);
    }

    /// <summary>The job is late: the listing says it is on sale, its time says it is not.</summary>
    [Fact]
    public async Task One_Whose_Time_Has_Run_Out_Opens_Again_Before_The_Job_Closed_It()
    {
        var late = await SaveOverdueAsync();
        await using var services = Selling();

        Assert.Equal("PUBLISHED", (await ReopenOneAsync(services, late.Id)).Outcome);
        Assert.Equal((ACTIVE, Now.AddDays(30)), ((await ReadListingAsync(late.Id)).Status, (await ReadListingAsync(late.Id)).ExpiresAt));

        await ChangeAsync(db => db.Set<MarketplaceListing>().ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, Now)));
        // A new listing of the same item takes the place of the old one.
        var fresh = await PublishOneAsync(services, "60");
        Assert.Equal("PUBLISHED", fresh.Outcome);
        Assert.Equal((CLOSED, EXPIRED), ((await ReadListingAsync(late.Id)).Status, (await ReadListingAsync(late.Id)).CloseReason));
    }

    /// <summary>06 §3.32 <c>ApprovedReasons</c>: not asked again at the approved price, except "too cheap".</summary>
    [Theory]
    [InlineData(300, 300, MarketplaceReviewReason.PRICE_ABOVE, 0, None)]
    [InlineData(300, 299, MarketplaceReviewReason.PRICE_ABOVE, 0, MarketplaceReviewReason.PRICE_ABOVE)]
    [InlineData(20, 20, MarketplaceReviewReason.PRICE_BELOW, 0, MarketplaceReviewReason.PRICE_BELOW)]
    [InlineData(100, 100, MarketplaceReviewReason.PREVIOUSLY_REMOVED, -11, None)] // removed before the approval
    [InlineData(100, 100, MarketplaceReviewReason.PREVIOUSLY_REMOVED, -9, MarketplaceReviewReason.PREVIOUSLY_REMOVED)] // and after it
    [InlineData(100, null, None, -11, MarketplaceReviewReason.PREVIOUSLY_REMOVED)]
    public async Task What_An_Admin_Approved_Is_Not_Asked_Again(
        int price, int? ceiling, MarketplaceReviewReason approved, int removedDays, MarketplaceReviewReason expected)
    {
        await SetSteamPriceAsync(100m);
        var listing = await SaveClosedAsync(EXPIRED, change: l =>
            (l.Price, l.ApprovedPriceCeiling, l.ApprovedReasons) = (price, ceiling, approved)); // published 10 days ago
        if (removedDays != 0)
            await SaveClosedAsync(ADMIN_REMOVED, "11111", l =>
                (l.ItemTraceKey, l.ClosedAt) = (TraceOf(Asset), Now.AddDays(removedDays)));
        await using var services = Selling();

        var row = await ReopenOneAsync(services, listing.Id);

        Assert.Equal(expected == 0 ? "PUBLISHED" : "IN_REVIEW", row.Outcome);
        if (expected != 0)
            Assert.Equal(expected, (await ReadAsync<MarketplaceReview>(r => r.ListingId == listing.Id)).Reasons);
        else
            Assert.Equal(price, (await ReadListingAsync(listing.Id)).PriceCheckedPrice);
    }

    [Fact]
    public async Task A_Listing_Whose_Network_Is_Closed_Now_Goes_Back_Hidden()
    {
        var listing = await SaveClosedAsync(EXPIRED, change: l =>
        {
            l.Networks.Clear();
            l.Networks.Add(new MarketplaceListingNetwork { ListingId = l.Id, Network = BlockchainNetwork.TRON });
        });
        await using var services = Selling();

        var row = await ReopenOneAsync(services, listing.Id);

        Assert.Equal("PUBLISHED_HIDDEN", row.Outcome);
        Assert.Equal(["NO_SELLABLE_NETWORK"], row.HiddenReasons);
    }

    // ---------------- helpers ----------------

    private static async Task<bool> IsVisibleAsync(ServiceProvider services, Guid listingId)
    {
        await using var scope = services.CreateAsyncScope();
        var terms = await scope.ServiceProvider.GetRequiredService<IMarketplaceTermsProvider>().GetAsync(default);
        return await scope.ServiceProvider.GetRequiredService<IListingPublication>()
            .PublishedListings(terms).AnyAsync(l => l.Listing.Id == listingId);
    }

    private static async Task AssertVisibleAsync(ServiceProvider services, Guid listingId) =>
        Assert.True(await IsVisibleAsync(services, listingId));

    private sealed class EveryoneFlagged(AppDbContext db) : IFlaggedAccountsQuery
    {
        public IQueryable<Guid> FlaggedUserIds() => db.Set<User>().Select(u => u.Id);

        public IQueryable<ActiveAccountFlag> ActiveFlags() =>
            db.Set<User>().Select(u => new ActiveAccountFlag { Id = u.Id, UserId = u.Id, CreatedAt = u.CreatedAt });
    }

    /// <summary>The database refuses the listing of one item, naming it in the message.</summary>
    private sealed class FailsFor(string asset) : DbCommandInterceptor
    {
        public int Times { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default) => Check(command, result);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) => Check(command, result);

        private ValueTask<T> Check<T>(DbCommand command, T result)
        {
            if (command.CommandText.Contains("INSERT INTO [MarketplaceListings]", StringComparison.Ordinal)
                && (asset.Length == 0 || command.Parameters.Cast<DbParameter>().Any(p => asset.Equals(p.Value))))
            {
                Times++;
                throw new InvalidOperationException($"duplicate key ({asset})");
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class LogLines : ILoggerProvider, ILogger
    {
        private string _category = "";
        public List<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) => new LogLines(this, categoryName);

        public LogLines()
        {
        }

        private LogLines(LogLines parent, string category) => (Lines, _category) = (parent.Lines, category);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines) Lines.Add($"{_category}: {formatter(state, exception)} {exception}");
        }

        public void Dispose()
        {
        }
    }
}
