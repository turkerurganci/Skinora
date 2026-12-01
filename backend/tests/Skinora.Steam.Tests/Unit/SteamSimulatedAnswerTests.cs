using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Skinora.Shared.Steam;
using Skinora.Steam.Application.Inventory;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Steam.Tests.Unit;

/// <summary>
/// T172d — the backend lock on the trial Steam simulation (T12, T13, T15 and the
/// client → reader chain of T16). The simulation marks every answer with
/// <c>X-Skinora-Steam-Simulated</c>; with <c>SteamSidecar:AllowSimulated</c>
/// off (the default) each Steam client must read such an answer as
/// Unavailable — whatever its status and body say — and log
/// <c>STEAM_SIMULATED_ANSWER_REFUSED</c> critically. With the setting on it is
/// read normally; an unmarked answer is read exactly as before either way.
/// </summary>
/// <remarks>
/// ⚠ PARA: these reads are the delivery and settlement evidence. A simulated
/// "the asset left the seller, the buyer's class count rose" read as real would
/// release a seller payout for a delivery that never happened.
/// </remarks>
[Trait("Category", "Unit")]
public sealed class SteamSimulatedAnswerTests
{
    private const string SellerSteamId = "76561198000000201";
    private const string AssetId = "27348562891";
    private const string ClassId = "310776959";

    private const string InventoryJson = """
        {"visibility":"PUBLIC","items":[{"assetId":"27348562891","classId":"310776959","instanceId":"0",
        "name":"[TAKLİT] AK-47 | Redline (Field-Tested)","marketHashName":"AK-47 | Redline (Field-Tested)",
        "type":"Rifle","exterior":"Field-Tested","iconUrl":"","tradable":true,"marketable":true}],
        "totalCount":1,"tradeableCount":1}
        """;

    // ---------------- harness ----------------

