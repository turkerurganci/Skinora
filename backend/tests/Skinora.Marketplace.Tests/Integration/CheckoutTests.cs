using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T193 — the page before "Buy" (MK5, 07 §13.7) and the next offer (11) that both endpoints name.</summary>
public class CheckoutTests : BuyingTestBase
{
    // ---------------- the page ----------------

    [Fact]
    public async Task The_Page_Has_The_Total_Of_Each_Network_And_The_Times()
    {
        await AddTronAsync();
        await using var services = Buying();

        var page = (await CheckoutAsync(services)).Value!;

        Assert.Equal((Offer.Id, "ak-47-redline-field-tested", 412), (page.Listing.ListingId, page.Listing.ItemSlug, page.Listing.PaintSeed));
        Assert.Equal(("50.00", 0.02m, "1.00"), (page.Price, page.CommissionRate, page.CommissionAmount));
        Assert.Equal((30, 60, true), (page.ApprovalTimeoutMinutes, page.PaymentTimeoutMinutes, page.HasTradeUrl));
        Assert.Equal(
        [
            new NetworkQuoteDto("TRON", "1.37", "52.37", true, null, null),
            new NetworkQuoteDto("ETHEREUM", "0.00", "51.00", true, null, null),
        ], page.NetworkQuotes.OrderByDescending(q => q.Network));
        Assert.Empty(page.Blockers);
        Assert.Equal(0, await CountAsync<MarketplaceOrder>());
    }

    [Fact]
    public async Task Only_Networks_On_Which_An_Order_Can_Be_Placed_Are_Offered()
    {
        await AddTronAsync();
        Networks.Down = BlockchainNetwork.TRON;
        await using var services = Buying();

        Assert.Equal("ETHEREUM", Assert.Single((await CheckoutAsync(services)).Value!.NetworkQuotes).Network);
    }

    /// <summary>What the buyer still has to do is told before the click, network by network.</summary>
    [Fact]
    public async Task Missing_And_Waiting_Refund_Addresses_Are_Told()
    {
        await AddTronAsync();
        await ChangeAsync(db => db.Set<UserWalletAddress>()
            .Where(w => w.UserId == Buyer.Id && w.Network == BlockchainNetwork.TRON).ExecuteDeleteAsync());
        await ChangeAsync(db => db.Set<UserWalletAddress>().Where(w => w.UserId == Buyer.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.ChangedAt, Now.AddHours(-23))));
        await ChangeBuyerAsync(u => u.SteamTradeUrl = null);
        await using var services = Buying();

        var page = (await CheckoutAsync(services)).Value!;

        Assert.False(page.HasTradeUrl);
        var quotes = page.NetworkQuotes.ToDictionary(q => q.Network);
        Assert.Equal((true, Now.AddHours(1), null),
            (quotes["ETHEREUM"].HasRefundAddress, quotes["ETHEREUM"].RefundCooldownEndsAt, quotes["ETHEREUM"].NewAddressCooldownHours));
        // Not the first address of the account, so a new one waits.
        Assert.Equal((false, null, 24),
            (quotes["TRON"].HasRefundAddress, quotes["TRON"].RefundCooldownEndsAt, quotes["TRON"].NewAddressCooldownHours));

