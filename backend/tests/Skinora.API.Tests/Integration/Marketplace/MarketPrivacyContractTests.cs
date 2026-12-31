using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>
/// T189 (3, 5, 14) — nothing that could lead to the seller's Steam account leaves
/// the marketplace endpoints: not in an answer, a header, an error or a log line
/// (02 §24.3, 05 §12.11, 07 §13.3). A task that adds a marketplace endpoint adds
/// its requests to <see cref="RequestsAsync"/>.
/// </summary>
public class MarketPrivacyContractTests : MarketReadTestBase
{
    private const string RawName = "Zeynep 76561198001899998 steamcommunity.com/id/zeynep-raw";
    private const string SearchText = "redline zqxsearch";

    /// <summary>In the seller's inventory, not on sale.</summary>
    private const string OwnItem = "44559900001";

    private const string OtherSellersItem = "88110000001";

    /// <summary>In nobody's inventory.</summary>
    private const string UnknownItem = "99";

    private readonly SellingStandIns _steam = new();
    private readonly List<string> _ownItems = [OwnItem];
    private User _seller = null!;
    private User _otherSeller = null!;
    private MarketplaceListing _listing = null!;
    private Guid _sellerPublicId;
    private Guid _productId;

    protected override void Configure(IServiceCollection services) => _steam.Register(services);

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        _seller = await MarketplaceSeed.SellerAsync(context, RawName, u =>
        {
            u.CompletedTransactionCount = 24;
            u.SuccessfulTransactionRate = 0.98m;
        }, a => (a.CompletedSaleCount, a.ApprovalSampleCount, a.AverageApprovalSeconds) = (24, 5, 540));
        _sellerPublicId = context.Set<MarketplaceAccount>().Single(a => a.UserId == _seller.Id).PublicId;
        var product = MarketplaceSeed.Product();
        _productId = product.Id;
        context.Add(product);
        for (var i = 0; i < 3; i++)
        {
            _listing = MarketplaceSeed.Listing(_seller, product, 50 + i);
            _ownItems.Add(_listing.ItemAssetId);
            context.Add(_listing);
        }
        await context.SaveChangesAsync();
        _otherSeller = await MarketplaceSeed.SellerAsync(context, "Other");
        _steam.Items[_seller.Id] = [.. _ownItems.Select(id => SellingStandIns.Item(id))];
        _steam.Items[_otherSeller.Id] = [SellingStandIns.Item(OtherSellersItem)];
    }

    /// <summary>
    /// MK6, MK7, MK8 and MK12 (T190): the seller's own, and another seller who has got
    /// hold of the first one's item and listing numbers.
    /// </summary>
    private async Task<List<(string Name, HttpStatusCode Expected, Answer Answer)>> SellingRequestsAsync(
        Guid userId, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var assetIds = _ownItems.Append(UnknownItem).ToArray();
        return
        [
            ("sell/inventory", expected, await GetAsync("market/sell/inventory", userId: userId)),
            ("price-hints by item", expected, await PostAsync("market/sell/price-hints", new { assetIds }, userId)),
            ("price-hints by listing", expected,
                await PostAsync("market/sell/price-hints", new { listingIds = new[] { _listing.Id } }, userId)),
            ("listings", expected, await PostAsync(
                "market/listings",
                new { networks = new[] { "ETHEREUM" }, items = assetIds.Select(assetId => new { assetId, price = "50.00" }) }, userId)),
            ("reopen", expected, await PostAsync("market/listings/reopen", new { listingIds = new[] { _listing.Id } }, userId)),
        ];
    }

    /// <summary>Every kind of answer the public endpoints give.</summary>
    private async Task<List<(string Name, HttpStatusCode Expected, Answer Answer)>> RequestsAsync()
    {
        var stranger = Guid.NewGuid();
        var product = "market/products/ak-47-redline-field-tested";
        var seller = $"market/sellers/{_sellerPublicId}";
        var search = "q=" + Uri.EscapeDataString(SearchText);
        var answers = new List<(string, HttpStatusCode, Answer)>();

        async Task Ask(string path, HttpStatusCode expected = HttpStatusCode.OK, Guid? userId = null, string? country = null) =>
            answers.Add(($"{path} user={userId is not null} country={country}", expected,
                await GetAsync(path, userId: userId, country: country)));

        foreach (var viewer in new Guid?[] { null, stranger, _seller.Id })
        {
            await Ask("market/status", userId: viewer);
            await Ask("market/products", userId: viewer);
            await Ask("market/products?page=2&pageSize=1&sortBy=price&sortOrder=desc", userId: viewer);
            await Ask($"market/products?{search}", userId: viewer);
            await Ask(product, userId: viewer);
            await Ask($"{product}?sortBy=approvalTime&page=2&pageSize=1", userId: viewer);
            await Ask(seller, userId: viewer);
            await Ask($"{seller}?page=2&pageSize=2", userId: viewer);

            await Ask("market/products?q=a", HttpStatusCode.BadRequest, viewer);
            await Ask($"market/products?category={_seller.SteamId}", HttpStatusCode.BadRequest, viewer);
            await Ask($"market/products/{_seller.SteamId}", HttpStatusCode.NotFound, viewer);
            await Ask($"market/products/{_productId}", HttpStatusCode.NotFound, viewer);
            await Ask($"market/sellers/{_seller.SteamId}", HttpStatusCode.NotFound, viewer);
            await Ask($"market/sellers/{_seller.Id}", HttpStatusCode.NotFound, viewer);
        }
        answers.AddRange(await SellingRequestsAsync(_seller.Id));
        answers.AddRange(await SellingRequestsAsync(_otherSeller.Id));
        foreach (var path in new[] { "market/status", "market/products", product, seller })
            await Ask(path, HttpStatusCode.Forbidden, country: Banned);
        for (var i = 0; i < 60; i++)
            await GetAsync($"market/products?{search}", "203.0.113.77");
        answers.Add(("over the limit", HttpStatusCode.TooManyRequests, await GetAsync($"market/products?{search}", "203.0.113.77")));

        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db, open: false));
        await Ask("market/status");
        foreach (var path in new[] { "market/products", product, seller })
            await Ask(path, HttpStatusCode.ServiceUnavailable);
        answers.AddRange(await SellingRequestsAsync(_seller.Id, HttpStatusCode.ServiceUnavailable));
        return answers;
    }

    /// <summary>
    /// What only the selling endpoints may say, and only about the caller's own: the item's
    /// number (or the one he sent), Steam's price and the seller's own address. Taken out
    /// field by field, so the same text anywhere else is still found.
    /// </summary>
    private string WithoutOwnFields(string text)
    {
        foreach (var assetId in _ownItems.Concat([OtherSellersItem, UnknownItem]))
            text = text.Replace($"\"assetId\":\"{assetId}\"", string.Empty, StringComparison.Ordinal);
        text = text.Replace("\"assetId\":null", string.Empty, StringComparison.Ordinal)
            .Replace($"\"payoutAddress\":\"{MarketplaceSeed.EthereumAddress}\"", string.Empty, StringComparison.OrdinalIgnoreCase);
        return Regex.Replace(text, "\"steamPrice(Status)?\":(null|\"[^\"]*\")", string.Empty);
    }

    /// <summary>T190 (11) — another seller gets nothing about an item or a listing that is not his, not even that it exists.</summary>
    [Fact]
    public async Task Another_Sellers_Items_And_Listings_Are_Not_Known()
    {
        var own = await SellingRequestsAsync(_seller.Id);
        Assert.All(own, a => Assert.True(a.Answer.Status == HttpStatusCode.OK, $"{a.Name}: {a.Answer.Body}"));
        Assert.All(own, a => Assert.True(Leaks(WithoutOwnFields(a.Answer.All)) is null,
            $"{a.Name}: {Leaks(WithoutOwnFields(a.Answer.All))}\n{a.Answer.All}"));
        Assert.Equal(4, own[0].Answer.Data.GetProperty("items").GetArrayLength());
        Assert.Equal(4, own[1].Answer.Data.GetProperty("items").GetArrayLength());
        Assert.Equal(1, own[2].Answer.Data.GetProperty("items").GetArrayLength());

        var others = await SellingRequestsAsync(_otherSeller.Id);

        Assert.DoesNotContain(others[0].Answer.Body, _ownItems, StringComparer.Ordinal);
        Assert.Equal(0, others[1].Answer.Data.GetProperty("items").GetArrayLength());
        Assert.Equal(0, others[2].Answer.Data.GetProperty("items").GetArrayLength());
        // On sale by somebody else, in nobody's inventory: the same answer.
        Assert.Equal(
            ["ITEM_NOT_IN_INVENTORY"],
            others[3].Answer.Data.GetProperty("results").EnumerateArray()
                .Select(r => (r.GetProperty("reason").GetString(), r.GetProperty("listingId").ValueKind))
                .Distinct().Select(r => r.ValueKind == JsonValueKind.Null ? r.Item1 : "listing named"));
        Assert.Equal("NOT_FOUND", others[4].Answer.Data.GetProperty("results")[0].GetProperty("reason").GetString());
    }

    [Fact]
    public async Task No_Answer_Leads_To_The_Sellers_Steam_Account()
    {
        var answers = await RequestsAsync();

        // The answers really are about this seller.
        Assert.Contains(answers, a => a.Answer.Body.Contains(_sellerPublicId.ToString(), StringComparison.Ordinal)
            && a.Answer.Body.Contains("\"displayName\":\"Zeynep\"", StringComparison.Ordinal));
        Assert.All(answers, a =>
        {
            Assert.True(a.Expected == a.Answer.Status, $"{a.Name}: {a.Answer.Status} {a.Answer.Body}");
            var text = a.Name.StartsWith("market/", StringComparison.Ordinal) || a.Name == "over the limit"
                ? a.Answer.All
                : WithoutOwnFields(a.Answer.All);
            Assert.True(Leaks(text) is not { } found, $"{a.Name}: {Leaks(text)}\n{a.Answer.All}");
        });
    }

    [Fact]
    public async Task Public_Ids_Are_Random_And_Not_The_Internal_Ones()
    {
        var page = (await GetAsync($"market/sellers/{_sellerPublicId}")).Data;

        Assert.Equal(_sellerPublicId, page.GetProperty("seller").GetProperty("sellerId").GetGuid());
        Assert.NotEqual(_seller.Id, _sellerPublicId);
        // Version 4: neither counted up nor made from the time.
        Assert.Equal('4', _sellerPublicId.ToString()[14]);
        Assert.All(page.GetProperty("listings").GetProperty("items").EnumerateArray(),
            l => Assert.Equal('4', l.GetProperty("listingId").GetString()![14]));
    }

    [Fact]
    public async Task Logs_Hold_Neither_The_Search_Text_Nor_A_SteamID()
    {
        var log = new StringWriter();
        var before = Console.Out;
        Console.SetOut(TextWriter.Synchronized(log));
        try
        {
            await RequestsAsync();
            for (var i = 0; i < 11; i++)
                await PostAsync("market/listings", new { networks = new[] { "ETHEREUM" }, items = new[] { new { assetId = OwnItem, price = "50.00" } } }, _seller.Id);
        }
        finally
        {
            Console.SetOut(before);
        }

        var lines = log.ToString().Split('\n').Where(l => l.Contains("/market/", StringComparison.Ordinal)).ToList();
        // Requests and the refusal over the limit were logged, so the check below has something to look at.
        Assert.Contains(lines, l => l.Contains("/api/v1/market/products", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Rate limit exceeded", StringComparison.Ordinal));
        Assert.DoesNotContain("zqxsearch", log.ToString(), StringComparison.OrdinalIgnoreCase);
        // A SteamID the visitor typed into the address himself is the only one a path can hold.
        Assert.DoesNotContain(lines, l => l.Contains(_seller.SteamId, StringComparison.Ordinal)
            && !l.Contains($"/market/products/{_seller.SteamId}", StringComparison.Ordinal)
            && !l.Contains($"/market/sellers/{_seller.SteamId}", StringComparison.Ordinal));
        Assert.DoesNotContain(RawName, log.ToString(), StringComparison.Ordinal);
        // T190 (O7) — the selling endpoints were asked with these numbers. The refusal is looked for:
        // request lines go through the process-wide logger, which a host closing in another test silences.
        Assert.Contains(lines, l => l.Contains("Rate limit exceeded", StringComparison.Ordinal)
            && l.Contains("/api/v1/market/listings", StringComparison.Ordinal));
        Assert.All(_ownItems, id => Assert.DoesNotContain(id, log.ToString(), StringComparison.Ordinal));
        Assert.DoesNotContain(MarketplaceSeed.EthereumAddress, log.ToString(), StringComparison.OrdinalIgnoreCase);
        var certificate = SellingStandIns.Item(OwnItem).AssetProperties[0].StringValue!;
        Assert.DoesNotContain(certificate, log.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Answers_Have_Exactly_The_Documented_Fields()
    {
        string[] seller = ["sellerId", "displayName", "initial", "reputationScore", "completedSaleCount", "averageApprovalSeconds", "deliveryRate"];
        string[] page = ["items", "totalCount", "page", "pageSize"];

        var status = (await GetAsync("market/status")).Data;
        Fields(status, "isOpen", "acceptsNewOrders", "networks", "commissionRate", "approvalTimeoutMinutes",
            "paymentTimeoutMinutes", "deliveryTimeoutMinutes", "listingLifetimeDays", "settlementDays", "minPrice", "maxPrice");
        Fields(status.GetProperty("networks")[0], "network", "acceptsNewOrders");

        var list = (await GetAsync("market/products")).Data;
        Fields(list, "items", "exteriorCounts", "totalCount", "page", "pageSize");
        Fields(list.GetProperty("items")[0], "itemSlug", "name", "exterior", "isStatTrak", "isSouvenir", "rarity",
            "imageUrl", "lowestPrice", "sellerCount");
        Fields(list.GetProperty("exteriorCounts"), nameof(MarketplaceItemExterior.FIELD_TESTED));

        var product = (await GetAsync("market/products/ak-47-redline-field-tested")).Data;
        Fields(product, "product", "cheapestOffer", "offers");
        Fields(product.GetProperty("product"), "itemSlug", "name", "category", "weapon", "exterior", "isStatTrak",
            "isSouvenir", "rarity", "imageUrl", "sellerCount", "wearMin", "wearMax");
        Fields(product.GetProperty("cheapestOffer"), "listingId", "price", "commissionAmount", "network",
            "networkFeeAmount", "totalAmount", "seller");
        Fields(product.GetProperty("cheapestOffer").GetProperty("seller"), seller);
        Fields(product.GetProperty("offers"), page);
        var offer = product.GetProperty("offers").GetProperty("items")[0];
        Fields(offer, "listingId", "price", "seller", "wear", "paintSeed", "phase", "stickers", "sellableNetworks",
            "isCheapest", "isOwn");
        Fields(offer.GetProperty("seller"), seller);
        Assert.Equal("50.00", offer.GetProperty("price").GetString());

        var sellerPage = (await GetAsync($"market/sellers/{_sellerPublicId}")).Data;
        Fields(sellerPage, "seller", "memberSince", "labels", "isOwn", "listings");
        Fields(sellerPage.GetProperty("seller"), seller);
        Fields(sellerPage.GetProperty("listings"), page);
        Fields(sellerPage.GetProperty("listings").GetProperty("items")[0], "listingId", "itemSlug", "name", "exterior",
            "imageUrl", "price", "wear", "sellableNetworks");

        // T190 — the seller's own page.
        var selling = await SellingRequestsAsync(_seller.Id);
        Fields(selling[0].Answer.Data, "blockers", "networks", "remainingListingSlots", "inventoryComplete", "items");
        Fields(selling[0].Answer.Data.GetProperty("networks")[0], "network", "acceptsNewOrders", "payoutAddress",
            "cooldownEndsAt", "newAddressCooldownHours", "minPrice");
        Fields(selling[0].Answer.Data.GetProperty("items")[0], "assetId", "itemSlug", "name", "exterior", "imageUrl",
            "wear", "paintSeed", "phase", "stickers", "unsellableReason", "listingId");
        Fields(selling[1].Answer.Data.GetProperty("items")[0], "assetId", "listingId", "cheapestPrice", "steamPrice", "steamPriceStatus");
        Fields(selling[3].Answer.Data.GetProperty("results")[0], "assetId", "outcome", "listingId", "hiddenReasons",
            "reviewReasons", "reason");
        Fields(selling[4].Answer.Data.GetProperty("results")[0], "listingId", "outcome", "hiddenReasons", "reviewReasons", "reason");
    }

    private static void Fields(JsonElement value, params string[] names) =>
        Assert.Equal(names, value.EnumerateObject().Select(p => p.Name));

    /// <summary>The first thing found that must not be there.</summary>
    private string? Leaks(string text)
    {
        if (Regex.Match(text, @"7656119\d{10}") is { Success: true } steamId)
            return steamId.Value;
        string[] forbidden =
        [
            "steamcommunity.com", "steamId", "assetId", "classId", "instanceId", "userId", "avatar", "steamPrice", "98765",
            "zeynep-raw", "certificate", "C0DEC0DE", "trace-", "4455", "5566", "6677", "tradeoffer",
            MarketplaceSeed.EthereumAddress, _seller.Id.ToString(), _seller.Id.ToString("N"), _productId.ToString(),
        ];
        // Two random ids could hold four of these digits; the numbers are looked for outside ids.
        var withoutIds = Regex.Replace(text, "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}|\"traceId\":\"[^\"]*\"|X-Correlation[^\n]*", "", RegexOptions.IgnoreCase);
        return forbidden.FirstOrDefault(f => (f.All(char.IsAsciiDigit) ? withoutIds : text).Contains(f, StringComparison.OrdinalIgnoreCase));
    }
}
