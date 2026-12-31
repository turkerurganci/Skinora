using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T191 (1, ⚠ PARA) — changing prices, one or many (07 §13.6 MK9, 03 §13.3).</summary>
public class ListingPriceChangerTests : SellerPanelTestBase
{
    [Fact]
    public async Task A_New_Price_Is_On_Sale_At_Once_And_The_End_Does_Not_Move()
    {
        await SetSteamPriceAsync(50m);
        var listing = await OnSaleAsync();
        await using var services = Panel();

        var row = await SetPriceAsync(services, listing.Id, "48.5");

        Assert.Equal(new ChangedPriceDto(listing.Id, "CHANGED", "50.00", "48.50", null), row);
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((48.50m, 48.50m, listing.ExpiresAt, MarketplaceListingStatus.ACTIVE),
            (after.Price, after.PriceCheckedPrice, after.ExpiresAt, after.Status));
        Assert.Equal([listing.Id], await VisibleAsync(services));
    }

    /// <summary>The Steam price is not known or too old: the check waits (T192), so nothing says it was made.</summary>
    [Fact]
    public async Task Without_A_Steam_Price_The_Check_Is_Left_Open()
    {
        var listing = await OnSaleAsync(change: l => l.PriceCheckedPrice = 50m);
        await using var services = Panel();

        Assert.Equal("CHANGED", (await SetPriceAsync(services, listing.Id, "500.00")).Outcome);
        Assert.Null((await ReadListingAsync(listing.Id)).PriceCheckedPrice);
    }

    /// <summary>Criterion 1, and every other reason a row stays as it is. A row that fails stops no other.</summary>
    [Fact]
    public async Task Each_Row_Answers_For_Itself()
    {
        await MakeBuyerASellerAsync();
        await SetAsync("marketplace.tron.order_cap", "10");
        await SetAsync("marketplace.tron.enabled", "true");
        await SetAsync("blockchain.tron.min_transaction_amount_usdt", "30");
        var changed = await OnSaleAsync("101");
        var (reserved, _) = await SaveReservedAsync(asset: "102");
        var inReview = await InReviewAsync("103");
        var closed = await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED, "104");
        var overdue = await OnSaleAsync("105", change: l => l.ExpiresAt = Now);
        var moved = await OnSaleAsync("106", price: 51m);
        var others = await OnSaleAsync("107", sellerId: Buyer.Id);
        var (tooLow, tooHigh, network, same) = (
            await OnSaleAsync("108"), await OnSaleAsync("109"), await OnSaleAsync("110", change: l =>
            {
                l.Networks.Clear();
                l.Networks.Add(new MarketplaceListingNetwork { ListingId = l.Id, Network = BlockchainNetwork.TRON });
            }), await OnSaleAsync("111"));
        var unknown = Guid.NewGuid();
        ChangePriceItem Item(Guid id, string price = "60.00") => new(id, price, "50.00");
        await using var services = Panel();

        var results = Value(await ChangePricesAsync(services, new ChangePricesRequest(false, "SET", null,
        [
            Item(reserved.Id), Item(inReview.Id), Item(closed.Id), Item(overdue.Id), Item(moved.Id), Item(others.Id),
            Item(unknown), Item(tooLow.Id, "9.99"), Item(tooHigh.Id, "2900.01"), Item(network.Id, "29.99"),
            Item(same.Id, "50"), Item(changed.Id),
        ], true))).Results;