        await ChangeAsync(db => db.Set<UserWalletAddress>().Where(w => w.UserId == Buyer.Id).ExecuteDeleteAsync());
        Assert.All((await CheckoutAsync(services)).Value!.NetworkQuotes,
            q => Assert.Equal((false, null, null), (q.HasRefundAddress, q.RefundCooldownEndsAt, q.NewAddressCooldownHours)));
    }

    [Fact]
    public async Task What_Stops_The_Buyer_Is_Told_With_The_Page()
    {
        await SaveAsync(Flag(Buyer.Id));
        await ChangeBuyerAsync(u => u.SteamAccountCreatedAt = Now.AddDays(-15).AddSeconds(1));
        await using var services = Buying();

        Assert.Equal(["ACCOUNT_FLAGGED", "STEAM_ACCOUNT_TOO_NEW"],
            (await CheckoutAsync(services)).Value!.Blockers.Select(b => b.Code));
        await ChangeBuyerAsync(u => u.SteamAccountCreatedAt = Now.AddDays(-15));
        Assert.Equal("ACCOUNT_FLAGGED", Assert.Single((await CheckoutAsync(services)).Value!.Blockers).Code);
    }

    [Fact]
    public async Task Own_And_Unknown_Listings_Have_No_Page()
    {
        await using var services = Buying();

        Assert.Equal("OWN_LISTING", (await CheckoutAsync(services, buyerId: Seller.Id)).Refusal?.Code);
        Assert.Equal("LISTING_NOT_FOUND", (await CheckoutAsync(services, Guid.NewGuid())).Refusal?.Code);
    }

    // ---------------- the next offer (criterion 11) ----------------

    /// <summary>Both endpoints, about an offer that has just gone.</summary>
    private async Task<JsonNode?> NextAsync(ServiceProvider services, string total = "51.00", string network = "ETHEREUM")
    {
        var page = await CheckoutAsync(services);
        var order = await BuyAsync(services, Purchase(total: total, network: network));
        Assert.Equal(("LISTING_NOT_AVAILABLE", "LISTING_NOT_AVAILABLE"), (page.Refusal?.Code, order.Refusal?.Code));
        Assert.Empty(Steam.Purchases);
        Assert.Equal((string?)Details(page)!["nextOffer"]?["listingId"], (string?)Details(order)!["nextOffer"]?["listingId"]);
        return Details(order)!["nextOffer"];
    }

    private Task TakeOffSaleAsync() => ChangeOfferAsync(l => (l.Status, l.CloseReason, l.ClosedAt) =
        (MarketplaceListingStatus.CLOSED, MarketplaceListingCloseReason.SELLER_REMOVED, Now));

    /// <summary>The cheapest one that is really on sale, of the same product, and not from somebody who cannot sell to this buyer.</summary>
    [Fact]
    public async Task The_Next_Offer_Is_The_Cheapest_This_Buyer_Can_Really_Order()
    {
        await TakeOffSaleAsync();
        await using var services = Buying();
        Assert.Null(await NextAsync(services));

        var good = await SaveSellerAsync(1);
        var expected = await SaveAsync(OfferOf(good.Id, "101", 60m));
        await SaveAsync(OfferOf(good.Id, "102", 61m));
        // Cheaper, each with something in the way.
        var own = OfferOf(Buyer.Id, "103", 40m);
        await ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE, Buyer.Id);
        await ChangeAsync(db => MakeSellerAsync(db, Buyer));
        await SaveAsync(own);
        var waitedFor = await SaveSellerAsync(2);
        await SaveOtherOrderAsync(waitedFor.Id);
        await SaveAsync(OfferOf(waitedFor.Id, "104", 41m));
        var paused = await SaveSellerAsync(3);
        await ChangeAccountAsync(a => a.IsSelling = false, paused.Id);
        await SaveAsync(OfferOf(paused.Id, "105", 42m));
        await SaveAsync(OfferOf((await SaveSellerAsync(4)).Id, "106", 43m, BlockchainNetwork.TRON));
        var inReview = OfferOf(good.Id, "107", 44m);
        (inReview.Status, inReview.ExpiresAt) = (MarketplaceListingStatus.IN_REVIEW, null);
        await SaveAsync(inReview);
        var other = await SaveAsync(MarketplaceSeed.Product("M4A1-S | Printstream (Minimal Wear)"));
        var otherProduct = OfferOf(good.Id, "108", 45m);
        otherProduct.ProductId = other.Id;
        await SaveAsync(otherProduct);

        var next = await NextAsync(services);

        Assert.Equal($"{expected.Id}", (string?)next!["listingId"]);
        Assert.Equal(("60.00", "61.20", "10.00"),
            ((string?)next["price"], (string?)next["totalAmount"], (string?)next["priceDifference"]));
        Assert.Equal(["listingId", "price", "totalAmount", "priceDifference", "wear", "seller"], next.AsObject().Select(p => p.Key));
        // Shown, not ordered.
        Assert.Equal(1, await CountAsync<MarketplaceOrder>());
    }

    [Fact]
    public async Task A_Cheaper_Next_Offer_Has_A_Negative_Difference()
    {
        await TakeOffSaleAsync();
        await SaveAsync(OfferOf((await SaveSellerAsync(1)).Id, "101", 49.5m));
        await using var services = Buying();

        Assert.Equal("-0.50", (string?)(await NextAsync(services))!["priceDifference"]);
    }

    /// <summary>The total is for the network the buyer chose, when the offer takes it.</summary>
    [Fact]
    public async Task The_Total_Of_The_Next_Offer_Is_On_The_Chosen_Network()
    {
        await AddTronAsync();
        await TakeOffSaleAsync();
        var seller = await SaveSellerAsync(1);
        await SaveAsync(MarketplaceSeed.Address(seller.Id, BlockchainNetwork.TRON, TronPayout, Now.AddDays(-30)));
        await SaveAsync(OfferOf(seller.Id, "101", 60m, BlockchainNetwork.ETHEREUM, BlockchainNetwork.TRON));
        await using var services = Buying();

        Assert.Equal("62.57", (string?)(await NextAsync(services, "52.37", "TRON"))!["totalAmount"]);
        Assert.Equal("61.20", (string?)(await NextAsync(services))!["totalAmount"]);
        Networks.Down = BlockchainNetwork.TRON;
        Assert.Equal("61.20", (string?)(await NextAsync(services, "52.37", "TRON"))!["totalAmount"]);
    }

    /// <summary>
    /// Without a chosen network, or when the offer does not take it, the total is on the
    /// cheapest one (07 §13.7), whichever network comes first.
    /// </summary>
    [Theory]
    [InlineData(1.37, 0, "61.20")]
    [InlineData(0.5, 2, "61.70")]
    public async Task Without_A_Chosen_Network_The_Total_Is_On_The_Cheapest_One(
        decimal tronFee, decimal ethereumFee, string total)
    {
        await AddTronAsync();
        await TakeOffSaleAsync();
        var seller = await SaveSellerAsync(1);
        await SaveAsync(MarketplaceSeed.Address(seller.Id, BlockchainNetwork.TRON, TronPayout, Now.AddDays(-30)));
        await SaveAsync(OfferOf(seller.Id, "101", 60m, BlockchainNetwork.ETHEREUM, BlockchainNetwork.TRON));
        (NetworkFees.Tron, NetworkFees.Ethereum) = (tronFee, ethereumFee);
        await using var services = Buying();

        Assert.Equal(total, (string?)Details(await CheckoutAsync(services))!["nextOffer"]!["totalAmount"]);
    }

    /// <summary>An offer nobody may order now would send the buyer to the next refusal.</summary>
    [Theory]
    [InlineData("banned")]
    [InlineData("open orders")]
    [InlineData("attempts")]
    [InlineData("flagged")]
    [InlineData("new Steam account")]
    public async Task Whoever_Can_Order_Nothing_Is_Offered_Nothing(string what)
    {
        await TakeOffSaleAsync();
        await SaveAsync(OfferOf((await SaveSellerAsync(1)).Id, "101", 60m));
        await using var services = Buying();
        Assert.NotNull(await NextAsync(services));
        switch (what)
        {
            case "banned":
                await ChangeAccountAsync(a => a.BuyerBannedUntil = Now.AddSeconds(1), Buyer.Id);
                break;
            case "open orders":
                for (var i = 0; i < 3; i++) await SavePurchaseAsync(TransactionStatus.SELLER_CONFIRMED);
                break;
            case "attempts":
                BuyMemory.BlockedFor = 1;
                break;
            case "new Steam account":
                await ChangeBuyerAsync(u => u.SteamAccountCreatedAt = Now.AddDays(-15).AddSeconds(1));
                break;
            default:
                await SaveAsync(Flag(Buyer.Id));
                break;
        }

        Assert.Null(await NextAsync(services));
    }

    /// <summary>Steam says the seller has no inventory: no order, but the offer stays on sale (05 §12.9). It is not offered again at once.</summary>
    [Fact]
    public async Task The_Offer_That_Was_Refused_Is_Not_The_Next_One_While_It_Is_Still_On_Sale()
    {
        var next = await SaveAsync(OfferOf((await SaveSellerAsync(1)).Id, "101", 60m));
        await using var services = Buying();
        Steam.Answer = MarketRead<SellerInventory>.Of(SellerInventory.NoInventory(Now));

        var order = await BuyAsync(services);

        Assert.Equal("LISTING_NOT_AVAILABLE", order.Refusal?.Code);
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(Offer.Id)).Status);
        Assert.Equal((string?)Details(order)!["nextOffer"]!["listingId"], $"{next.Id}");
    }

    /// <summary>A reserved offer is told apart only by the order endpoint; the page just says it is gone.</summary>
    [Fact]
    public async Task A_Reserved_Offer_Is_Gone_For_The_Page_And_Taken_For_The_Order()
    {
        var next = await SaveAsync(OfferOf((await SaveSellerAsync(1)).Id, "101", 60m));
        await using var services = Buying();
        Placed(await BuyAsync(services, (await SaveBuyerAsync(1)).Id));

        var page = await CheckoutAsync(services);
        var order = await BuyAsync(services);

        Assert.Equal(("LISTING_NOT_AVAILABLE", "LISTING_TAKEN"), (page.Refusal?.Code, order.Refusal?.Code));
        Assert.Equal((string?)Details(page)!["nextOffer"]!["listingId"], $"{next.Id}");
        Assert.Equal((string?)Details(order)!["nextOffer"]!["listingId"], $"{next.Id}");
    }
}
