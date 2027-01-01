using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>T192 (6, 7) — who may use AD53–AD59, their HTTP form (07 §13.8), and what they leave in the log.</summary>
public class AdminMarketAccessTests : MarketReadTestBase
{
    private const string Reason = "zqxreason: not a realistic price.";
    private const string RawName = "Zeynep 76561198001899997";

    public static TheoryData<string> Endpoints7 =>
        ["listing-reviews", "seller-reviews", "listings", "approve", "reject", "decide", "remove"];

    private User _seller = null!;
    private User _admin = null!;
    private MarketplaceListing _waiting = null!;
    private MarketplaceListing _onSale = null!;
    private MarketplaceReview _review = null!;
    private MarketplaceReview _sellerReview = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        _seller = await MarketplaceSeed.SellerAsync(context, RawName);
        _admin = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198001899996",
            SteamDisplayName = "admin-name",
            TosAcceptedVersion = "1.0",
            TosAcceptedAt = DateTime.UtcNow,
            AgeConfirmedAt = DateTime.UtcNow,
        };
        var product = MarketplaceSeed.Product();
        _onSale = MarketplaceSeed.Listing(_seller, product);
        _waiting = MarketplaceSeed.Listing(_seller, product, change: l =>
            (l.Status, l.ExpiresAt, l.PublishedAt) = (MarketplaceListingStatus.IN_REVIEW, null, null));
        _review = new MarketplaceReview
        {
            Id = Guid.NewGuid(),
            SellerId = _seller.Id,
            ListingId = _waiting.Id,
            Reasons = MarketplaceReviewReason.PRICE_ABOVE,
            Status = MarketplaceReviewStatus.PENDING,
            PriceAtOpen = 50m,
            SteamPriceAtOpen = 20m,
        };
        _sellerReview = MarketplaceSeed.SellerReview(_seller.Id);
        context.AddRange(_admin, product, _onSale, _waiting, _review, _sellerReview);
        await context.SaveChangesAsync();
        await context.Set<MarketplaceAccount>().Where(a => a.UserId == _seller.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ActiveSellerReviewId, _sellerReview.Id));
    }

    /// <summary>Only the wait for a seller's row is short, so that the 503 does not take half a minute.</summary>
    protected override void Configure(IServiceCollection services) =>
        services.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(new ShortWait(ShortWait.AccountLock)));

    private static bool Decides(string endpoint) => endpoint is "approve" or "reject" or "decide" or "remove";

    private Task<Answer> AskAsync(string endpoint, Guid? userId, string? note = Reason) => endpoint switch
    {
        "approve" => PostAsync($"admin/market/listing-reviews/{_review.Id}/approve", new { expectedPrice = "50.00", note }, userId),
        "reject" => PostAsync($"admin/market/listing-reviews/{_review.Id}/reject", new { note }, userId),
        "decide" => PostAsync($"admin/market/seller-reviews/{_sellerReview.Id}/decide", new { decision = "REJECT", note }, userId),
        "remove" => PostAsync($"admin/market/listings/{_onSale.Id}/remove", new { note }, userId),
        _ => GetAsync("admin/market/" + endpoint, userId: userId),
    };

    private async Task AssertNothingWrittenAsync()
    {
        await using var db = CreateContext();
        Assert.Equal(2, await db.Set<MarketplaceReview>().CountAsync(r => r.Status == MarketplaceReviewStatus.PENDING));
        Assert.Equal(1, await db.Set<MarketplaceListing>().CountAsync(l => l.Status == MarketplaceListingStatus.ACTIVE));
        Assert.Equal(0, await db.Set<AuditLog>().CountAsync(a => a.EntityType.StartsWith("Marketplace")));
        Assert.Equal(0, await db.OutboxMessages.CountAsync());
    }

    [Theory]
    [MemberData(nameof(Endpoints7))]
    public async Task Only_An_Unsuspended_Admin_With_The_Permission_Is_Served(string endpoint)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(endpoint, null)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await AskAsync(endpoint, _admin.Id)).Status);
        Permissions = ["MANAGE_FLAGS", "MANAGE_SETTINGS", "MANAGE_MARKET"]; // seeing the screen is its own permission
        Assert.Equal(HttpStatusCode.Forbidden, (await AskAsync(endpoint, _admin.Id)).Status);
        if (Decides(endpoint))
        {
            Permissions = ["VIEW_MARKET"];
            Assert.Equal(HttpStatusCode.Forbidden, (await AskAsync(endpoint, _admin.Id)).Status);
        }

        // The token still says he may.
        Permissions = Decides(endpoint) ? ["VIEW_MARKET", "MANAGE_MARKET"] : ["VIEW_MARKET"];
        await ChangeAsync(db => db.Set<User>().Where(u => u.Id == _admin.Id).ExecuteUpdateAsync(
            s => s.SetProperty(u => u.IsSuspended, true).SetProperty(u => u.SuspendedAt, DateTime.UtcNow)));
        var suspended = await AskAsync(endpoint, _admin.Id);
        Assert.Equal((HttpStatusCode.Forbidden, "ACCOUNT_SUSPENDED"), (suspended.Status, suspended.ErrorCode));
        await ChangeAsync(db => db.Set<User>().Where(u => u.Id == _admin.Id).ExecuteUpdateAsync(
            s => s.SetProperty(u => u.IsSuspended, false).SetProperty(u => u.SuspendedAt, (DateTime?)null)
                .SetProperty(u => u.IsDeactivated, true).SetProperty(u => u.DeactivatedAt, DateTime.UtcNow)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(endpoint, _admin.Id)).Status);
        await AssertNothingWrittenAsync();

        // And with the marketplace closed (04 §8.13).
        await ChangeAsync(db => db.Set<User>().Where(u => u.Id == _admin.Id).ExecuteUpdateAsync(
            s => s.SetProperty(u => u.IsDeactivated, false).SetProperty(u => u.DeactivatedAt, (DateTime?)null)));
        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db, open: false));
        var served = await AskAsync(endpoint, _admin.Id);
        Assert.True(served.Status == HttpStatusCode.OK, served.Body);
        Assert.Contains("no-store", served.Headers["Cache-Control"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("reject")]
    [InlineData("decide")]
    [InlineData("remove")]
    public async Task Without_A_Reason_It_Is_400(string endpoint)
    {
        Permissions = ["VIEW_MARKET", "MANAGE_MARKET"];
        foreach (var note in new[] { null, "", "               ", "too short", new string('a', 501) })
        {
            var answer = await AskAsync(endpoint, _admin.Id, note);
            Assert.Equal((HttpStatusCode.BadRequest, "VALIDATION_ERROR"), (answer.Status, answer.ErrorCode));
        }
        await AssertNothingWrittenAsync();
    }

    [Fact]
    public async Task Every_Refusal_Has_Its_Documented_Status()
    {
        Permissions = ["VIEW_MARKET", "MANAGE_MARKET"];
        async Task ExpectAsync(HttpStatusCode status, string code, string path, object body)
        {
            var answer = await PostAsync("admin/market/" + path, body, _admin.Id);
            Assert.True((status, code) == (answer.Status, answer.ErrorCode), $"{path}: {answer.Status} {answer.Body}");
        }
        var review = $"listing-reviews/{_review.Id}";
        var note = new { note = Reason };

        await ExpectAsync(HttpStatusCode.NotFound, "REVIEW_NOT_FOUND", $"listing-reviews/{Guid.NewGuid()}/reject", note);
        await ExpectAsync(HttpStatusCode.NotFound, "REVIEW_NOT_FOUND", $"seller-reviews/{_review.Id}/decide", new { decision = "APPROVE" });
        await ExpectAsync(HttpStatusCode.NotFound, "LISTING_NOT_FOUND", $"listings/{Guid.NewGuid()}/remove", note);
        await ExpectAsync(HttpStatusCode.BadRequest, "VALIDATION_ERROR", $"{review}/approve", new { });
        await ExpectAsync(HttpStatusCode.Conflict, "REVIEW_PRICE_CHANGED", $"{review}/approve", new { expectedPrice = "49.00" });
        Assert.Equal(HttpStatusCode.OK, (await AskAsync("reject", _admin.Id)).Status);
        await ExpectAsync(HttpStatusCode.Conflict, "REVIEW_NOT_PENDING", $"{review}/approve", new { expectedPrice = "50.00" });
        await ExpectAsync(HttpStatusCode.Conflict, "LISTING_ALREADY_CLOSED", $"listings/{_waiting.Id}/remove", note);

        foreach (var path in new[] { "listing-reviews?status=OPEN", "seller-reviews?status=1", "listings?status=open", "listings?network=X" })
        {
            var answer = await GetAsync("admin/market/" + path, userId: _admin.Id);
            Assert.Equal((HttpStatusCode.BadRequest, "VALIDATION_ERROR"), (answer.Status, answer.ErrorCode));
        }
    }

    /// <summary>07 §13.8: 503 with the time to wait, in the header and in the body.</summary>
    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("decide")]
    [InlineData("remove")]
    public async Task A_Seller_Whose_Row_Is_Held_Is_503_With_Retry_After(string endpoint)
    {
        Permissions = ["VIEW_MARKET", "MANAGE_MARKET"];
        await using (var holder = CreateContext())
        {
            await using var held = await holder.Database.BeginTransactionAsync();
            await holder.Set<MarketplaceAccount>().Where(a => a.UserId == _seller.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.LockedAt, DateTime.UtcNow));

            var answer = await AskAsync(endpoint, _admin.Id);

            Assert.Equal((HttpStatusCode.ServiceUnavailable, "MARKET_BUSY"), (answer.Status, answer.ErrorCode));
            Assert.Equal("5", answer.Headers["Retry-After"]);
            Assert.Equal(5, JsonDocument.Parse(answer.Body).RootElement
                .GetProperty("error").GetProperty("details").GetProperty("retryAfterSeconds").GetInt32());
        }
        await AssertNothingWrittenAsync();
    }

    [Fact]
    public async Task Answers_Have_Exactly_The_Documented_Fields()
    {
        Permissions = ["VIEW_MARKET", "MANAGE_MARKET"];
        string[] seller = ["userId", "steamId", "displayName", "avatarUrl"];

        var reviews = (await AskAsync("listing-reviews", _admin.Id)).Data;
        Fields(reviews, "items", "totalCount", "page", "pageSize");
        var review = reviews.GetProperty("items")[0];
        Fields(review, "reviewId", "status", "listing", "seller", "price", "steamPrice", "deviationRatio", "reasons",
            "previousRemovals", "waitingSeconds", "decidedAt", "note");
        Fields(review.GetProperty("listing"), "listingId", "itemName", "imageUrl", "wear", "status", "activeOrderId");
        Fields(review.GetProperty("seller"), seller);
        // Admins see who it is (07 §13.8).
        Assert.Equal((_seller.SteamId, RawName),
            (review.GetProperty("seller").GetProperty("steamId").GetString(), review.GetProperty("seller").GetProperty("displayName").GetString()));

        Fields((await AskAsync("seller-reviews", _admin.Id)).Data.GetProperty("items")[0], "reviewId", "status", "seller",
            "p2pOrderCount", "p2pAmount", "marketOrderCount", "marketAmount", "thresholdCount", "thresholdAmount",
            "hiddenListingCount", "closedOrderCount", "openedAt", "decidedAt", "note");
        Fields((await AskAsync("listings", _admin.Id)).Data.GetProperty("items")[0], "listingId", "itemName", "imageUrl",
            "wear", "seller", "price", "networks", "status", "closeReason", "pendingCloseReason", "hiddenReasons",
            "publishedAt", "expiresAt", "activeOrderId");
        Fields((await AskAsync("approve", _admin.Id)).Data, "reviewId", "status", "decidedAt", "decidedByAdminId", "note",
            "listingId", "listingStatus", "activeOrderId");
        Fields((await AskAsync("decide", _admin.Id)).Data, "reviewId", "status", "decidedAt", "decidedByAdminId", "note");
        Fields((await AskAsync("remove", _admin.Id)).Data, "status", "activeOrderId");
    }

    private static void Fields(JsonElement value, params string[] names) =>
        Assert.Equal(names, value.EnumerateObject().Select(p => p.Name));

    /// <summary>
    /// With the production services: one audit row and one outbox row for each decision. The
    /// seller's message holds the reason only where 04 §8.13 shows it to him, and never the admin.
    /// </summary>
    [Fact]
    public async Task Each_Decision_Leaves_One_Audit_Row_And_One_Message()
    {
        Permissions = ["VIEW_MARKET", "MANAGE_MARKET"];
        foreach (var (endpoint, action, tellsWhy) in new[]
                 {
                     ("reject", AuditAction.MARKETPLACE_LISTING_REJECTED, true),
                     ("decide", AuditAction.MARKETPLACE_SELLER_REVIEW_DECIDED, false),
                     ("remove", AuditAction.MARKETPLACE_LISTING_REMOVED, true),
                 })
        {
            Assert.Equal(HttpStatusCode.OK, (await AskAsync(endpoint, _admin.Id)).Status);
            Assert.Equal(HttpStatusCode.OK, (await AskAsync(endpoint, _admin.Id)).Status);

            await using var db = CreateContext();
            var row = await db.Set<AuditLog>().SingleAsync(a => a.Action == action);
            Assert.Equal((_admin.Id, _seller.Id, Visitor), (row.ActorId, row.UserId, row.IpAddress));
            Assert.Contains("zqxreason", row.NewValue, StringComparison.Ordinal);
            var message = await db.OutboxMessages.OrderByDescending(m => m.CreatedAt).FirstAsync();
            Assert.Equal(tellsWhy, message.Payload.Contains("zqxreason", StringComparison.Ordinal));
            Assert.DoesNotContain(_admin.Id.ToString(), message.Payload, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(_admin.SteamId, message.Payload, StringComparison.Ordinal);
        }
        await using var check = CreateContext();
        Assert.Equal(3, await check.OutboxMessages.CountAsync());
    }

    /// <summary>O7 — neither the search text, a SteamID, a name nor a reason.</summary>
    [Fact]
    public async Task Logs_Hold_No_Search_Text_Person_Or_Reason()
    {
        const int AdminReadLimit = 120;
        Permissions = ["VIEW_MARKET", "MANAGE_MARKET"];
        LimiterStore = LimiterWithoutEnd();
        foreach (var endpoint in Endpoints7) await AskAsync(endpoint, _admin.Id);
        await GetAsync($"admin/market/listings?q={_seller.SteamId}", userId: _admin.Id);
        var last = HttpStatusCode.OK;
        for (var i = 0; i <= AdminReadLimit && last != HttpStatusCode.TooManyRequests; i++)
            last = (await GetAsync("admin/market/listings?q=zqxsearch", userId: _admin.Id)).Status;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);

        // Every request left its line, and the refusal its own; nothing was lost that could have told.
        foreach (var path in new[]
        {
            "listing-reviews", "seller-reviews", "listings", $"listing-reviews/{_review.Id}/approve",
            $"listing-reviews/{_review.Id}/reject", $"seller-reviews/{_sellerReview.Id}/decide", $"listings/{_onSale.Id}/remove",
        })
            Assert.Contains(HostLog.Lines, l => l.Contains($"\"RequestPath\":\"/api/v1/admin/market/{path}\"", StringComparison.Ordinal)
                && l.Contains("\"StatusCode\":", StringComparison.Ordinal));
        Assert.Contains(HostLog.Lines, l => l.Contains("Rate limit exceeded", StringComparison.Ordinal)
            && l.Contains("/admin/market/listings", StringComparison.Ordinal));
        var text = HostLog.Text;
        foreach (var secret in new[] { "zqxsearch", "zqxreason", _seller.SteamId, RawName, _seller.Id.ToString(), _admin.SteamId })
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
    }
}
