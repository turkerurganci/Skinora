using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Skinora.Shared.Steam;
using Skinora.Shared.Tests.TestSupport;
using Skinora.Steam.Application.Inventory;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Steam.Tests.Unit;

/// <summary>
/// T172g — the partner-inventory trace read at the port: the sidecar reader's
/// matching (<see cref="SidecarSteamInventoryReader.ReadPartnerTraceAsync"/> and
/// <see cref="SidecarSteamInventoryReader.FindTraceInPublicInventoryAsync"/>) and
/// the HTTP client's answer mapping. Every match is counted (two copies of the
/// trace are two, never one), an untrusted certificate is never a match and, if
/// it is the only thing that could have been our item, the read is Unreadable —
/// never "not there".
/// </summary>
public sealed class PartnerTraceReadTests
{
    private const string SteamId = "76561198000000111";
    private const string Token = "AbCdEfGh";
    private const string AssetA = "18514036356";
    private const string AssetB = "53879295069";
    private const string AssetC = "54796879915";

    private static readonly string Trace = ItemCertificateBuilder.TraceKeyFor();

    // ================= Reader: partner inventory =================

    [Fact]
    public async Task One_Match_In_Context16_Is_Read_With_Its_Asset_Id()
    {
        var result = await ReadPartner(Partner([Asset(AssetA)], []));

        Assert.Equal(PartnerTraceReadOutcome.Read, result.Outcome);
        Assert.Equal([AssetA], result.Context16Matches);
        Assert.Empty(result.Context2Matches);
        Assert.Equal(AssetA, result.SingleMatchAssetId);
        Assert.Equal(16, result.SingleMatchContext);
    }

    [Fact]
    public async Task One_Match_In_Context2_Is_Read_As_Context2()
    {
        var result = await ReadPartner(Partner([], [Asset(AssetA)]));

        Assert.Equal([AssetA], result.Context2Matches);
        Assert.Equal(2, result.SingleMatchContext);
    }

    [Fact]
    public async Task Two_Copies_Of_The_Trace_Are_Counted_As_Two()
    {
        var result = await ReadPartner(Partner([Asset(AssetA), Asset(AssetB)], [Asset(AssetC)]));

        Assert.Equal([AssetA, AssetB], result.Context16Matches);
        Assert.Equal([AssetC], result.Context2Matches);
        Assert.Equal(3, result.TotalMatches);
        Assert.Null(result.SingleMatchAssetId);
        Assert.Null(result.SingleMatchContext);
    }

    [Fact]
    public async Task The_Same_Asset_In_Both_Contexts_Of_One_Read_Is_One_Match_In_Context2()
    {
        // T172g validation round 1, B-1: protection ended between the context-16
        // and the context-2 request — one item, seen last in context 2.
        var result = await ReadPartner(Partner([Asset(AssetA)], [Asset(AssetA)]));

        Assert.Equal(PartnerTraceReadOutcome.Read, result.Outcome);
        Assert.Empty(result.Context16Matches);
        Assert.Equal([AssetA], result.Context2Matches);
        Assert.Equal(1, result.TotalMatches);
        Assert.Equal(2, result.SingleMatchContext);
    }

    [Fact]
    public async Task Another_Trace_Is_Not_A_Match()
    {
        var result = await ReadPartner(Partner([Asset(AssetA, seed: 667)], [Asset(AssetB, wearBits: 0x3e0e0212)]));

        Assert.Equal(PartnerTraceReadOutcome.Read, result.Outcome);
        Assert.Equal(0, result.TotalMatches);
    }

    [Fact]
    public async Task An_Asset_Without_A_Certificate_Is_Not_A_Match_And_Not_Untrusted()
    {
        var result = await ReadPartner(Partner([new SteamPartnerInventoryAsset(AssetA, [])], []));

        Assert.Equal(PartnerTraceReadOutcome.Read, result.Outcome);
        Assert.Equal(0, result.TotalMatches);
    }

    [Fact]
    public async Task A_Certificate_Naming_Another_Asset_Is_Never_A_Match()
    {
        // The certificate carries AssetA's trace but names AssetA: shown on AssetB it is a copy-paste.
        var forged = new SteamPartnerInventoryAsset(AssetB, [Cert(ItemCertificateBuilder.ForAsset(AssetA))]);

        var result = await ReadPartner(Partner([forged], []));

        Assert.Equal(PartnerTraceReadOutcome.Unreadable, result.Outcome);
        Assert.Equal("UNTRUSTED_CERTIFICATE", result.Detail);
    }

