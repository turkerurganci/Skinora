using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>T190 (10, 11) — who may use MK6, MK7, MK8 and MK12, and the HTTP form of their refusals (07 §13.1, §13.5).</summary>
public class MarketSellingAccessTests : MarketReadTestBase
{
    private const string Item = "88110000001";

    public static TheoryData<string> SellingEndpoints => ["inventory", "price-hints", "publish", "reopen"];

    private readonly SellingStandIns _steam = new();
    private User _seller = null!;

    protected override void Configure(IServiceCollection services) => _steam.Register(services);

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        _seller = await MarketplaceSeed.SellerAsync(context);
        _steam.Items[_seller.Id] = [SellingStandIns.Item(Item)];
    }

    private Task<Answer> AskAsync(string endpoint, Guid? userId, string price = "50.00") => endpoint switch
    {
        "inventory" => GetAsync("market/sell/inventory?refresh=true", userId: userId),
        "price-hints" => PostAsync("market/sell/price-hints", new { assetIds = new[] { Item } }, userId),
        "publish" => PostAsync(
            "market/listings", new { networks = new[] { "ETHEREUM" }, items = new[] { new { assetId = Item, price } } }, userId),
        _ => PostAsync("market/listings/reopen", new { listingIds = new[] { Guid.NewGuid() } }, userId),
    };

    /// <summary>Criterion 10, and O5: the refusal comes before Steam, and no row is written.</summary>
    [Theory]
    [MemberData(nameof(SellingEndpoints))]
    public async Task Only_A_Signed_In_Unsuspended_User_Of_An_Open_Marketplace_Is_Served(string endpoint)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(endpoint, null)).Status);

        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db, open: false));
        var closed = await AskAsync(endpoint, _seller.Id);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "MARKETPLACE_CLOSED"), (closed.Status, closed.ErrorCode));

        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db));
        await ChangeAsync(db => db.Set<User>().Where(u => u.Id == _seller.Id).ExecuteUpdateAsync(
            s => s.SetProperty(u => u.IsSuspended, true).SetProperty(u => u.SuspendedAt, DateTime.UtcNow)));
        var suspended = await AskAsync(endpoint, _seller.Id);
        Assert.Equal((HttpStatusCode.Forbidden, "ACCOUNT_SUSPENDED"), (suspended.Status, suspended.ErrorCode));

        await ChangeAsync(db => db.Set<User>().Where(u => u.Id == _seller.Id).ExecuteUpdateAsync(
            s => s.SetProperty(u => u.IsSuspended, false).SetProperty(u => u.SuspendedAt, (DateTime?)null)
                .SetProperty(u => u.IsDeactivated, true).SetProperty(u => u.DeactivatedAt, DateTime.UtcNow)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(endpoint, _seller.Id)).Status);

        Assert.Equal(0, _steam.Reads);
        Assert.Equal(0, await Context.Set<MarketplaceListing>().CountAsync());
        Assert.Equal(0, await Context.Set<MarketplaceProduct>().CountAsync());
        Assert.All([closed, suspended], a => Assert.Contains("no-store", a.Headers["Cache-Control"], StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Seller_Looks_Publishes_And_Asks_Again()
    {
        var page = await AskAsync("inventory", _seller.Id);
        Assert.Equal(Item, page.Data.GetProperty("items")[0].GetProperty("assetId").GetString());
        Assert.Contains("no-store", page.Headers["Cache-Control"], StringComparison.Ordinal);

        var published = (await AskAsync("publish", _seller.Id)).Data.GetProperty("results")[0];
        Assert.Equal("PUBLISHED", published.GetProperty("outcome").GetString());
        var again = (await AskAsync("publish", _seller.Id)).Data.GetProperty("results")[0];
        Assert.Equal(
            ("ITEM_ALREADY_LISTED", published.GetProperty("listingId").GetGuid()),
            (again.GetProperty("reason").GetString(), again.GetProperty("listingId").GetGuid()));

        // Everybody sees it.
        var slug = (await GetAsync("market/products")).Data.GetProperty("items")[0].GetProperty("itemSlug").GetString();
        Assert.Equal("ak-47-redline-field-tested", slug);
    }

    [Theory]
    [InlineData("50.005")]
    [InlineData("50,00")]
    public async Task A_Broken_Price_Is_400(string price)
    {
        var answer = await AskAsync("publish", _seller.Id, price);

        Assert.Equal((HttpStatusCode.BadRequest, "VALIDATION_ERROR"), (answer.Status, answer.ErrorCode));
        Assert.Equal(0, await Context.Set<MarketplaceListing>().CountAsync());
    }

    [Theory]
    [InlineData(MarketReadRefusalReason.Busy, HttpStatusCode.ServiceUnavailable, "MARKET_BUSY")]
    [InlineData(MarketReadRefusalReason.LimitReached, HttpStatusCode.TooManyRequests, "RATE_LIMIT_EXCEEDED")]
    public async Task No_Place_For_The_Read_Says_When_To_Try_Again(
        MarketReadRefusalReason reason, HttpStatusCode status, string code)
    {
        _steam.Answer = MarketRead<SellerInventory>.Refused(reason, 17);

        var answer = await AskAsync("publish", _seller.Id);

        Assert.Equal((status, code, "17"), (answer.Status, answer.ErrorCode, answer.Headers["Retry-After"]));
        Assert.Equal(17, JsonDocument.Parse(answer.Body).RootElement
            .GetProperty("error").GetProperty("details").GetProperty("retryAfterSeconds").GetInt32());
    }

    /// <summary>Every code a seller can meet has its HTTP status; the details are 07's.</summary>
    [Fact]
    public async Task A_Blocked_Seller_Gets_The_Documented_Answer()
    {
        var until = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await ChangeAsync(db => db.Set<MarketplaceAccount>().Where(a => a.UserId == _seller.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.SalesBannedUntil, until)));
        var banned = await AskAsync("publish", _seller.Id);
        Assert.Equal((HttpStatusCode.Forbidden, "MARKET_SALES_BANNED"), (banned.Status, banned.ErrorCode));
        Assert.StartsWith("2030-01-01T00:00:00", JsonDocument.Parse(banned.Body).RootElement
            .GetProperty("error").GetProperty("details").GetProperty("bannedUntil").GetString(), StringComparison.Ordinal);

        await ChangeAsync(db => db.Set<MarketplaceAccount>().Where(a => a.UserId == _seller.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.SalesBannedUntil, (DateTime?)null)));
        await ChangeAsync(db => MarketplaceSeed.SetAsync(db, "marketplace.ethereum.enabled", "false"));
        var network = await AskAsync("publish", _seller.Id);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "NETWORK_NOT_SELLABLE"), (network.Status, network.ErrorCode));
        Assert.Contains("\"network\":\"ETHEREUM\"", network.Body, StringComparison.Ordinal);
    }

    /// <summary>07 §13.1: ten requests a minute that may start a Steam read, counted per user.</summary>
    [Fact]
    public async Task The_Eleventh_Steam_Request_Of_A_Minute_Is_Refused()
    {
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.OK, (await AskAsync(i % 2 == 0 ? "inventory" : "reopen", _seller.Id)).Status);

        var refused = await AskAsync("publish", _seller.Id);

        Assert.Equal((HttpStatusCode.TooManyRequests, "RATE_LIMIT_EXCEEDED"), (refused.Status, refused.ErrorCode));
        // The price guide has its own, wider bucket.
        Assert.Equal(HttpStatusCode.OK, (await AskAsync("price-hints", _seller.Id)).Status);
    }
}
