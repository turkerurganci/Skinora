using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>
/// Runs when no other test does. Every server of the process shares one logger: another
/// test's server that opens or closes meanwhile takes lines away, also only those of one
/// class, and a leak among them would not be seen.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AloneWithTheLog
{
    public const string Name = "alone with the log";
}

/// <summary>
/// T189 (3, 5, 14) — nothing that could lead to the seller's Steam account leaves
/// the marketplace endpoints: not in an answer, a header, an error or a log line
/// (02 §24.3, 05 §12.11, 07 §13.3). A task that adds a marketplace endpoint adds
/// its requests to <see cref="RequestsAsync"/>.
/// </summary>
[Collection(AloneWithTheLog.Name)]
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
    private User _buyer = null!;
    private User _lateBuyer = null!;
    private MarketplaceListing _listing = null!;

    /// <summary>The one that is bought; the seller's requests are about <see cref="_listing"/>.</summary>
    private MarketplaceListing _offer = null!;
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
            if (i == 0) _offer = _listing;
            _ownItems.Add(_listing.ItemAssetId);
            context.Add(_listing);
        }
        await context.SaveChangesAsync();
        _otherSeller = await MarketplaceSeed.SellerAsync(context, "Other");
        _buyer = await MarketplaceSeed.BuyerAsync(context, "Mehmet");
        _lateBuyer = await MarketplaceSeed.BuyerAsync(context, "Late");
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

    /// <summary>
    /// MK9–MK11, MK13, MK14, MK17 and MK18 (T191), as <see cref="SellingRequestsAsync"/>. MK11
    /// comes last: it takes the listing down.
    /// </summary>
    private async Task<List<(string Name, HttpStatusCode Expected, Answer Answer)>> PanelRequestsAsync(
        Guid userId, HttpStatusCode expected = HttpStatusCode.OK, HttpStatusCode removed = HttpStatusCode.OK)
    {
        var assetIds = string.Join(',', _ownItems.Append(UnknownItem));
        var price = new { listingId = _listing.Id, price = "61.00", expectedPrice = "52.00" };
        return
        [
            ("prices", expected, await SendAsync(
                HttpMethod.Put, "market/listings/prices", new { preview = true, mode = "SET", items = new[] { price } }, userId)),
            ("extend", expected, await PostAsync("market/listings/extend", new { listingIds = new[] { _listing.Id } }, userId)),
            ("selling", HttpStatusCode.OK, await GetAsync("market/selling", userId: userId)),
            ("selling/listings", HttpStatusCode.OK, await GetAsync($"market/selling/listings?assetIds={assetIds}", userId: userId)),
            ("availability", expected, await SendAsync(
                HttpMethod.Put, "market/selling/availability", new { isSelling = true }, userId)),
            ("selling/reopen", expected, await SendAsync(HttpMethod.Post, "market/selling/reopen", null, userId)),
            ("remove", removed, await SendAsync(HttpMethod.Delete, $"market/listings/{_listing.Id}", null, userId)),
        ];
    }

    /// <summary>MK5 and MK19 (T193): the page, every kind of refusal, the order, the same request again, and somebody who came late.</summary>
    private async Task<List<(string Name, HttpStatusCode Expected, Answer Answer)>> BuyingRequestsAsync()
    {
        var checkout = $"market/listings/{_offer.Id}/checkout";
        var answers = new List<(string, HttpStatusCode, Answer)>();

        async Task Look(HttpStatusCode expected, Guid? userId, string? path = null) =>
            answers.Add(($"market/ checkout {expected}", expected, await GetAsync(path ?? checkout, userId: userId)));
        async Task Buy(string what, HttpStatusCode expected, Guid? userId, object body) =>
            answers.Add(($"market/ order {what}", expected, await PostAsync("market/orders", body, userId)));
        object Order(Guid id, string total = "51.00", string network = "ETHEREUM", Guid? listingId = null) => new
        {
            clientRequestId = id,
            listingId = listingId ?? _offer.Id,
            network,
            expectedPrice = "50.00",
            expectedTotal = total,
        };

        await Look(HttpStatusCode.Unauthorized, null);
        await Look(HttpStatusCode.UnprocessableEntity, _seller.Id);
        await Look(HttpStatusCode.NotFound, _buyer.Id, $"market/listings/{Guid.NewGuid()}/checkout");
        await Look(HttpStatusCode.OK, _buyer.Id);
        var id = Guid.NewGuid();
        await Buy("signed out", HttpStatusCode.Unauthorized, null, Order(id));
        await Buy("own", HttpStatusCode.UnprocessableEntity, _seller.Id, Order(id));
        await Buy("unknown", HttpStatusCode.NotFound, _buyer.Id, Order(id, listingId: Guid.NewGuid()));
        await Buy("broken", HttpStatusCode.BadRequest, _buyer.Id, Order(id, network: _seller.SteamId));
        await Buy("network", HttpStatusCode.UnprocessableEntity, _buyer.Id, Order(id, network: "TRON"));
        await Buy("total", HttpStatusCode.Conflict, _buyer.Id, Order(id, total: "1.00"));
        await Buy("placed", HttpStatusCode.Created, _buyer.Id, Order(id));
        await Buy("again", HttpStatusCode.OK, _buyer.Id, Order(id));
        await Buy("same seller", HttpStatusCode.UnprocessableEntity, _buyer.Id, Order(Guid.NewGuid()));
        await Look(HttpStatusCode.Conflict, _lateBuyer.Id);
        await Buy("late", HttpStatusCode.Conflict, _lateBuyer.Id, Order(id));
        return answers;
    }

    /// <summary>MK23 and MK24 (T194): a stranger, the wrong party, the right one, once more, and the other one too late.</summary>
    private async Task<List<(string Name, HttpStatusCode Expected, Answer Answer)>> StoppingRequestsAsync()
    {
        var answers = new List<(string, HttpStatusCode, Answer)>();
        async Task<Guid> OrderAsync(Guid buyerId)
        {
            var order = MarketplaceSeed.Order(_offer, buyerId);
            await ChangeAsync(async db =>
            {
                db.Add(order);
                await db.SaveChangesAsync();
                await db.Set<MarketplaceListing>().Where(l => l.Id == _offer.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(l => l.Status, MarketplaceListingStatus.RESERVED)
                    .SetProperty(l => l.CloseReason, (MarketplaceListingCloseReason?)null)
                    .SetProperty(l => l.ClosedAt, (DateTime?)null)
                    .SetProperty(l => l.ActiveOrderId, order.Id));
            });
            return order.Id;
        }
        async Task Stop(string what, HttpStatusCode expected, Guid orderId, Guid? userId) => answers.Add(
            ($"market/ {what} {expected}", expected,
                await SendAsync(HttpMethod.Post, $"market/orders/{orderId}/{what}", null, userId)));

        await ChangeAsync(db => db.Set<MarketplaceOrder>().Where(o => o.Status == MarketplaceOrderStatus.AWAITING_SELLER)
            .ExecuteDeleteAsync());
        var withdrawn = await OrderAsync(_lateBuyer.Id);
        foreach (var what in new[] { "reject", "withdraw" })
        {
            await Stop(what, HttpStatusCode.Unauthorized, withdrawn, null);
            await Stop(what, HttpStatusCode.NotFound, withdrawn, _otherSeller.Id);
            await Stop(what, HttpStatusCode.Forbidden, withdrawn, what == "reject" ? _lateBuyer.Id : _offer.SellerId);
        }
        await Stop("withdraw", HttpStatusCode.OK, withdrawn, _lateBuyer.Id);
        await Stop("withdraw", HttpStatusCode.OK, withdrawn, _lateBuyer.Id);
        await Stop("reject", HttpStatusCode.Conflict, withdrawn, _offer.SellerId);
        await Stop("reject", HttpStatusCode.OK, await OrderAsync(_lateBuyer.Id), _offer.SellerId);
        return answers;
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
        answers.AddRange(await PanelRequestsAsync(_otherSeller.Id, removed: HttpStatusCode.NotFound));
        answers.AddRange(await BuyingRequestsAsync());
        answers.AddRange(await PanelRequestsAsync(_seller.Id));
        answers.AddRange(await StoppingRequestsAsync());
        foreach (var path in new[] { "market/status", "market/products", product, seller })
            await Ask(path, HttpStatusCode.Forbidden, country: Banned);
        for (var i = 0; i < 60; i++)
            await GetAsync($"market/products?{search}", "203.0.113.77");
        answers.Add(("over the limit", HttpStatusCode.TooManyRequests, await GetAsync($"market/products?{search}", "203.0.113.77")));

        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db, open: false));
        await Ask("market/status");
        foreach (var path in new[] { "market/products", product, seller })
            await Ask(path, HttpStatusCode.ServiceUnavailable);
        await Ask($"market/listings/{_listing.Id}/checkout", HttpStatusCode.ServiceUnavailable, _lateBuyer.Id);
        answers.AddRange(await SellingRequestsAsync(_seller.Id, HttpStatusCode.ServiceUnavailable));
        answers.AddRange(await PanelRequestsAsync(_seller.Id, HttpStatusCode.ServiceUnavailable));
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

    /// <summary>T191 — the same for the panel: the listing is on sale, and he is told it does not exist.</summary>
    [Fact]
    public async Task Another_Sellers_Panel_Does_Not_Know_The_Listing()
    {
        var others = await PanelRequestsAsync(_otherSeller.Id, removed: HttpStatusCode.NotFound);

        Assert.All(others, a => Assert.True(a.Expected == a.Answer.Status, $"{a.Name}: {a.Answer.Body}"));
        var price = others[0].Answer.Data.GetProperty("results")[0];
        Assert.Equal(("NOT_FOUND", JsonValueKind.Null, JsonValueKind.Null), (
            price.GetProperty("reason").GetString(), price.GetProperty("oldPrice").ValueKind, price.GetProperty("newPrice").ValueKind));
        Assert.Equal("NOT_FOUND", others[1].Answer.Data.GetProperty("skipped")[0].GetProperty("reason").GetString());
        Assert.Equal(0, others[2].Answer.Data.GetProperty("listingCount").GetInt32());
        Assert.Equal(0, others[3].Answer.Data.GetProperty("totalCount").GetInt32());
        Assert.All(others, a => Assert.DoesNotContain(_listing.ItemAssetId, a.Answer.All, StringComparison.Ordinal));

        // Nothing of the owner's changed.
        var own = await PanelRequestsAsync(_seller.Id);
        Assert.Equal("CHANGED", own[0].Answer.Data.GetProperty("results")[0].GetProperty("outcome").GetString());
        Assert.Equal(3, own[3].Answer.Data.GetProperty("totalCount").GetInt32());
        Assert.Equal("SELLER_REMOVED", own[6].Answer.Data.GetProperty("closeReason").GetString());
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
        // No other server is there to silence the log (AloneWithTheLog). Should it have a gap
        // all the same, what was written is checked, but proves too little.
        string? missing = null;
        for (var attempt = 0; attempt < LogAttempts; attempt++)
        {
            if (attempt > 0) Restart();
            missing = CheckLog(await LogOfRequestsAsync());
            if (missing is null) return;
        }
        Assert.Fail($"No run was logged as a whole; the last one lacks {missing}.");
    }

    private const int LogAttempts = 3;

    private async Task<string> LogOfRequestsAsync()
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
        return log.ToString();
    }

    /// <returns>
    /// Null when the log reaches from the first requests to the refusal of the last one and
    /// holds every request to the seller's panel; otherwise the first thing it lacks.
    /// </returns>
    private string? CheckLog(string log)
    {
        var lines = log.Split('\n').Where(l => l.Contains("/market/", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain("zqxsearch", log, StringComparison.OrdinalIgnoreCase);
        // A SteamID the visitor typed into the address himself is the only one a path can hold.
        Assert.DoesNotContain(lines, l => l.Contains(_seller.SteamId, StringComparison.Ordinal)
            && !l.Contains($"/market/products/{_seller.SteamId}", StringComparison.Ordinal)
            && !l.Contains($"/market/sellers/{_seller.SteamId}", StringComparison.Ordinal));
        Assert.DoesNotContain(RawName, log, StringComparison.Ordinal);
        // T193 (O7) — nor the buyer's trade link, address or SteamID.
        Assert.All([MarketplaceSeed.BuyerToken, MarketplaceSeed.BuyerRefundAddress, "tradeoffer", _buyer.SteamId, _lateBuyer.SteamId],
            text => Assert.DoesNotContain(text, log, StringComparison.OrdinalIgnoreCase));
        // T190 (O7) — the selling endpoints were asked with these numbers.
        Assert.All(_ownItems, id => Assert.DoesNotContain(id, log, StringComparison.Ordinal));
        Assert.DoesNotContain(MarketplaceSeed.EthereumAddress, log, StringComparison.OrdinalIgnoreCase);
        var certificate = SellingStandIns.Item(OwnItem).AssetProperties[0].StringValue!;
        Assert.DoesNotContain(certificate, log, StringComparison.OrdinalIgnoreCase);

        if (!lines.Any(l => l.Contains("/api/v1/market/products", StringComparison.Ordinal))) return "the first requests";
        // Another seller, the seller, and the seller while the marketplace is closed.
        const int PanelRounds = 3;
        foreach (var (method, path) in new[]
        {
            ("PUT", "listings/prices"), ("POST", "listings/extend"), ("GET", "selling"), ("GET", "selling/listings"),
            ("PUT", "selling/availability"), ("POST", "selling/reopen"), ("DELETE", $"listings/{_listing.Id}"),
        })
        {
            var logged = lines.Count(l => l.Contains($"\"RequestMethod\":\"{method}\"", StringComparison.Ordinal)
                && l.Contains($"\"RequestPath\":\"/api/v1/market/{path}\"", StringComparison.Ordinal)
                && l.Contains("\"StatusCode\":", StringComparison.Ordinal));
            if (logged < PanelRounds) return $"{PanelRounds - logged} x {method} {path}";
        }
        return lines.Any(l => l.Contains("Rate limit exceeded", StringComparison.Ordinal)
            && l.Contains("/api/v1/market/listings", StringComparison.Ordinal)) ? null : "the last refusal";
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

        // T191 — the seller's panel.
        await ChangeAsync(async db =>
        {
            db.Set<MarketplaceAccount>().Single(a => a.UserId == _seller.Id).IsSelling = false;
            var ordered = db.Set<MarketplaceListing>().First(l => l.SellerId == _seller.Id && l.Id != _listing.Id);
            db.Add(MarketplaceSeed.Order(ordered, _otherSeller.Id));
            await Task.CompletedTask;
        });
        var panel = await PanelRequestsAsync(_seller.Id);
        string[] reason = ["code", "until", "count", "conditions", "canReopen"];
        Fields(panel[0].Answer.Data, "results");
        Fields(panel[0].Answer.Data.GetProperty("results")[0], "listingId", "outcome", "oldPrice", "newPrice", "reason");
        Fields(panel[1].Answer.Data, "extendedCount", "expiresAt", "skipped");
        var overview = panel[2].Answer.Data;
        Fields(overview, "isSelling", "hiddenReasons", "pendingOrders", "listedValue", "awaitingSettlementTotal",
            "averageApprovalSeconds", "reputationScore", "hasExternalNotificationChannel", "listingCount",
            "listingCountByNetwork", "openOrderCount");
        Fields(overview.GetProperty("hiddenReasons")[0], reason);
        Fields(overview.GetProperty("pendingOrders")[0], "orderId", "number", "itemName", "approvalRemainingSeconds");
        Fields(overview.GetProperty("listingCountByNetwork")[0], "network", "count");
        Fields(panel[3].Answer.Data, page);
        Fields(panel[3].Answer.Data.GetProperty("items")[0], "listingId", "assetId", "itemSlug", "name", "exterior",
            "imageUrl", "wear", "status", "isCheapest", "hiddenReasons", "closeReason", "closeNote", "canReopen", "price",
            "cheapestOtherPrice", "expiresAt", "networks", "activeOrderId");
        Fields(panel[4].Answer.Data, "isSelling", "hiddenReasons");
        Fields(panel[5].Answer.Data, "visibleCount", "hiddenReasons");
        Fields(panel[6].Answer.Data, "status", "closeReason");
    }

    /// <summary>T193 — 07 §13.7 MK5, MK19 (the body is MK21's) and <c>nextOffer</c>.</summary>
    [Fact]
    public async Task Buying_Answers_Have_Exactly_The_Documented_Fields()
    {
        string[] seller = ["sellerId", "displayName", "initial", "reputationScore", "completedSaleCount", "averageApprovalSeconds", "deliveryRate"];
        var answers = await BuyingRequestsAsync();
        Assert.All(answers, a => Assert.True(a.Expected == a.Answer.Status, $"{a.Name}: {a.Answer.Status} {a.Answer.Body}"));
        Answer Of(string name) => answers.First(a => a.Name == $"market/ {name}").Answer;

        var page = Of("checkout OK").Data;
        Fields(page, "listing", "price", "commissionRate", "commissionAmount", "networkQuotes", "hasTradeUrl",
            "approvalTimeoutMinutes", "paymentTimeoutMinutes", "blockers");
        Fields(page.GetProperty("listing"), "listingId", "itemSlug", "name", "exterior", "imageUrl", "wear", "paintSeed",
            "phase", "stickers", "seller");
        Fields(page.GetProperty("listing").GetProperty("seller"), seller);
        Fields(page.GetProperty("networkQuotes")[0], "network", "networkFeeAmount", "totalAmount", "hasRefundAddress",
            "refundCooldownEndsAt", "newAddressCooldownHours");
        Assert.Equal("51.00", page.GetProperty("networkQuotes")[0].GetProperty("totalAmount").GetString());

        foreach (var name in new[] { "order placed", "order again" })
        {
            var order = Of(name).Data;
            Fields(order, "orderId", "number", "role", "stage", "remainingSeconds", "isFrozen", "isExtended",
                "approvalTimeoutMinutes", "paymentTimeoutMinutes", "deliveryTimeoutMinutes", "item", "counterparty", "price",
                "commissionAmount", "networkFeeAmount", "totalAmount", "network", "sellerReceives", "listing", "closing",
                "nextOffer", "payoutState", "refundState", "paymentNotices", "remainingWithdrawals", "actions", "log", "createdAt");
            Fields(order.GetProperty("item"), "itemSlug", "name", "exterior", "imageUrl", "wear", "paintSeed", "phase", "stickers");
            Fields(order.GetProperty("counterparty"), "sellerId", "displayName", "initial", "reputationScore");
            Fields(order.GetProperty("log")[0], "code", "at", "txHash");
            Assert.Equal(_sellerPublicId, order.GetProperty("counterparty").GetProperty("sellerId").GetGuid());
        }

        foreach (var name in new[] { "checkout Conflict", "order late" })
        {
            var details = JsonDocument.Parse(Of(name).Body).RootElement.GetProperty("error").GetProperty("details");
            Fields(details, "nextOffer");
            Fields(details.GetProperty("nextOffer"), "listingId", "price", "totalAmount", "priceDifference", "wear", "seller");
            Fields(details.GetProperty("nextOffer").GetProperty("seller"), seller);
        }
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
            // T193 — the buyer's own do not go out either (07 §13.7).
            MarketplaceSeed.BuyerRefundAddress, MarketplaceSeed.BuyerToken, _buyer.Id.ToString(), _lateBuyer.Id.ToString(),
        ];
        // Two random ids could hold four of these digits; the numbers are looked for outside ids,
        // and outside an order's random number and the parts of a second.
        var withoutIds = Regex.Replace(text, "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}|\"traceId\":\"[^\"]*\"|X-Correlation[^\n]*|\"number\":\"SK-[0-9]+\"|\\.[0-9]+Z\"", "", RegexOptions.IgnoreCase);
        return forbidden.FirstOrDefault(f => (f.All(char.IsAsciiDigit) ? withoutIds : text).Contains(f, StringComparison.OrdinalIgnoreCase));
    }
}
