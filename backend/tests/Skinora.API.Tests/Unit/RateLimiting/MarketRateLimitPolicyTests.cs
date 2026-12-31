using System.Net;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Skinora.API.Controllers;
using Skinora.API.RateLimiting;
using Skinora.Auth.Configuration;

namespace Skinora.API.Tests.Unit.RateLimiting;

/// <summary>
/// T189 (8, 9, 11) — the limits of 07 §13.1, read from the shipped appsettings.json,
/// and what each group counts by.
/// </summary>
[Trait("Category", "Unit")]
public class MarketRateLimitPolicyTests
{
    private static RateLimitOptions ShippedOptions()
    {
        var options = new RateLimitOptions();
        new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(Path.GetDirectoryName(typeof(Program).Assembly.Location)!, "appsettings.json"))
            .Build().GetSection("RateLimit").Bind(options);
        return options;
    }

    private static RateLimitMiddleware CreateSut(IRateLimiterStore? store = null) => new(
        _ => Task.CompletedTask,
        store ?? new InMemoryRateLimiterStore(),
        Options.Create(ShippedOptions()),
        Options.Create(new SteamOpenIdSettings
        {
            Realm = "https://app.skinora.test",
            ReturnToUrl = "https://app.skinora.test/a",
            ReVerifyReturnToUrl = "https://app.skinora.test/b",
            FrontendCallbackUrl = "https://app.skinora.test/c",
        }),
        NullLogger<RateLimitMiddleware>.Instance);

    private static async Task<HttpResponse> SendAsync(
        RateLimitMiddleware sut, string policy, string address = "203.0.113.5", string? userId = null, bool localFallback = false)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        if (userId is not null)
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(AuthClaimTypes.UserId, userId)], "test"));
        context.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new RateLimitAttribute(policy) { LocalFallback = localFallback }), "test"));
        await sut.InvokeAsync(context);
        return context.Response;
    }

    /// <summary>How many of the requests pass before one is refused.</summary>
    private static async Task<int> AllowedAsync(Func<int, Task<HttpResponse>> send)
    {
        for (var i = 0; i < 200; i++)
        {
            var response = await send(i);
            if (response.StatusCode != StatusCodes.Status429TooManyRequests)
                continue;
            Assert.InRange(int.Parse(response.Headers["Retry-After"]!), 1, 60);
            return i;
        }
        return -1;
    }

    [Theory]
    [InlineData("market-read", null, 60)]
    [InlineData("market-read", "user-1", 60)]
    [InlineData("market-steam", "user-1", 10)]
    [InlineData("public-profile", null, 10)]
    [InlineData("public-profile", "user-1", 30)]
    public async Task Each_Group_Has_The_Documented_Limit(string policy, string? userId, int expected)
    {
        var sut = CreateSut();

        Assert.Equal(expected, await AllowedAsync(_ => SendAsync(sut, policy, userId: userId)));
    }

    [Theory]
    [InlineData("market-read", 60)]
    [InlineData("market-steam", 10)]
    [InlineData("public-profile", 30)]
    public async Task A_Signed_In_Person_Is_Counted_Across_Addresses(string policy, int expected)
    {
        var sut = CreateSut();

        Assert.Equal(expected, await AllowedAsync(i => SendAsync(sut, policy, $"198.51.100.{i}", "user-1")));
        Assert.Equal(StatusCodes.Status200OK, (await SendAsync(sut, policy, "198.51.100.1", "user-2")).StatusCode);
    }

    [Theory]
    [InlineData("market-read", 60)]
    [InlineData("public-profile", 10)]
    public async Task An_IPv6_Visitor_Is_Counted_By_Its_Network(string policy, int expected)
    {
        var sut = CreateSut();

        // One home connection can use a new address for every request.
        Assert.Equal(expected, await AllowedAsync(i => SendAsync(sut, policy, $"2001:db8:1:2::{i + 1:x}")));
        Assert.Equal(StatusCodes.Status200OK, (await SendAsync(sut, policy, "2001:db8:1:3::1")).StatusCode);
    }

    [Fact]
    public async Task An_IPv4_Address_Written_As_IPv6_Is_The_Same_Visitor()
    {
        var sut = CreateSut();

        Assert.Equal(10, await AllowedAsync(i =>
            SendAsync(sut, "public-profile", i % 2 == 0 ? "203.0.113.5" : "::ffff:203.0.113.5")));
        // Not one network for the whole of IPv4.
        Assert.Equal(StatusCodes.Status200OK, (await SendAsync(sut, "public-profile", "::ffff:203.0.113.6")).StatusCode);
    }

    [Fact]
    public void The_Profile_Page_And_The_Marketplace_Reads_Use_These_Groups()
    {
        Assert.Equal("public-profile", Policy(typeof(UsersController), "GetPublic").PolicyName);
        foreach (var name in new[] { "GetStatus", "ListProducts", "GetProduct", "GetSeller" })
        {
            var attribute = Policy(typeof(MarketListingsController), name);
            Assert.Equal("market-read", attribute.PolicyName);
            Assert.True(attribute.LocalFallback);
        }

        static RateLimitAttribute Policy(Type controller, string method) =>
            controller.GetMethods().Single(m => m.Name == method).GetCustomAttribute<RateLimitAttribute>()!;
    }

    /// <summary>07 §13.6 — what reads Steam (MK18) counts with the other Steam reads; every other one has the user's limit.</summary>
    [Theory]
    [InlineData("ChangePrices", "user-write")]
    [InlineData("Extend", "user-write")]
    [InlineData("Remove", "user-write")]
    [InlineData("GetSelling", "user-read")]
    [InlineData("ListOwn", "user-read")]
    [InlineData("SetAvailability", "user-write")]
    [InlineData("ReopenSelling", "market-steam")]
    public void The_Sellers_Panel_Uses_These_Groups(string method, string policy) =>
        Assert.Equal(policy, typeof(MarketListingsController).GetMethods().Single(m => m.Name == method)
            .GetCustomAttribute<RateLimitAttribute>()?.PolicyName);

    // ---------------- the store is down ----------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task With_Local_Fallback_A_Broken_Or_Silent_Store_Still_Leaves_A_Limit(bool silent)
    {
        var store = new UnusableStore(silent);
        var sut = CreateSut(store);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(60, await AllowedAsync(_ => SendAsync(sut, "market-read", localFallback: true)));
        // Asked once, then left alone for a while: a visitor does not wait for it on every page.
        Assert.Equal(1, store.Calls);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Without_Local_Fallback_A_Broken_Store_Fails_As_Before()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => SendAsync(CreateSut(new UnusableStore(silent: false)), "public"));
    }

    [Fact]
    public async Task The_Local_Store_Forgets_Finished_Windows()
    {
        var now = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        var store = new InMemoryRateLimiterStore(() => now);
        var policy = new RateLimitPolicy { Limit = 1, WindowSeconds = 60 };

        for (var i = 0; i <= InMemoryRateLimiterStore.PruneAbove; i++)
            await store.CheckAndIncrementAsync("p", policy, $"ip:{i}", default);
        now = now.AddSeconds(30);
        Assert.False((await store.CheckAndIncrementAsync("p", policy, "ip:0", default)).Allowed);
        Assert.True(store.KeyCount > InMemoryRateLimiterStore.PruneAbove);

        now = now.AddSeconds(31);
        Assert.True((await store.CheckAndIncrementAsync("p", policy, "ip:0", default)).Allowed);
        Assert.Equal(1, store.KeyCount);
    }

    private sealed class UnusableStore(bool silent) : IRateLimiterStore
    {
        public int Calls { get; private set; }

        public Task<RateLimitResult> CheckAndIncrementAsync(
            string policyName, RateLimitPolicy policy, string partitionKey, CancellationToken cancellationToken)
        {
            Calls++;
            return silent
                ? new TaskCompletionSource<RateLimitResult>().Task
                : throw new InvalidOperationException("Redis is down");
        }
    }
}