    private sealed class Handler(HttpStatusCode status, string body, bool simulated) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (simulated) response.Headers.TryAddWithoutValidation(SteamSimulatedAnswer.HeaderName, "1");
            return Task.FromResult(response);
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));

        public bool LoggedRefusal => Entries.Any(e =>
            e.Level == LogLevel.Critical && e.Message.Contains(SteamSimulatedAnswer.RefusedEvent));
    }

    private static IOptions<SteamSidecarOptions> Options(bool allow) => Microsoft.Extensions.Options.Options.Create(
        new SteamSidecarOptions { BaseUrl = "http://sidecar.test", InternalKey = "test-internal-key", AllowSimulated = allow });

    private static HttpClient Http(HttpMessageHandler handler) =>
        new(handler) { BaseAddress = new Uri("http://sidecar.test/") };

    private static (HttpSteamSidecarInventoryClient Client, RecordingLogger<HttpSteamSidecarInventoryClient> Log) Inventory(
        HttpStatusCode status, string body, bool simulated, bool allow)
    {
        var log = new RecordingLogger<HttpSteamSidecarInventoryClient>();
        return (new HttpSteamSidecarInventoryClient(Http(new Handler(status, body, simulated)), Options(allow), log), log);
    }

    private static (HttpSteamTradeHoldClient Client, RecordingLogger<HttpSteamTradeHoldClient> Log) TradeHold(
        HttpStatusCode status, string body, bool simulated, bool allow)
    {
        var log = new RecordingLogger<HttpSteamTradeHoldClient>();
        return (new HttpSteamTradeHoldClient(Http(new Handler(status, body, simulated)), Options(allow), log), log);
    }

    private static (HttpSteamAccountLimitedClient Client, RecordingLogger<HttpSteamAccountLimitedClient> Log) Limited(
        HttpStatusCode status, string body, bool simulated, bool allow)
    {
        var log = new RecordingLogger<HttpSteamAccountLimitedClient>();
        return (new HttpSteamAccountLimitedClient(Http(new Handler(status, body, simulated)), Options(allow), log), log);
    }

    // ---------------- T12: simulated + AllowSimulated=false → Unavailable + critical log ----------------

    [Theory]
    [InlineData(HttpStatusCode.OK, InventoryJson)]
    [InlineData(HttpStatusCode.UnprocessableEntity, """{"visibility":"PRIVATE","code":"INVENTORY_PRIVATE"}""")]
    [InlineData(HttpStatusCode.NotFound, """{"visibility":"NO_INVENTORY","code":"INVENTORY_NOT_FOUND"}""")]
    public async Task Inventory_Simulated_Answer_Is_Unavailable_When_Not_Allowed(HttpStatusCode status, string body)
    {
        var (client, log) = Inventory(status, body, simulated: true, allow: false);

        var result = await client.GetInventoryAsync(SellerSteamId, bypassCache: true, CancellationToken.None);

        Assert.Equal(SteamSidecarStatus.Unavailable, result.Status);
        Assert.Null(result.Inventory);
        Assert.True(log.LoggedRefusal);
    }

    [Fact]
    public async Task Inventory_Cache_Drop_Simulated_Answer_Is_Unavailable_When_Not_Allowed()
    {
        var (client, log) = Inventory(HttpStatusCode.NoContent, "", simulated: true, allow: false);

        Assert.Equal(SteamSidecarStatus.Unavailable,
            await client.InvalidateInventoryAsync(SellerSteamId, CancellationToken.None));
        Assert.True(log.LoggedRefusal);
    }

    [Fact]
    public async Task TradeHold_Simulated_Answer_Is_Unavailable_When_Not_Allowed()
    {
        var (client, log) = TradeHold(HttpStatusCode.OK, """{"active":true,"escrowEndDurationSeconds":0}""",
            simulated: true, allow: false);

        Assert.Equal(SteamTradeHoldProbeResult.Unavailable,
            await client.ProbeAsync(SellerSteamId, "token", CancellationToken.None));
        Assert.True(log.LoggedRefusal);
    }

    [Fact]
    public async Task Limited_Simulated_Answer_Is_Unavailable_When_Not_Allowed()
    {
        var (client, log) = Limited(HttpStatusCode.OK, """{"limited":false,"samples":3,"source":"live"}""",
            simulated: true, allow: false);

        Assert.Equal(SteamAccountLimitedProbeResult.Unavailable,
            await client.ProbeAsync(SellerSteamId, CancellationToken.None));
        Assert.True(log.LoggedRefusal);
    }

    [Fact]
    public void Any_Header_Value_Counts_As_Simulated()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        response.Headers.TryAddWithoutValidation(SteamSimulatedAnswer.HeaderName, "0");
        Assert.True(SteamSimulatedAnswer.IsSimulated(response));

        using var onContent = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        onContent.Content.Headers.TryAddWithoutValidation(SteamSimulatedAnswer.HeaderName, "1");
        Assert.True(SteamSimulatedAnswer.IsSimulated(onContent));
    }

    // ---------------- T13: simulated + AllowSimulated=true → read normally ----------------

    [Fact]
    public async Task Simulated_Answers_Are_Read_When_Allowed()
    {
        var (inventory, invLog) = Inventory(HttpStatusCode.OK, InventoryJson, simulated: true, allow: true);
        var read = await inventory.GetInventoryAsync(SellerSteamId, bypassCache: false, CancellationToken.None);
        Assert.Equal(SteamSidecarStatus.Success, read.Status);
        Assert.Equal("[TAKLİT] AK-47 | Redline (Field-Tested)", read.Inventory!.Items[0].Name);
        Assert.False(invLog.LoggedRefusal);

        var (noInventory, _) = Inventory(HttpStatusCode.NotFound,
            """{"visibility":"NO_INVENTORY","code":"INVENTORY_NOT_FOUND"}""", simulated: true, allow: true);
        Assert.Equal(SteamSidecarStatus.InventoryNotFound,
            (await noInventory.GetInventoryAsync(SellerSteamId, false, CancellationToken.None)).Status);

        var (hold, _) = TradeHold(HttpStatusCode.OK, """{"active":false,"escrowEndDurationSeconds":0}""",
            simulated: true, allow: true);
        Assert.Equal(SteamTradeHoldProbeResult.Inactive,
            await hold.ProbeAsync(SellerSteamId, "token", CancellationToken.None));

        var (limited, _) = Limited(HttpStatusCode.OK, """{"limited":true,"samples":1,"source":"live"}""",
            simulated: true, allow: true);
        Assert.Equal(SteamAccountLimitedProbeResult.Limited,
            await limited.ProbeAsync(SellerSteamId, CancellationToken.None));
    }

    // ---------------- T15: unmarked answers unchanged with the setting off ----------------

    [Fact]
    public async Task Real_Service_Answers_Are_Unchanged_With_The_Setting_Off()
    {
        var (inventory, invLog) = Inventory(HttpStatusCode.OK, InventoryJson, simulated: false, allow: false);
        Assert.Equal(SteamSidecarStatus.Success,
            (await inventory.GetInventoryAsync(SellerSteamId, false, CancellationToken.None)).Status);
        Assert.False(invLog.LoggedRefusal);

        var (hold, holdLog) = TradeHold(HttpStatusCode.OK, """{"active":true,"escrowEndDurationSeconds":0}""",
            simulated: false, allow: false);
        Assert.Equal(SteamTradeHoldProbeResult.Active,
            await hold.ProbeAsync(SellerSteamId, "token", CancellationToken.None));
        Assert.False(holdLog.LoggedRefusal);

        var (limited, limitedLog) = Limited(HttpStatusCode.OK, """{"limited":false,"samples":3,"source":"live"}""",
            simulated: false, allow: false);
        Assert.Equal(SteamAccountLimitedProbeResult.Clear,
            await limited.ProbeAsync(SellerSteamId, CancellationToken.None));
        Assert.False(limitedLog.LoggedRefusal);
    }

    [Fact]
    public void AllowSimulated_Defaults_To_Off()
    {
        Assert.False(new SteamSidecarOptions().AllowSimulated);
    }

    // ---------------- T16 chain: client → reader, the ports delivery/settlement read ----------------

    /// <summary>
    /// The seller-asset lookup and the buyer class baseline — the two halves of
    /// the 02 §9.2 delivery evidence and the settlement re-read — come out
    /// Unavailable from a simulated answer, through the real reader. The
    /// delivery and settlement services' own tests pin that Unavailable never
    /// yields a delivered verdict or a settlement (DeliveryVerificationServiceTests,
    /// SettlementVerificationServiceTests).
    /// </summary>
    [Fact]
    public async Task Reader_Over_A_Simulated_Answer_Gives_No_Evidence_When_Not_Allowed()
    {
        var (client, _) = Inventory(HttpStatusCode.OK, InventoryJson, simulated: true, allow: false);
        var reader = new SidecarSteamInventoryReader(client, NullLogger<SidecarSteamInventoryReader>.Instance);

        var item = await reader.GetItemAsync(SellerSteamId, AssetId, InventoryReadFreshness.Fresh, CancellationToken.None);
        var baseline = await reader.CaptureClassBaselineAsync(
            SellerSteamId, ClassId, "0", InventoryReadFreshness.Fresh, CancellationToken.None);

        Assert.Equal(InventoryVisibility.Unavailable, item.Visibility);
        Assert.Null(item.Item);
        Assert.Equal(InventoryVisibility.Unavailable, baseline.Visibility);
    }

    [Fact]
    public async Task Reader_Over_A_Simulated_Answer_Reads_When_Allowed()
    {
        var (client, _) = Inventory(HttpStatusCode.OK, InventoryJson, simulated: true, allow: true);
        var reader = new SidecarSteamInventoryReader(client, NullLogger<SidecarSteamInventoryReader>.Instance);

        var item = await reader.GetItemAsync(SellerSteamId, AssetId, InventoryReadFreshness.Fresh, CancellationToken.None);

        Assert.Equal(InventoryVisibility.Public, item.Visibility);
        Assert.Equal(AssetId, item.Item!.AssetId);
    }
}