    [Fact]
    public async Task A_Malformed_Certificate_With_No_Match_Is_Unreadable_Not_Absent()
    {
        var result = await ReadPartner(Partner([], [new SteamPartnerInventoryAsset(AssetA, [Cert("ZZZZ")])]));

        Assert.Equal(PartnerTraceReadOutcome.Unreadable, result.Outcome);
        Assert.Equal("UNTRUSTED_CERTIFICATE", result.Detail);
    }

    [Fact]
    public async Task An_Untrusted_Certificate_Beside_A_Real_Match_Leaves_The_Match_Standing()
    {
        var forged = new SteamPartnerInventoryAsset(AssetB, [Cert(ItemCertificateBuilder.ForAsset(AssetA))]);

        var result = await ReadPartner(Partner([Asset(AssetA)], [forged]));

        Assert.Equal(PartnerTraceReadOutcome.Read, result.Outcome);
        Assert.Equal([AssetA], result.Context16Matches);
        Assert.Empty(result.Context2Matches);
    }

    [Fact]
    public async Task Invalid_Link_And_Unreadable_Pass_Through()
    {
        var invalid = await ReadPartner(new SteamSidecarPartnerInventoryResult(
            SteamSidecarPartnerInventoryStatus.InvalidLink, [], [], "INVALID_LINK"));
        var unreadable = await ReadPartner(SteamSidecarPartnerInventoryResult.Unreadable("STEAM_DOWN"));

        Assert.Equal(PartnerTraceReadOutcome.InvalidLink, invalid.Outcome);
        Assert.Equal(PartnerTraceReadOutcome.Unreadable, unreadable.Outcome);
        Assert.Equal("STEAM_DOWN", unreadable.Detail);
    }

    [Theory]
    [InlineData("", Token, "k")]
    [InlineData(SteamId, " ", "k")]
    [InlineData(SteamId, Token, "")]
    public async Task A_Blank_Argument_Is_Unreadable_Without_A_Sidecar_Call(string steamId, string token, string traceKey)
    {
        var client = new FakeClient { Partner = Partner([Asset(AssetA)], []) };
        var sut = new SidecarSteamInventoryReader(client, NullLogger<SidecarSteamInventoryReader>.Instance);

        var result = await sut.ReadPartnerTraceAsync(steamId, token, traceKey, CancellationToken.None);

        Assert.Equal(PartnerTraceReadOutcome.Unreadable, result.Outcome);
        Assert.Equal(0, client.PartnerCalls);
    }

    [Fact]
    public async Task The_Token_And_Steam_Id_Reach_The_Sidecar()
    {
        var client = new FakeClient { Partner = Partner([Asset(AssetA)], []) };
        var sut = new SidecarSteamInventoryReader(client, NullLogger<SidecarSteamInventoryReader>.Instance);

        await sut.ReadPartnerTraceAsync(SteamId, Token, Trace, CancellationToken.None);

        Assert.Equal((SteamId, Token), Assert.Single(client.PartnerArgs));
    }

    // ================= Reader: public inventory search =================

    [Fact]
    public async Task Public_Search_Counts_Every_Match_In_Context2()
    {
        var client = new FakeClient
        {
            Public = PublicInventory(Item(AssetA, ItemCertificateBuilder.ForAsset(AssetA)), Item(AssetB, ItemCertificateBuilder.ForAsset(AssetB)), Item(AssetC, null)),
        };
        var sut = new SidecarSteamInventoryReader(client, NullLogger<SidecarSteamInventoryReader>.Instance);

        var result = await sut.FindTraceInPublicInventoryAsync(SteamId, Trace, CancellationToken.None);

        Assert.Equal(PartnerTraceReadOutcome.Read, result.Outcome);
        Assert.Empty(result.Context16Matches);
        Assert.Equal([AssetA, AssetB], result.Context2Matches);
        Assert.Equal([true], client.BypassCacheCalls);
    }

    [Fact]
    public async Task Public_Search_With_Only_An_Untrusted_Certificate_Is_Unreadable()
    {
        var client = new FakeClient { Public = PublicInventory(Item(AssetB, ItemCertificateBuilder.ForAsset(AssetA))) };
        var sut = new SidecarSteamInventoryReader(client, NullLogger<SidecarSteamInventoryReader>.Instance);

        var result = await sut.FindTraceInPublicInventoryAsync(SteamId, Trace, CancellationToken.None);

        Assert.Equal(PartnerTraceReadOutcome.Unreadable, result.Outcome);
    }

