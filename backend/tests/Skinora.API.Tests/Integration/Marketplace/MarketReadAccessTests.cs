using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Skinora.API.Monitoring;
using Skinora.API.RateLimiting;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>
/// T189 (6, 8, 9, 11, 12, 13, 14/O5) — who gets an answer from MK1–MK4, and from
/// where: closed marketplace, banned country, stored answers, request limits.
/// </summary>
public class MarketReadAccessTests : MarketReadTestBase
{
    private const string Product = "market/products/ak-47-redline-field-tested";

    private User _seller = null!;
    private string _sellerPage = null!;
    private MarketplaceListing _listing = null!;

    private string[] All => ["market/status", "market/products", Product, _sellerPage];

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        _seller = await MarketplaceSeed.SellerAsync(context);
        var publicId = context.Set<MarketplaceAccount>().Single(a => a.UserId == _seller.Id).PublicId;
        _sellerPage = $"market/sellers/{publicId}";
        var product = MarketplaceSeed.Product();
        _listing = MarketplaceSeed.Listing(_seller, product);
        context.AddRange(product, _listing);
        await context.SaveChangesAsync();
    }

    private Task SetPriceAsync(decimal price) => ChangeAsync(db => db.Set<MarketplaceListing>()
        .Where(l => l.Id == _listing.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.Price, price)));

    private static string LowestPrice(Answer list) =>
        list.Data.GetProperty("items")[0].GetProperty("lowestPrice").GetString()!;

    // ---------------- closed ----------------

    [Fact]
    public async Task Closed_Marketplace_Only_Says_That_It_Is_Closed()
    {
        // Answers are stored while it is still open.
        foreach (var path in All)
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(path)).Status);
        Assert.Equal(4, Redis.Stored.Count);

        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db, open: false));

        foreach (var userId in new Guid?[] { null, _seller.Id })
        {
            var status = await GetAsync("market/status", userId: userId);
            Assert.Equal(HttpStatusCode.OK, status.Status);
            Assert.Equal("""{"isOpen":false}""", status.Data.GetRawText());

            foreach (var path in All[1..].Append("market/products?q=a"))
            {
                var answer = await GetAsync(path, userId: userId);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.Status);
                Assert.Equal("MARKETPLACE_CLOSED", answer.ErrorCode);
                Assert.Equal(JsonValueKind.Null, answer.Data.ValueKind);
                Assert.DoesNotContain("50.00", answer.Body);
                Assert.DoesNotContain("Redline", answer.Body);
            }
        }
    }

    // ---------------- stored answers ----------------

    [Fact]
    public async Task An_Anonymous_Answer_Is_Kept_For_15_Seconds()
    {
        Assert.Equal("50.00", LowestPrice(await GetAsync("market/products?q=redline")));
        await SetPriceAsync(40m);

        // The same question, written differently, from another visitor.
        Assert.Equal("50.00", LowestPrice(await GetAsync("market/products?page=1&unknown=1&q=%20redline%20", "198.51.100.7")));
        // Another question gets its own answer.
        Assert.Equal("40.00", LowestPrice(await GetAsync("market/products?q=ak-47")));

        Assert.All(Redis.Stored, s =>
        {
            Assert.Equal(TimeSpan.FromSeconds(15), s.Value.Lifetime);
            Assert.DoesNotContain("redline", s.Key, StringComparison.OrdinalIgnoreCase);
        });

        Redis.Expire();
        Assert.Equal("40.00", LowestPrice(await GetAsync("market/products?q=redline")));
    }

    [Fact]
    public async Task A_Signed_In_Request_Neither_Takes_Nor_Leaves_A_Stored_Answer()
    {
        foreach (var path in All)
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(path, userId: _seller.Id)).Status);
        Assert.Empty(Redis.Stored);
        Assert.Equal(0, Redis.Reads);

        Assert.False(IsOwn(await GetAsync(Product)));
        await SetPriceAsync(40m);

        var own = await GetAsync(Product, userId: _seller.Id);
        Assert.True(IsOwn(own));
        Assert.Contains("40.00", own.Body);
        Assert.False(IsOwn(await GetAsync(Product, userId: Guid.NewGuid())));
        var anonymous = await GetAsync(Product);
        Assert.False(IsOwn(anonymous));
        Assert.Contains("50.00", anonymous.Body);

        static bool IsOwn(Answer page) =>
            page.Data.GetProperty("offers").GetProperty("items")[0].GetProperty("isOwn").GetBoolean();
    }

    [Fact]
    public async Task Not_Found_Is_Not_Stored()
    {
        Assert.Equal("PRODUCT_NOT_FOUND", (await GetAsync("market/products/none")).ErrorCode);
        Assert.Equal("SELLER_NOT_FOUND", (await GetAsync($"market/sellers/{Guid.NewGuid()}")).ErrorCode);
        Assert.Empty(Redis.Stored);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_Redis_Every_Answer_Comes_From_The_Database(bool connected)
    {
        Redis.Connected = connected;
        Redis.Broken = true;
        LimiterStore = new BrokenStore();

        Assert.Equal("50.00", LowestPrice(await GetAsync("market/products")));
        await SetPriceAsync(40m);
        Assert.Equal("40.00", LowestPrice(await GetAsync("market/products")));

        // The limit still counts, in this process.
        for (var i = 0; i < 58; i++)
            Assert.Equal(HttpStatusCode.OK, (await GetAsync("market/status")).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync("market/status")).Status);
    }

    [Fact]
    public async Task A_Redis_That_Never_Answers_Does_Not_Hold_The_Request()
    {
        Redis.Silent = true;
        foreach (var path in All)
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(path).WaitAsync(TimeSpan.FromSeconds(20))).Status);
        Assert.Equal(4, Redis.Reads);
    }

    /// <summary>An answer left by a build whose answers had other fields.</summary>
    [Fact]
    public async Task A_Stored_Answer_With_Missing_Fields_Is_Not_Used()
    {
        var fresh = new Dictionary<string, string>();
        foreach (var path in All)
            fresh[path] = (await GetAsync(path)).Data.GetRawText();
        Assert.Equal(4, Redis.Stored.Count);
        Assert.All(Redis.Stored.Keys, key => Assert.StartsWith("skinora:market:v1:", key));

        Func<string, string>[] changes =
        [
            _ => "{}",
            // The last field only: missing, then null.
            json => Change(json, (answer, last) => answer.Remove(last)),
            json => Change(json, (answer, last) => answer[last] = null),
        ];
        foreach (var change in changes)
        {
            Redis.Overwrite(change);
            foreach (var path in All)
                Assert.Equal(fresh[path], (await GetAsync(path)).Data.GetRawText());
        }

        static string Change(string json, Action<JsonObject, string> change)
        {
            var answer = JsonNode.Parse(json)!.AsObject();
            change(answer, answer.Last().Key);
            return answer.ToJsonString();
        }
    }

    [Fact]
    public async Task No_Answer_May_Be_Kept_On_The_Way()
    {
        foreach (var path in All.Append("market/products/none"))
        {
            Assert.Equal("no-store", (await GetAsync(path)).Headers["Cache-Control"]);
            Assert.Equal("no-store", (await GetAsync(path, country: Banned)).Headers["Cache-Control"]);
        }
    }

    // ---------------- country ----------------

    [Fact]
    public async Task A_Visitor_From_A_Banned_Country_Gets_Nothing_Stored_Or_Fresh()
    {
        foreach (var path in All)
            await AssertBlockedAsync(path);
        // He left nothing behind for the next visitor and did not look at what was stored.
        Assert.Empty(Redis.Stored);
        Assert.Equal(0, Redis.Reads);

        foreach (var path in All)
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(path, country: "DE")).Status);
        Assert.Equal(4, Redis.Stored.Count);
        foreach (var path in All.Append("market/products?q=a").Append("market/products/none"))
            await AssertBlockedAsync(path);

        async Task AssertBlockedAsync(string path)
        {
            var answer = await GetAsync(path, country: Banned);
            Assert.Equal(HttpStatusCode.Forbidden, answer.Status);
            Assert.Equal("GEO_BLOCKED", answer.ErrorCode);
            Assert.Equal(JsonValueKind.Null, answer.Data.ValueKind);
            Assert.DoesNotContain("50.00", answer.Body);
            Assert.DoesNotContain("Redline", answer.Body);
            Assert.DoesNotContain("Ali", answer.Body);
        }
    }

    [Fact]
    public async Task Only_The_Proxy_Can_Name_The_Country()
    {
        // From anyone else the header is not believed, in either direction.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("market/products", country: Banned, peer: "198.51.100.9")).Status);
        // A signed-in user passed the check when signing in (03 §11a.1).
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("market/products", country: Banned, userId: _seller.Id)).Status);
    }

    // ---------------- account ----------------

    [Fact]
    public async Task A_Suspended_Or_Not_Yet_Accepted_Account_Can_Browse()
    {
        Guid suspended = default, withoutTerms = default;
        await ChangeAsync(async db =>
        {
            suspended = (await MarketplaceSeed.SellerAsync(db, "Suspended", u => u.IsSuspended = true)).Id;
            withoutTerms = (await MarketplaceSeed.SellerAsync(db, "New", u =>
                (u.TosAcceptedVersion, u.TosAcceptedAt, u.AgeConfirmedAt) = (null, null, null))).Id;
        });

        foreach (var userId in new[] { suspended, withoutTerms })
        {
            foreach (var path in All)
                Assert.Equal(HttpStatusCode.OK, (await GetAsync(path, userId: userId)).Status);
        }
    }

    // ---------------- request limits ----------------

    [Fact]
    public async Task Visitors_Get_60_Reads_A_Minute_Per_Address_Whatever_They_Send()
    {
        // The visitor puts a new address in front each time; the proxy appends the real one.
        for (var i = 0; i < 60; i++)
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(All[i % 4], $"198.51.100.{i}, {Visitor}")).Status);

        var refused = await GetAsync("market/products", $"198.51.100.200, {Visitor}");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        Assert.Equal("RATE_LIMIT_EXCEEDED", refused.ErrorCode);
        Assert.InRange(int.Parse(refused.Headers["Retry-After"]), 1, 60);
        Assert.Equal("60", refused.Headers["X-RateLimit-Limit"]);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync("market/products", "198.51.100.200")).Status);
        // Signed in, the same address counts for the person.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("market/products", userId: _seller.Id)).Status);
        // The public pages of the platform have their own limit.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("platform/stats")).Status);
    }

    [Fact]
    public async Task Without_The_Proxy_The_Address_Header_Is_Ignored()
    {
        for (var i = 0; i < 60; i++)
            Assert.Equal(HttpStatusCode.OK, (await GetAsync("market/status", $"198.51.100.{i}", peer: "192.0.2.44")).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync("market/status", "198.51.100.99", peer: "192.0.2.44")).Status);
    }

    [Fact]
    public async Task Profile_Page_Allows_10_Reads_To_A_Visitor_And_30_To_A_Person()
    {
        var path = $"users/{_seller.SteamId}";
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(path)).Status);
        var refused = await GetAsync(path);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        Assert.InRange(int.Parse(refused.Headers["Retry-After"]), 1, 60);

        // Per person, from whatever address.
        for (var i = 0; i < 30; i++)
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(path, $"198.51.100.{i}", userId: _seller.Id)).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(path, "198.51.100.99", userId: _seller.Id)).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(path, userId: Guid.NewGuid())).Status);
    }

    // ---------------- metric ----------------

    [Fact]
    public async Task The_Time_Of_Each_Query_Is_Published()
    {
        long Count(string endpoint) => PrometheusMarketplaceListQueryObserver.Duration.WithLabels(endpoint).Count;
        var before = (Count("products"), Count("product"), Count("seller"));

        foreach (var path in All)
            await GetAsync(path, userId: _seller.Id);

        Assert.True(Count("products") > before.Item1);
        Assert.True(Count("product") > before.Item2);
        Assert.True(Count("seller") > before.Item3);
    }

    private sealed class BrokenStore : IRateLimiterStore
    {
        public Task<RateLimitResult> CheckAndIncrementAsync(
            string policyName, RateLimitPolicy policy, string partitionKey, CancellationToken cancellationToken) =>
            throw new StackExchange.Redis.RedisConnectionException(
                StackExchange.Redis.ConnectionFailureType.UnableToConnect, "Redis is down");
    }
}