        Assert.Equal(
            ["HAS_ORDER", "IN_REVIEW", "LISTING_CLOSED", "LISTING_CLOSED", "PRICE_CHANGED", "NOT_FOUND", "NOT_FOUND",
                "PRICE_OUT_OF_RANGE", "PRICE_OUT_OF_RANGE", "NETWORK_MIN_AMOUNT_NOT_MET", null, null],
            results.Select(r => r.Reason));
        Assert.All(results.SkipLast(1), r => Assert.Equal("UNCHANGED", r.Outcome));
        Assert.Equal("CHANGED", results[^1].Outcome);
        // Nothing about somebody else's listing, not even its price.
        Assert.Equal(new ChangedPriceDto(others.Id, "UNCHANGED", null, null, "NOT_FOUND"), results[5]);
        var after = (await ListingsAsync()).ToDictionary(l => l.Id);
        Assert.Equal(60m, after[changed.Id].Price);
        Assert.Equal(51m, after[moved.Id].Price);
        Assert.All(after.Values.Where(l => l.Id != changed.Id && l.Id != moved.Id), l => Assert.Equal(50m, l.Price));
    }

    /// <summary>Sent again, the same request changes nothing (07 §13.6 "Tekrar").</summary>
    [Fact]
    public async Task The_Same_Request_Again_Has_No_Effect()
    {
        var listing = await OnSaleAsync();
        await using var services = Panel();
        await SetPriceAsync(services, listing.Id, "60.00");

        Assert.Equal("PRICE_CHANGED", (await SetPriceAsync(services, listing.Id, "60.00")).Reason);
        Assert.Equal(("UNCHANGED", null), Outcome(await SetPriceAsync(services, listing.Id, "60.00", "60.00")));

        static (string, string?) Outcome(ChangedPriceDto row) => (row.Outcome, row.Reason);
    }

    // ---------------- review ----------------

    [Fact]
    public async Task A_Price_That_Needs_A_Review_Waits_For_The_Sellers_Word()
    {
        await SetSteamPriceAsync(50m);
        var listing = await OnSaleAsync();
        await using var services = Panel();

        // Exactly twice Steam's price passes; a cent more does not (02 §24.2).
        Assert.Equal(
            new ChangedPriceDto(listing.Id, "UNCHANGED", "50.00", "100.01", "REVIEW_REQUIRED"),
            await SetPriceAsync(services, listing.Id, "100.01"));
        Assert.Equal([listing.Id], await VisibleAsync(services));
        Assert.Equal(50m, (await ReadListingAsync(listing.Id)).Price);

        Assert.Equal("SENT_TO_REVIEW", (await SetPriceAsync(services, listing.Id, "100.01", review: true)).Outcome);
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((MarketplaceListingStatus.IN_REVIEW, 100.01m), (after.Status, after.Price));
        var review = await ReadAsync<MarketplaceReview>(r => r.ListingId == listing.Id);
        Assert.Equal((MarketplaceReviewReason.PRICE_ABOVE, 100.01m, 50m), (review.Reasons, review.PriceAtOpen, review.SteamPriceAtOpen));
        Assert.Empty(await VisibleAsync(services));

        await ChangeListingAsync(listing.Id, l => (l.Status, l.Price, l.ExpiresAt) = (MarketplaceListingStatus.ACTIVE, 50m, NewEnd));
        Assert.Equal("CHANGED", (await SetPriceAsync(services, listing.Id, "100.00")).Outcome);
    }

    /// <summary>02 §24.2 "Uyuyan hesap": only a raise is about more money. A price far too low is asked about either way.</summary>
    [Fact]
    public async Task The_Dormant_Account_Rule_Is_Asked_Only_When_The_Price_Rises()
    {
        await SetAsync("dormant_account_min_age_days", "30");
        await SetAsync("dormant_account_value_threshold", "40");
        await SetSteamPriceAsync(60m);
        var listing = await OnSaleAsync();
        await using var services = Panel();

        Assert.Equal("REVIEW_REQUIRED", (await SetPriceAsync(services, listing.Id, "50.01")).Reason);
        Assert.Equal("REVIEW_REQUIRED", (await SetPriceAsync(services, listing.Id, "23.99")).Reason);
        Assert.Equal("CHANGED", (await SetPriceAsync(services, listing.Id, "49.99")).Outcome);
    }

    /// <summary>03 §13.3 step 4: approved at a price, not asked again at or below it, except "too cheap".</summary>
    [Fact]
    public async Task An_Approved_Price_Is_Not_Asked_Again_Below_It()
    {
        await SetSteamPriceAsync(50m);
        var listing = await OnSaleAsync(price: 200m, change: l =>
            (l.ApprovedPriceCeiling, l.ApprovedReasons) = (200m, MarketplaceReviewReason.PRICE_ABOVE | MarketplaceReviewReason.PRICE_BELOW));
        await using var services = Panel();

        Assert.Equal("CHANGED", (await SetPriceAsync(services, listing.Id, "150.00", "200.00")).Outcome);
        Assert.Equal("CHANGED", (await SetPriceAsync(services, listing.Id, "200.00", "150.00")).Outcome);
        Assert.Equal("REVIEW_REQUIRED", (await SetPriceAsync(services, listing.Id, "200.01", "200.00")).Reason);
        Assert.Equal("REVIEW_REQUIRED", (await SetPriceAsync(services, listing.Id, "19.99", "200.00")).Reason);
    }

    // ---------------- many at once ----------------

    [Fact]
    public async Task Match_The_Cheapest_Shows_The_Price_Of_Somebody_Elses_Offer_That_Can_Be_Bought()
    {
        await MakeBuyerASellerAsync();
        var otherProduct = await SaveAsync(MarketplaceSeed.Product("AWP | Asiimov (Field-Tested)"));
        await OnSaleAsync("201", 45.30m, Buyer.Id);
        await OnSaleAsync("202", 47m, Buyer.Id);
        await OnSaleAsync("203", 20m, Buyer.Id, l => l.ExpiresAt = Now);
        var (dear, cheap, alone) = (
            await OnSaleAsync("101"), await OnSaleAsync("102", 45.30m),
            await OnSaleAsync("103", change: l => l.ProductId = otherProduct.Id));
        await using var services = Panel();
        ChangePricesRequest Ask(bool preview) => new(preview, "MATCH_CHEAPEST", null,
            [new(dear.Id, null, "50.00"), new(cheap.Id, null, "45.30"), new(alone.Id, null, "50.00")], false);

        Assert.Equal(
            [
                new(dear.Id, "CHANGED", "50.00", "45.30", null),
                new(cheap.Id, "UNCHANGED", "45.30", null, "ALREADY_CHEAPEST"),
                new(alone.Id, "UNCHANGED", "50.00", null, "NO_OTHER_OFFER"),
            ],
            Value(await ChangePricesAsync(services, Ask(preview: true))).Results);
        // ⚠ PARA — the offer may have moved since the seller looked: only SET writes.
        Assert.Equal("VALIDATION_ERROR", (await ChangePricesAsync(services, Ask(preview: false))).Refusal?.Code);
        Assert.Equal(50m, (await ReadListingAsync(dear.Id)).Price);
    }

    [Theory]
    [InlineData("33.33", 5, "35.00")]
    [InlineData("10.50", -5, "9.98")]
    [InlineData("50.00", -90, "5.00")]
    [InlineData("50.00", 900, "500.00")]
    public async Task By_Percent_Rounds_To_Two_Digits(string price, int percent, string expected)
    {
        var listing = await OnSaleAsync(price: decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture));
        await using var services = Panel();

        var row = Assert.Single(Value(await ChangePricesAsync(
            services, new ChangePricesRequest(true, "PERCENT", percent, [new(listing.Id, null, price)], false))).Results);

        Assert.Equal(expected, row.NewPrice);
        Assert.Equal(listing.Price, (await ReadListingAsync(listing.Id)).Price);
    }

    /// <summary>The preview says what the write would, and writes nothing — a review neither.</summary>
    [Theory]
    [InlineData("48.00", false, "CHANGED")]
    [InlineData("100.01", false, "UNCHANGED")]
    [InlineData("100.01", true, "SENT_TO_REVIEW")]
    public async Task A_Preview_Tells_What_Would_Happen(string price, bool review, string outcome)
    {
        await SetSteamPriceAsync(50m);
        var listing = await OnSaleAsync();
        await using var services = Panel();

        var preview = Assert.Single(Value(await ChangePricesAsync(
            services, SetPrice(listing.Id, price, review: review, preview: true))).Results);
        Assert.Equal((50m, MarketplaceListingStatus.ACTIVE),
            ((await ReadListingAsync(listing.Id)).Price, (await ReadListingAsync(listing.Id)).Status));
        Assert.Equal(0, await CountAsync<MarketplaceReview>());

        Assert.Equal(outcome, preview.Outcome);
        Assert.Equal(preview, await SetPriceAsync(services, listing.Id, price, review: review));
    }

    public static TheoryData<string> BrokenRequests =>
    [
        "null", "no items", "101 items", "no mode", "a number for a mode", "percent 0", "percent -91", "percent 901",
        "no percent", "no price", "broken price", "no expected price", "the same listing twice", "no listing",
    ];

    [Theory]
    [MemberData(nameof(BrokenRequests))]
    public async Task A_Broken_Request_Is_Refused_As_A_Whole(string which)
    {
        var listing = await OnSaleAsync();
        ChangePriceItem ok = new(listing.Id, "60.00", "50.00");
        ChangePricesRequest Percent(decimal? percent) => new(true, "PERCENT", percent, [ok], false);
        ChangePricesRequest Set(params ChangePriceItem?[] items) => new(false, "SET", null, items, false);
        ChangePricesRequest? request = which switch
        {
            "null" => null,
            "no items" => Set(),
            "101 items" => Set([.. Enumerable.Range(0, 101).Select(_ => ok with { ListingId = Guid.NewGuid() })]),
            "no mode" => Set(ok) with { Mode = null },
            "a number for a mode" => Set(ok) with { Mode = "0" },
            "percent 0" => Percent(0),
            "percent -91" => Percent(-90.01m),
            "percent 901" => Percent(900.01m),
            "no percent" => Percent(null),
            "no price" => Set(ok with { Price = null }),
            "broken price" => Set(ok with { Price = "60,00" }),
            "no expected price" => Set(ok with { ExpectedPrice = null }),
            "the same listing twice" => Set(ok, ok with { Price = "70.00" }),
            _ => Set(ok with { ListingId = null }),
        };
        await using var services = Panel();

        Assert.Equal("VALIDATION_ERROR", (await ChangePricesAsync(services, request)).Refusal?.Code);
        Assert.Equal(50m, (await ReadListingAsync(listing.Id)).Price);
    }

    /// <summary>A database error on one row is that row's, and its item number is in no log line.</summary>
    [Fact]
    public async Task A_Row_That_Breaks_Takes_Nothing_From_The_Others()
    {
        var (first, broken, last) = (await OnSaleAsync("101"), await OnSaleAsync("102"), await OnSaleAsync("103"));
        var updates = 0;
        await using var services = Panel(null, new BeforeSql("[Price] =", () =>
            ++updates == 2 ? throw new InvalidOperationException("asset 102") : Task.CompletedTask));

        var results = Value(await ChangePricesAsync(services, new ChangePricesRequest(false, "SET", null,
            [new(first.Id, "60", "50"), new(broken.Id, "60", "50"), new(last.Id, "60", "50")], false))).Results;

        Assert.Equal([null, "UNEXPECTED_ERROR", null], results.Select(r => r.Reason));
        Assert.Equal([60m, 50m, 60m], (await ListingsAsync()).OrderBy(l => l.ItemAssetId).Select(l => l.Price));
    }
}
