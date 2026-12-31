using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skinora.API.Configuration;
using Skinora.Steam.Application.Inventory;
using Skinora.Transactions.Application.Steam;

namespace Skinora.API.Tests.Unit.Configuration;

/// <summary>
/// T186 — the marketplace's Steam client as the container builds it. O7
/// (05 §12.11): not one log line of a marketplace read carries a SteamID,
/// HttpClient's own lines included.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ReservedSteamReadsWiringTests
{
    private const string SellerId = "76561198000001861";
    private const string BuyerId = "76561198000001862";

    [Fact]
    public async Task No_Log_Line_Carries_A_SteamId()
    {
        var log = new RecordingLoggerProvider();
        // Every kind of answer: usable, failed with the SteamID in its text,
        // simulated, and a broken connection whose exception names the address.
        Func<HttpRequestMessage, HttpResponseMessage>[] answers =
        [
            _ => Json(HttpStatusCode.OK, "{\"visibility\":\"PUBLIC\",\"items\":[],\"totalCount\":0,\"complete\":true}"),
            _ => Json(HttpStatusCode.ServiceUnavailable, $"{{\"code\":\"STEAM_UNAVAILABLE\",\"error\":\"{SellerId}\"}}"),
            _ => Json(HttpStatusCode.OK, $"<html>{BuyerId}</html>"),
            _ =>
            {
                var response = Json(HttpStatusCode.OK, "{}");
                response.Headers.Add(SteamSimulatedAnswer.HeaderName, "1");
                return response;
            },
            request => throw new HttpRequestException($"cannot reach {request.RequestUri}"),
        ];

        foreach (var answer in answers)
        {
            await using var services = Services(log, answer);
            var steam = services.GetRequiredService<IReservedSteamReads>();
            await steam.ReserveAsync(
                new SteamReadReservationRequest(SteamReadClass.MARKET_BUY, SellerId, BuyerId, 3, 10), default);
            await steam.ReadInventoryAsync(SellerId, Guid.NewGuid(), default);
            await steam.ReadTradeSamplesAsync(BuyerId, Guid.NewGuid(), 3, default);
        }

        // The scan sees lines, also of the failures.
        Assert.Contains(log.Lines, l => l.Contains("STEAM_UNAVAILABLE", StringComparison.Ordinal));
        Assert.Contains(log.Lines, l => l.Contains("request failed", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Lines, l => l.Contains("7656119", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData("0", 30)]
    public void Client_Gets_The_Steam_Services_Address_And_Timeout(string configured, int seconds)
    {
        using var services = Services(new RecordingLoggerProvider(), _ => Json(HttpStatusCode.OK, "{}"), configured);

        var client = services.GetRequiredService<IHttpClientFactory>()
            .CreateClient(HttpReservedSteamReads.HttpClientName);

        Assert.Equal(TimeSpan.FromSeconds(seconds), client.Timeout);
        Assert.Equal(new Uri("http://steam.test/"), client.BaseAddress);
    }

    private static ServiceProvider Services(
        ILoggerProvider log, Func<HttpRequestMessage, HttpResponseMessage> answer, string timeout = "30")
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SteamSidecar:BaseUrl"] = "http://steam.test",
            ["SteamSidecar:TimeoutSeconds"] = timeout,
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(log));
        services.AddSteamModule(configuration);
        services.AddHttpClient(HttpReservedSteamReads.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new Handler(answer));
        return services.BuildServiceProvider();
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider, ILogger
    {
        public List<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            Lines.Add($"scope: {state}");
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