    [Theory]
    [InlineData(SteamSidecarStatus.InventoryPrivate)]
    [InlineData(SteamSidecarStatus.Unavailable)]
    [InlineData(SteamSidecarStatus.InventoryNotFound)]
    [InlineData(SteamSidecarStatus.InventoryIncomplete)]
    public async Task Public_Search_On_An_Unread_Inventory_Is_Unreadable(SteamSidecarStatus status)
    {
        var client = new FakeClient { Public = new SteamSidecarInventoryResult(status, Inventory: null) };
        var sut = new SidecarSteamInventoryReader(client, NullLogger<SidecarSteamInventoryReader>.Instance);

        var result = await sut.FindTraceInPublicInventoryAsync(SteamId, Trace, CancellationToken.None);

        Assert.Equal(PartnerTraceReadOutcome.Unreadable, result.Outcome);
    }

    // ================= HTTP client: answer mapping =================

    [Fact]
    public async Task Http_Read_Maps_Both_Contexts_And_Their_Properties()
    {
        var cert = ItemCertificateBuilder.ForAsset(AssetA);
        HttpRequestMessage? captured = null;
        var sut = BuildHttp(req =>
        {
            captured = req;
            return Json(HttpStatusCode.OK, $$"""
                {"result":"READ","contexts":[
                  {"contextId":16,"assets":[{"assetId":"{{AssetA}}","assetProperties":[{"propertyId":6,"name":"Item Certificate","stringValue":"{{cert}}"}]}]},
                  {"contextId":2,"assets":[{"assetId":"{{AssetB}}","assetProperties":[]}]}]}
                """);
        });

        var result = await sut.GetPartnerInventoryAsync(SteamId, Token, CancellationToken.None);

        Assert.Equal(SteamSidecarPartnerInventoryStatus.Read, result.Status);
        var a16 = Assert.Single(result.Context16);
        Assert.Equal(AssetA, a16.AssetId);
        Assert.Equal(cert, Assert.Single(a16.AssetProperties).StringValue);
        Assert.Equal(ItemCertificateDecoder.CertificatePropertyId, a16.AssetProperties[0].PropertyId);
        Assert.Equal(AssetB, Assert.Single(result.Context2).AssetId);
        Assert.Equal($"/api/partner-inventory/{SteamId}", captured!.RequestUri!.AbsolutePath);
        Assert.Equal($"?token={Token}", captured.RequestUri.Query);
    }

    [Fact]
    public async Task Http_422_Invalid_Link_Is_InvalidLink()
    {
        var sut = BuildHttp(_ => Json(HttpStatusCode.UnprocessableEntity, """{"result":"INVALID_LINK"}"""));

        var result = await sut.GetPartnerInventoryAsync(SteamId, Token, CancellationToken.None);

        Assert.Equal(SteamSidecarPartnerInventoryStatus.InvalidLink, result.Status);
    }

    [Theory]
    // A context missing, doubled or without its asset list is a half answer.
    [InlineData(200, """{"result":"READ","contexts":[{"contextId":16,"assets":[]}]}""")]
    [InlineData(200, """{"result":"READ","contexts":[{"contextId":2,"assets":[]}]}""")]
    [InlineData(200, """{"result":"READ","contexts":[{"contextId":16,"assets":[]},{"contextId":2}]}""")]
    [InlineData(200, """{"result":"READ","contexts":[{"contextId":16,"assets":[]},{"contextId":16,"assets":[]},{"contextId":2,"assets":[]}]}""")]
    [InlineData(200, """{"result":"READ"}""")]
    [InlineData(200, """{"result":"INVALID_LINK"}""")]
    [InlineData(422, """{"result":"READ","contexts":[{"contextId":16,"assets":[]},{"contextId":2,"assets":[]}]}""")]
    [InlineData(422, """{"result":"UNREADABLE","code":"PRIVATE"}""")]
    [InlineData(503, """{"result":"UNREADABLE","code":"STEAM_DOWN"}""")]
    [InlineData(200, "not json")]
    public async Task Http_Anything_But_A_Whole_Answer_Is_Unreadable(int status, string body)
    {
        var sut = BuildHttp(_ => Json((HttpStatusCode)status, body));

        var result = await sut.GetPartnerInventoryAsync(SteamId, Token, CancellationToken.None);

        Assert.Equal(SteamSidecarPartnerInventoryStatus.Unreadable, result.Status);
        Assert.Empty(result.Context16);
        Assert.Empty(result.Context2);
    }

