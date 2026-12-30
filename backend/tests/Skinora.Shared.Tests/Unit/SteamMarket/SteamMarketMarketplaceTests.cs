using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.SteamMarket;
using Xunit;

namespace Skinora.Shared.Tests.Unit.SteamMarket;

/// <summary>T188 (08 §11.9) — what the marketplace adds to the Steam Market code it shares with P2P.</summary>
public class SteamMarketMarketplaceTests
{
    private static SteamMarketPriceQuote Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return SteamMarketPriceParser.ParseUsdResponse(document.RootElement);
    }

    [Theory]
    [InlineData("$0.03", "0.03")]
    [InlineData("$5", "5")]
    [InlineData("$13.1", "13.1")]
    [InlineData("$1,234.56", "1234.56")]
    [InlineData("$1234.56", "1234.56")]
    [InlineData("$1,234,567.89", "1234567.89")]
    [InlineData(" $13.10 ", "13.10")]
    public void A_Usd_Amount_Is_Read(string text, string expected) =>
        Assert.Equal(
            decimal.Parse(expected, CultureInfo.InvariantCulture),
            Parse($$"""{"success":true,"median_price":"{{text}}"}""").MedianPrice);

    [Theory]
    [InlineData("$0.00")]
    [InlineData("-$5.00")]
    [InlineData("$-5.00")]
    [InlineData("12.50")]
    [InlineData("12,50€")]
    [InlineData("€12.50")]
    [InlineData("CDN$ 12.50")]
    [InlineData("$12.50 CAD")]
    [InlineData("412,50 TL")]
    [InlineData("$12,50")]
    [InlineData("$1.234")]
    [InlineData("$1.234,56")]
    [InlineData("$1,23,456")]
    [InlineData("$1 234.56")]
    [InlineData("$12.50 - $13.00")]
    [InlineData("$\\u0661\\u0662")]
    [InlineData("$99999999999999999999999999999999")]
    [InlineData("--")]
    public void Anything_Else_Is_A_Failure_And_Not_A_Number(string text) =>
        Assert.Throws<SteamMarketPermanentException>(
            () => Parse($$"""{"success":true,"median_price":"{{text}}"}"""));

    [Fact]
    public void An_Unreadable_Median_Falls_Back_To_The_Lowest_And_An_Unreadable_Lowest_Is_Dropped()
    {
        var lowest = Parse("""{"success":true,"median_price":"$0.00","lowest_price":"$12.50"}""");
        Assert.Equal((null, 12.50m), (lowest.MedianPrice, lowest.EffectivePrice));

        var median = Parse("""{"success":true,"median_price":"$13.10","lowest_price":"12,50€"}""");
        Assert.Equal((13.10m, null), (median.EffectivePrice, median.LowestPrice));
    }

    [Theory]
    [InlineData("""{"success":true}""")]
    [InlineData("""{"success":true,"median_price":null,"lowest_price":" "}""")]
    public void No_Price_Field_Is_An_Answer(string json) => Assert.True(Parse(json).IsNoPrice);

    [Theory]
    [InlineData("""{"median_price":"$13.10"}""")]
    [InlineData("""{"success":"true","median_price":"$13.10"}""")]
    [InlineData("""{"success":null,"median_price":"$13.10"}""")]
    [InlineData("""{"success":false,"median_price":"$13.10"}""")]
    [InlineData("null")]
    [InlineData("[]")]
    public void Without_Success_True_There_Is_No_Price(string json) =>
        Assert.Throws<SteamMarketPermanentException>(() => Parse(json));

    /// <summary>Half a surrogate pair is valid JSON, but not text: reading it throws.</summary>
    [Theory]
    [InlineData("""{"success":true,"median_price":"\ud800"}""")]
    [InlineData("""{"success":true,"median_price":"$13.10","lowest_price":"$\udc00"}""")]
    [InlineData("""{"success":true,"median_price":"$13.10","\ud800 a long field name":1}""")]
    public void Broken_Text_Is_A_Failure(string json) =>
        Assert.Throws<SteamMarketPermanentException>(() => Parse(json));

    // ---------------- the shared limit ----------------

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task Spare_Requests_Count_In_The_Same_Window()
    {
        var limiter = new SteamMarketRateLimiter(2, _clock);

        Assert.True(limiter.TryAcquireSpare());
        await limiter.AcquireAsync();
        Assert.False(limiter.TryAcquireSpare());

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limiter.TryAcquireSpare());
    }

    [Fact]
    public async Task Nothing_Is_Spare_While_P2P_Is_Paused_Or_Still_Waiting()
    {
        var clock = new ClockWithoutTimers();
        var limiter = new SteamMarketRateLimiter(5, clock);
        limiter.RegisterRetryAfter(TimeSpan.FromMinutes(1));
        Assert.False(limiter.TryAcquireSpare());

        using var givenUp = new CancellationTokenSource();
        var p2p = limiter.AcquireAsync(givenUp.Token);
        clock.Now += TimeSpan.FromMinutes(2);
        // The pause is over and the window is empty, but P2P has not left yet.
        Assert.False(limiter.TryAcquireSpare());

        givenUp.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => p2p);
        Assert.True(limiter.TryAcquireSpare());
    }

    /// <summary>Time moves but nobody is woken: the moment between a wait ending and the request leaving.</summary>
    private sealed class ClockWithoutTimers : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            new NeverFires();

        private sealed class NeverFires : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() { }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
