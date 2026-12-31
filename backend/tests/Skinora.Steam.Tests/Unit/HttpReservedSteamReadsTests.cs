using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Skinora.Steam.Application.Inventory;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Steam.Tests.Unit;

/// <summary>
/// T186 — what the client sends, and the answers the Steam service should never
/// give: each of them is "unavailable", never "gone", "private" or "clean".
/// </summary>
[Trait("Category", "Unit")]
public class HttpReservedSteamReadsTests
{
    private const string SteamId = "76561198000000001";
    private const string Item = """{"assetId":"1","classId":"2","name":"n","marketHashName":"m","tradable":true}""";
    private static readonly Guid Reservation = Guid.NewGuid();

    [Fact]
    public async Task Sends_The_Reservation_As_The_Service_Reads_It()
    {
        HttpRequestMessage? sent = null;
        string? body = null;
        var client = Client(async request =>
        {
            sent = request;
            body = await request.Content!.ReadAsStringAsync();
            return Json(HttpStatusCode.OK, "{}");
        });

        await client.ReserveAsync(
            new SteamReadReservationRequest(SteamReadClass.MARKET_APPROVE, SteamId, null, 0, 7), default);

        Assert.Equal((HttpMethod.Post, "/api/inventory-queue/reservations"), (sent!.Method, sent.RequestUri!.AbsolutePath));
        Assert.Equal("key", Assert.Single(sent.Headers.GetValues("X-Internal-Key")));
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse($$"""
                {"queueClass":"MARKET_APPROVE","inventory":"{{SteamId}}","tradeCheck":null,"tradeSamples":0,"acceptKnownClean":false,"maxReads":null,"marketLimitPerMinute":7}
                """),
            JsonNode.Parse(body!)), body);
    }

    [Fact]
    public async Task Reads_Name_Their_Reservation()
    {
        var asked = new List<string>();
        var client = Client(request =>
        {
            asked.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(Json(HttpStatusCode.OK, "{}"));
        });

        await client.ReadInventoryAsync(SteamId, Reservation, default);
        await client.ReadTradeSamplesAsync(SteamId, Reservation, 3, default);

        Assert.Equal(
            [$"/api/inventory/{SteamId}?reservationId={Reservation}",
             $"/api/account-limited/{SteamId}?reservationId={Reservation}"],
            asked);
    }

    /// <summary>⚠ PARA — "clean" without samples only from a plain record, and only when a check was asked for.</summary>
    [Theory]
    [InlineData("60", 0, 3, 60)]
    [InlineData("86400", 0, 3, 86_400)]
    [InlineData("86401", 0, 3, 0)]
    [InlineData("-1", 0, 3, 0)]
    [InlineData("0", 0, 3, 0)]
    [InlineData("true", 0, 3, 0)]
    [InlineData("\"60\"", 0, 3, 0)]
    [InlineData("null", 0, 3, 0)]
    // Samples were granted after all: they decide.
    [InlineData("60", 2, 3, 0)]
    [InlineData("60", 0, 0, 0)]
    public async Task The_Record_Counts_Only_In_Its_Own_Form(string seconds, int granted, int asked, int expected)
    {
        var client = Client(_ => Task.FromResult(Json(HttpStatusCode.OK, $$"""
            {"reservationId":"{{Reservation}}","granted":{"inventory":true,"tradeSamples":{{granted}}},"tradeCheckCleanForSeconds":{{seconds}}}
            """)));

        var place = await client.ReserveAsync(
            new SteamReadReservationRequest(SteamReadClass.MARKET_BUY, SteamId, SteamId, asked, 4), default);

        Assert.Equal((SteamReadReservationStatus.Granted, expected), (place.Status, place.CleanForSeconds));
    }

    [Fact]
    public async Task More_Than_The_Person_May_Read_Is_Not_Accepted()
    {
        var client = Client(_ => Task.FromResult(Json(HttpStatusCode.OK, $$"""
            {"reservationId":"{{Reservation}}","granted":{"inventory":true,"tradeSamples":1} }
            """)));
        SteamReadReservationRequest Asking(int? maxReads) =>
            new(SteamReadClass.MARKET_BUY, SteamId, SteamId, 3, 4, maxReads);

        Assert.Equal(SteamReadReservationStatus.Unavailable, (await client.ReserveAsync(Asking(1), default)).Status);
        Assert.Equal(SteamReadReservationStatus.Granted, (await client.ReserveAsync(Asking(2), default)).Status);
        Assert.Equal(SteamReadReservationStatus.Granted, (await client.ReserveAsync(Asking(null), default)).Status);
    }

    public static TheoryData<int, string> UnusableAnswers => new()
    {
        { 200, "" },
        { 200, "null" },
        { 200, "[]" },
        { 200, "{}" },
        { 200, "{\"visibility\":\"PUBLIC\"" },
        { 200, "<html><body>Bad gateway</body></html>" },
        { 429, "{\"error\":\"Too many requests\"}" },
        { 500, "{\"error\":\"boom\"}" },
        { 502, "<html></html>" },
        { 503, "{}" },
        { 401, "{\"error\":\"Unauthorized\"}" },
        // The status and the body say different things.
        { 200, "{\"visibility\":\"PRIVATE\",\"code\":\"INVENTORY_PRIVATE\"}" },
        { 200, "{\"visibility\":\"NO_INVENTORY\"}" },
        { 422, "{\"error\":\"Unprocessable\"}" },
        { 404, "{\"error\":\"Not Found\"}" },
        { 404, "" },
        { 500, "{\"visibility\":\"PUBLIC\",\"items\":[],\"totalCount\":0}" },
        { 500, "{\"limited\":false,\"samples\":3,\"source\":\"live\"}" },
        { 500, "{\"limited\":true,\"samples\":1,\"source\":\"live\"}" },
        // A list that may not be whole.
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[]}" },
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":null,\"totalCount\":0}" },
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[" + Item + "],\"totalCount\":2}" },
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[" + Item + ",null],\"totalCount\":2}" },
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[" + Item + ",{\"classId\":\"2\",\"tradable\":true}],\"totalCount\":2}" },
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[{\"assetId\":1,\"classId\":\"2\",\"tradable\":true}],\"totalCount\":1}" },
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[{\"assetId\":\"1\",\"classId\":\"2\"}],\"totalCount\":1}" },
        // "complete" and the total say different things; or 0 items that may not be all.
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[" + Item + "],\"totalCount\":2,\"complete\":true}" },
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[" + Item + "],\"totalCount\":1,\"complete\":false}" },
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[" + Item + "],\"totalCount\":0,\"complete\":false}" },
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[" + Item + "],\"complete\":false}" },
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[],\"totalCount\":2,\"complete\":false}" },
        { 200, "{\"visibility\":\"PUBLIC\",\"items\":[],\"totalCount\":0}" },
        // Samples that were not granted, or are no number of samples.
        { 200, "{\"limited\":false,\"samples\":4,\"source\":\"live\"}" },
        { 200, "{\"limited\":false,\"samples\":-1,\"source\":\"live\"}" },
        { 200, "{\"limited\":false,\"samples\":\"3\",\"source\":\"live\"}" },
        { 200, "{\"limited\":false,\"source\":\"live\"}" },
        { 200, "{\"limited\":\"false\",\"samples\":3,\"source\":\"live\"}" },
        // A reservation that grants nothing, or more than was asked.
        { 200, "{\"reservationId\":\"6f1c2f0e-6c0b-4e55-9a51-0d5a1f0f8a11\",\"granted\":{\"inventory\":false,\"tradeSamples\":0}}" },
        { 200, "{\"reservationId\":\"6f1c2f0e-6c0b-4e55-9a51-0d5a1f0f8a11\",\"granted\":{\"inventory\":true,\"tradeSamples\":4}}" },
        { 200, "{\"reservationId\":\"nonsense\",\"granted\":{\"inventory\":true,\"tradeSamples\":3}}" },
        { 200, "{\"reservationId\":\"6f1c2f0e-6c0b-4e55-9a51-0d5a1f0f8a11\",\"granted\":true}" },
    };

    [Theory]
    [MemberData(nameof(UnusableAnswers))]
    public async Task An_Answer_That_Is_Not_Exact_Is_Unavailable(int status, string body) =>
        await AssertUnavailableAsync(Client(_ => Task.FromResult(Json((HttpStatusCode)status, body))));

    /// <summary>Only an explicit <c>complete: true</c> makes a list whole; an older service does not send it.</summary>
    [Theory]
    [InlineData(",\"totalCount\":1,\"complete\":true", true)]
    [InlineData(",\"totalCount\":2,\"complete\":false", false)]
    [InlineData(",\"totalCount\":1", false)]
    [InlineData(",\"totalCount\":1,\"complete\":null", false)]
    [InlineData(",\"totalCount\":1,\"complete\":\"true\"", false)]
    public async Task A_List_Is_Complete_Only_When_The_Service_Says_So(string rest, bool complete)
    {
        var client = Client(_ => Task.FromResult(Json(
            HttpStatusCode.OK, "{\"visibility\":\"PUBLIC\",\"items\":[" + Item + "]" + rest + "}")));

        var read = await client.ReadInventoryAsync(SteamId, Reservation, default);

        Assert.Equal((ReservedInventoryStatus.Read, 1, complete), (read.Status, read.Items.Count, read.IsComplete));
    }

    [Fact]
    public async Task A_Broken_Connection_Is_Unavailable() =>
        await AssertUnavailableAsync(Client(_ => throw new HttpRequestException("refused")));

    [Fact]
    public async Task A_Timeout_Is_Unavailable() =>
        await AssertUnavailableAsync(Client(
            async _ =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30));
                return Json(HttpStatusCode.OK, "{}");
            },
            timeout: TimeSpan.FromMilliseconds(50)));

    [Fact]
    public async Task A_Simulated_Answer_Is_Unavailable()
    {
        var bodies = new Queue<string>(
        [
            "{\"reservationId\":\"6f1c2f0e-6c0b-4e55-9a51-0d5a1f0f8a11\",\"granted\":{\"inventory\":true,\"tradeSamples\":3}}",
            "{\"visibility\":\"PUBLIC\",\"items\":[],\"totalCount\":0}",
            "{\"limited\":false,\"samples\":3,\"source\":\"live\"}",
        ]);

        await AssertUnavailableAsync(Client(_ =>
        {
            var response = Json(HttpStatusCode.OK, bodies.Dequeue());
            response.Headers.Add(SteamSimulatedAnswer.HeaderName, "1");
            return Task.FromResult(response);
        }));
    }

    [Fact]
    public async Task The_Callers_Cancellation_Is_Not_Swallowed()
    {
        using var cancelled = new CancellationTokenSource();
        var client = Client(_ =>
        {
            cancelled.Cancel();
            throw new TaskCanceledException();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ReadInventoryAsync(SteamId, Reservation, cancelled.Token));
    }

    private static async Task AssertUnavailableAsync(HttpReservedSteamReads client)
    {
        Assert.Equal(SteamReadReservation.Unavailable, await client.ReserveAsync(
            new SteamReadReservationRequest(SteamReadClass.MARKET_BUY, SteamId, SteamId, 3, 10), default));
        Assert.Equal(ReservedInventoryStatus.Unavailable,
            (await client.ReadInventoryAsync(SteamId, Reservation, default)).Status);
        Assert.Equal(ReservedTradeCheck.Unavailable,
            await client.ReadTradeSamplesAsync(SteamId, Reservation, 3, default));
    }

    private static HttpReservedSteamReads Client(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> answer, TimeSpan? timeout = null) => new(
        new HttpClient(new Handler(answer))
        {
            BaseAddress = new Uri("http://steam.test/"),
            Timeout = timeout ?? TimeSpan.FromSeconds(100),
        },
        Options.Create(new SteamSidecarOptions { InternalKey = "key" }), NullLogger<HttpReservedSteamReads>.Instance);

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(request).WaitAsync(cancellationToken);
    }
}