    [Fact]
    public async Task Http_A_Simulated_Answer_Is_Refused_Outside_The_Trial_Overlay()
    {
        var sut = BuildHttp(_ =>
        {
            var response = Json(HttpStatusCode.OK,
                """{"result":"READ","contexts":[{"contextId":16,"assets":[]},{"contextId":2,"assets":[]}]}""");
            response.Headers.Add(SteamSimulatedAnswer.HeaderName, "1");
            return response;
        });

        var result = await sut.GetPartnerInventoryAsync(SteamId, Token, CancellationToken.None);

        Assert.Equal(SteamSidecarPartnerInventoryStatus.Unreadable, result.Status);
        Assert.Equal("SIMULATED_REFUSED", result.Code);
    }

    [Fact]
    public async Task Http_Transport_Failure_Is_Unreadable()
    {
        var sut = BuildHttp(_ => throw new HttpRequestException("down"));

        var result = await sut.GetPartnerInventoryAsync(SteamId, Token, CancellationToken.None);

        Assert.Equal(SteamSidecarPartnerInventoryStatus.Unreadable, result.Status);
        Assert.Equal("TRANSPORT", result.Code);
    }

    // ---------------- helpers ----------------

    private static async Task<PartnerTraceReadResult> ReadPartner(SteamSidecarPartnerInventoryResult answer)
    {
        var sut = new SidecarSteamInventoryReader(
            new FakeClient { Partner = answer }, NullLogger<SidecarSteamInventoryReader>.Instance);
        return await sut.ReadPartnerTraceAsync(SteamId, Token, Trace, CancellationToken.None);
    }

    private static SteamSidecarPartnerInventoryResult Partner(
        IReadOnlyList<SteamPartnerInventoryAsset> context16, IReadOnlyList<SteamPartnerInventoryAsset> context2) =>
        new(SteamSidecarPartnerInventoryStatus.Read, context16, context2, null);

    private static SteamPartnerInventoryAsset Asset(string assetId, uint seed = 666, uint wearBits = 0x3e0e0211) =>
        new(assetId, [Cert(ItemCertificateBuilder.ForAsset(assetId, seed, wearBits))]);

    private static SteamInventoryAssetPropertyDto Cert(string hex) =>
        new(ItemCertificateDecoder.CertificatePropertyId, "Item Certificate", null, null, hex);

    private static SteamInventoryItemDto Item(string assetId, string? certificate) =>
        new(assetId, "310776959", "188530139", "Tec-9 | Groundwater",
            "Tec-9 | Groundwater (Factory New)", "Pistol", "Factory New",
            "https://cdn.test/tec9.png", Tradeable: true, Marketable: true)
        {
            AssetProperties = certificate is null ? [] : [Cert(certificate)],
        };

    private static SteamSidecarInventoryResult PublicInventory(params SteamInventoryItemDto[] items) =>
        new(SteamSidecarStatus.Success, new SteamInventoryDto(items, items.Length, items.Length));

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpSteamSidecarInventoryClient BuildHttp(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var http = new HttpClient(new StubHandler(responder)) { BaseAddress = new Uri("http://sidecar.test/") };
        var options = Options.Create(new SteamSidecarOptions
        {
            BaseUrl = "http://sidecar.test",
            InternalKey = "test-internal-key",
            TimeoutSeconds = 30,
        });
        return new HttpSteamSidecarInventoryClient(http, options, NullLogger<HttpSteamSidecarInventoryClient>.Instance);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class FakeClient : ISteamSidecarInventoryClient
    {
        public SteamSidecarPartnerInventoryResult Partner { get; set; } =
            SteamSidecarPartnerInventoryResult.Unreadable("UNSET");
        public SteamSidecarInventoryResult Public { get; set; } = new(SteamSidecarStatus.Unavailable, Inventory: null);
        public int PartnerCalls { get; private set; }
        public List<(string SteamId, string Token)> PartnerArgs { get; } = [];
        public List<bool> BypassCacheCalls { get; } = [];

        public Task<SteamSidecarInventoryResult> GetInventoryAsync(
            string steamId, bool bypassCache, CancellationToken cancellationToken)
        {
            BypassCacheCalls.Add(bypassCache);
            return Task.FromResult(Public);
        }

        public Task<SteamSidecarStatus> InvalidateInventoryAsync(string steamId, CancellationToken cancellationToken)
            => Task.FromResult(SteamSidecarStatus.Success);

        public Task<SteamSidecarPartnerInventoryResult> GetPartnerInventoryAsync(
            string steamId, string tradeToken, CancellationToken cancellationToken)
        {
            PartnerCalls++;
            PartnerArgs.Add((steamId, tradeToken));
            return Task.FromResult(Partner);
        }
    }
}
