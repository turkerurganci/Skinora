using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>T193 (10, 12) — who may use MK5 and MK19, and the HTTP form of their answers (07 §13.1, §13.7).</summary>
public class MarketBuyingAccessTests : MarketReadTestBase
{
    private readonly SellingStandIns _steam = new();
    private User _seller = null!;
    private User _buyer = null!;
    private MarketplaceListing _listing = null!;

    protected override void Configure(IServiceCollection services) => _steam.Register(services);

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        _seller = await MarketplaceSeed.SellerAsync(context);
        _buyer = await MarketplaceSeed.BuyerAsync(context);
        var product = MarketplaceSeed.Product();
        _listing = MarketplaceSeed.Listing(_seller, product);
        context.AddRange(product, _listing);
        await context.SaveChangesAsync();
        _steam.Items[_seller.Id] = [SellingStandIns.Item(_listing.ItemAssetId)];
    }

    private Task<Answer> LookAsync(Guid? userId) => GetAsync($"market/listings/{_listing.Id}/checkout", userId: userId);

    private Task<Answer> BuyAsync(Guid? userId, Guid? id = null, string total = "51.00") => PostAsync("market/orders", new
    {
        clientRequestId = id ?? Guid.NewGuid(),
        listingId = _listing.Id,
        network = "ETHEREUM",
        expectedPrice = "50.00",
        expectedTotal = total,
    }, userId);

    /// <summary>Criterion 10, and O5: the refusal comes before Steam, and no row is written.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_A_Signed_In_Unsuspended_User_Of_An_Open_Marketplace_Is_Served(bool page)
    {
        Task<Answer> Ask(Guid? userId) => page ? LookAsync(userId) : BuyAsync(userId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Ask(null)).Status);

        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db, open: false));
        var closed = await Ask(_buyer.Id);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "MARKETPLACE_CLOSED"), (closed.Status, closed.ErrorCode));

        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db));
        await ChangeBuyerAsync(suspended: true, deactivated: false);
        var suspended = await Ask(_buyer.Id);
        Assert.Equal((HttpStatusCode.Forbidden, "ACCOUNT_SUSPENDED"), (suspended.Status, suspended.ErrorCode));

        await ChangeBuyerAsync(suspended: false, deactivated: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Ask(_buyer.Id)).Status);

        Assert.Equal((0, 0), (_steam.Reads, await Context.Set<MarketplaceOrder>().CountAsync()));
        Assert.All([closed, suspended], a => Assert.Contains("no-store", a.Headers["Cache-Control"], StringComparison.Ordinal));
        await ChangeBuyerAsync(suspended: false, deactivated: false);
        Assert.Equal(page ? HttpStatusCode.OK : HttpStatusCode.Created, (await Ask(_buyer.Id)).Status);
    }

    private Task ChangeBuyerAsync(bool suspended, bool deactivated) => ChangeAsync(db => db.Set<User>()
        .Where(u => u.Id == _buyer.Id).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.IsSuspended, suspended).SetProperty(u => u.SuspendedAt, suspended ? DateTime.UtcNow : null)
            .SetProperty(u => u.IsDeactivated, deactivated).SetProperty(u => u.DeactivatedAt, deactivated ? DateTime.UtcNow : null)));

    [Fact]
    public async Task A_Buyer_Looks_Orders_And_Asks_Again()
    {
        var page = await LookAsync(_buyer.Id);
        var total = page.Data.GetProperty("networkQuotes")[0].GetProperty("totalAmount").GetString()!;
        var id = Guid.NewGuid();

        var placed = await BuyAsync(_buyer.Id, id, total);

        Assert.Equal(HttpStatusCode.Created, placed.Status);
        var orderId = placed.Data.GetProperty("orderId").GetGuid();
        Assert.Equal($"/api/v1/market/orders/{orderId}", placed.Headers["Location"]);
        Assert.Equal((total, "AWAITING_SELLER", 30), (placed.Data.GetProperty("totalAmount").GetString(),
            placed.Data.GetProperty("stage").GetString(), placed.Data.GetProperty("approvalTimeoutMinutes").GetInt32()));
        var again = await BuyAsync(_buyer.Id, id, total);
        Assert.Equal((HttpStatusCode.OK, orderId), (again.Status, again.Data.GetProperty("orderId").GetGuid()));
        Assert.False(again.Headers.ContainsKey("Location"));
        Assert.All([page, placed, again], a => Assert.Contains("no-store", a.Headers["Cache-Control"], StringComparison.Ordinal));
        Assert.Equal(1, await Context.Set<MarketplaceOrder>().CountAsync());

        // 03 §13.1 — what goes out to the seller does not say who buys.
        var sent = Assert.Single(await Context.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.EventType.Contains("MarketplaceOrderCreated")).ToListAsync());
        Assert.Contains(orderId.ToString(), sent.Payload, StringComparison.Ordinal);
        Assert.All([_buyer.Id.ToString(), _buyer.SteamId, MarketplaceSeed.BuyerRefundAddress, MarketplaceSeed.BuyerToken],
            text => Assert.DoesNotContain(text, sent.Payload, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>⚠ PARA — an amount is text with at most two decimals; nothing is guessed.</summary>
    /// <param name="isRequest">False: the framework itself turns it down, in its own form, as on every endpoint.</param>
    [Theory]
    [InlineData("""{"clientRequestId":"ID","listingId":"LISTING","network":"ETHEREUM","expectedPrice":50.00,"expectedTotal":51.00}""", false)]
    [InlineData("""{"clientRequestId":"ID","listingId":"LISTING","network":"ETHEREUM","expectedPrice":"50.00","expectedTotal":"51.000"}""")]
    [InlineData("""{"clientRequestId":"ID","listingId":"LISTING","network":"ETHEREUM","expectedPrice":"50,00","expectedTotal":"51,00"}""")]
    [InlineData("""{"clientRequestId":"not an id","listingId":"LISTING","network":"ETHEREUM","expectedPrice":"50.00","expectedTotal":"51.00"}""", false)]
    [InlineData("""{"listingId":"LISTING","network":"ETHEREUM","expectedPrice":"50.00","expectedTotal":"51.00"}""")]
    [InlineData("""{"clientRequestId":"ID","listingId":"LISTING","network":0,"expectedPrice":"50.00","expectedTotal":"51.00"}""", false)]
    [InlineData("null")]
    public async Task A_Request_That_Cannot_Be_Read_Is_400(string body, bool isRequest = true)
    {
        var json = JsonDocument.Parse(body.Replace("\"ID\"", $"\"{Guid.NewGuid()}\"", StringComparison.Ordinal)
            .Replace("LISTING", _listing.Id.ToString(), StringComparison.Ordinal)).RootElement;

        var answer = await PostAsync("market/orders", json, _buyer.Id);

        Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
        if (isRequest) Assert.Equal("VALIDATION_ERROR", answer.ErrorCode);
        Assert.Equal(0, await Context.Set<MarketplaceOrder>().CountAsync());
    }

    [Theory]
    [InlineData(MarketReadRefusalReason.Busy, HttpStatusCode.ServiceUnavailable, "MARKET_BUSY")]
    [InlineData(MarketReadRefusalReason.LimitReached, HttpStatusCode.TooManyRequests, "RATE_LIMIT_EXCEEDED")]
    public async Task No_Place_For_The_Read_Says_When_To_Try_Again(
        MarketReadRefusalReason reason, HttpStatusCode status, string code)
    {
        _steam.Answer = MarketRead<SellerInventory>.Refused(reason, 17);

        var answer = await BuyAsync(_buyer.Id);

        Assert.Equal((status, code, "17"), (answer.Status, answer.ErrorCode, answer.Headers["Retry-After"]));
        Assert.Equal(17, Details(answer).GetProperty("retryAfterSeconds").GetInt32());
    }

    [Fact]
    public async Task A_New_Total_Comes_With_The_Refusal()
    {
        var answer = await BuyAsync(_buyer.Id, total: "50.99");

        Assert.Equal((HttpStatusCode.Conflict, "ORDER_TOTAL_CHANGED"), (answer.Status, answer.ErrorCode));
        Assert.Equal("""{"price":"50.00","commissionRate":0.02,"commissionAmount":"1.00","networkFeeAmount":"0.00","totalAmount":"51.00"}""",
            Details(answer).GetRawText());
    }

    /// <summary>07 §13.1: ten requests a minute that may start a Steam read, counted per user; looking is not one of them.</summary>
    [Fact]
    public async Task The_Eleventh_Order_Of_A_Minute_Is_Refused()
    {
        for (var i = 0; i < 10; i++)
            Assert.Equal("ORDER_TOTAL_CHANGED", (await BuyAsync(_buyer.Id, total: "1.00")).ErrorCode);

        var refused = await BuyAsync(_buyer.Id);

        Assert.Equal((HttpStatusCode.TooManyRequests, "RATE_LIMIT_EXCEEDED"), (refused.Status, refused.ErrorCode));
        Assert.Equal(HttpStatusCode.OK, (await LookAsync(_buyer.Id)).Status);
    }

    private static JsonElement Details(Answer answer) =>
        JsonDocument.Parse(answer.Body).RootElement.GetProperty("error").GetProperty("details");
}
