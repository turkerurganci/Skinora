using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Skinora.Marketplace.Application.Pricing;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.SteamMarket;

namespace Skinora.Marketplace.Tests.Unit;

/// <summary>T188 (08 §11.9) — the parts of the price run that need no database.</summary>
[Trait("Category", "Unit")]
public class SteamPriceTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(0, true)]
    [InlineData(48 * 60, true)]
    [InlineData(48 * 60 + 1, false)]
    public void A_Price_Is_Used_For_48_Hours(int ageMinutes, bool usable)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var product = new MarketplaceProduct { SteamPrice = 5m, SteamPriceFetchedAt = now.AddMinutes(-ageMinutes) };

        Assert.Equal(usable ? 5m : null, SteamPriceRules.UsablePrice(product, now));
    }

    [Fact]
    public void A_Price_Without_A_Date_Is_Not_Used() =>
        Assert.Null(SteamPriceRules.UsablePrice(new MarketplaceProduct { SteamPrice = 5m }, DateTime.UtcNow));

    /// <summary>Steam's own wait is kept when longer, but never past 60 minutes; the ladder is in the job's tests.</summary>
    [Theory]
    [InlineData(30, 5)]
    [InlineData(12 * 60, 12)]
    [InlineData(24 * 60 * 60, 60)]
    public void Steams_Own_Wait_Counts_When_It_Is_Longer(int retryAfterSeconds, int blockedMinutes)
    {
        var gate = new SteamPriceGate(new SteamMarketRateLimiter(1000, _clock), _clock);

        gate.RegisterRetryAfter(TimeSpan.FromSeconds(retryAfterSeconds));

        _clock.Advance(TimeSpan.FromMinutes(blockedMinutes) - TimeSpan.FromSeconds(1));
        Assert.False(gate.TryEnter());
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(gate.TryEnter());
    }

    [Fact]
    public void A_New_Product_Starts_A_Run_And_Asking_Again_Does_Not()
    {
        var scheduler = new Mock<IBackgroundJobScheduler>();
        var viewed = new ViewedProducts(_clock);
        var requests = new SteamPriceRequests(viewed, scheduler.Object, NullLogger<SteamPriceRequests>.Instance);
        void VerifyRuns(int count) => scheduler.Verify(
            s => s.Enqueue(It.IsAny<Expression<Action<MarketplacePriceCheckJob>>>()), Times.Exactly(count));
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();

        requests.Request([]);
        VerifyRuns(0);
        requests.Request([first]);
        _clock.Advance(TimeSpan.FromSeconds(3));
        requests.Request([first]);
        VerifyRuns(1);
        requests.Request([first, second]);
        VerifyRuns(2);
        Assert.Equal([first, second], viewed.Current());

        _clock.Advance(ViewedProducts.ViewLasts + TimeSpan.FromSeconds(1));
        Assert.Empty(viewed.Current());
        requests.Request([first]);
        VerifyRuns(3);
    }

    /// <summary>
    /// A product that finds the list full keeps its normal turn: no run starts for it and
    /// nobody is pushed out. The ones on the list can still be looked at again.
    /// </summary>
    [Fact]
    public void A_Full_List_Takes_No_New_Product_Until_A_Look_Ends()
    {
        var scheduler = new Mock<IBackgroundJobScheduler>();
        var viewed = new ViewedProducts(_clock);
        var requests = new SteamPriceRequests(viewed, scheduler.Object, NullLogger<SteamPriceRequests>.Instance);
        void VerifyRuns(int count) => scheduler.Verify(
            s => s.Enqueue(It.IsAny<Expression<Action<MarketplacePriceCheckJob>>>()), Times.Exactly(count));
        Guid[] first = [.. Enumerable.Range(0, 200).Select(_ => Guid.NewGuid())];
        var late = Guid.NewGuid();
        requests.Request(first);
        VerifyRuns(1);

        _clock.Advance(TimeSpan.FromMinutes(3));
        requests.Request([first[0], late]);
        VerifyRuns(1);
        Assert.Equal(first.Order(), viewed.Current().Order());

        // Only the product looked at again is left, and there is room.
        _clock.Advance(TimeSpan.FromMinutes(3));
        requests.Request([late]);
        VerifyRuns(2);
        Assert.Equal(new[] { first[0], late }.Order(), viewed.Current().Order());
    }

    /// <summary>
    /// 08 §11.10 — a clean measurement says nothing about the backend if the tool names
    /// another language. Here, not in the tool's own suite: that one does not run for a
    /// change in the backend alone. What each side really sends is pinned by
    /// <c>measurePriceRate.test.ts</c> and by the marketplace client's wire test.
    /// </summary>
    [Fact]
    public void The_Measuring_Tool_Sends_The_Same_Language_Header()
    {
        var steamService = Path.Combine(RepositoryRoot(), "sidecar-steam", "src");

        Assert.Contains(
            $"export const STEAM_ACCEPT_LANGUAGE = '{PricingRegistration.AcceptLanguage}';",
            File.ReadAllText(Path.Combine(steamService, "steamRequestHeaders.ts")));
        Assert.Contains(
            "{ headers: withSteamRequestHeaders(), redirect: 'manual'",
            File.ReadAllText(Path.Combine(steamService, "tools", "measurePriceRate.ts")));
    }

    private static string RepositoryRoot([CallerFilePath] string thisFile = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(thisFile)!);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "sidecar-steam")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void A_Run_That_Cannot_Be_Queued_Does_Not_Fail_The_Page()
    {
        var scheduler = new Mock<IBackgroundJobScheduler>();
        scheduler.Setup(s => s.Enqueue(It.IsAny<Expression<Action<MarketplacePriceCheckJob>>>()))
            .Throws(new InvalidOperationException("no storage"));
        var viewed = new ViewedProducts(_clock);
        var id = Guid.NewGuid();

        new SteamPriceRequests(viewed, scheduler.Object, NullLogger<SteamPriceRequests>.Instance).Request([id]);

        Assert.Equal([id], viewed.Current());
    }

    [Fact]
    public async Task The_Job_Is_Registered_To_Run_Every_Minute()
    {
        var scheduler = new Mock<IBackgroundJobScheduler>();
        await using var services = new ServiceCollection().AddSingleton(scheduler.Object).BuildServiceProvider();

        await new MarketplacePriceCheckJobRegistrar(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<MarketplacePriceCheckJobRegistrar>.Instance).StartAsync(default);

        scheduler.Verify(s => s.AddOrUpdateRecurring(
            "marketplace-price-check", It.IsAny<Expression<Action<MarketplacePriceCheckJob>>>(), "* * * * *"), Times.Once);
    }
}
