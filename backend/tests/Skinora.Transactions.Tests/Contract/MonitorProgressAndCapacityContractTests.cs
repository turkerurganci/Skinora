using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.Enums;
using Skinora.Shared.Notifications;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;

namespace Skinora.Transactions.Tests.Contract;

/// <summary>
/// T198 (08 §11.4, §11.5, ⚠ PARA) — the backend's side of
/// <c>POST /api/monitor/progress</c> and <c>GET /api/transfer/outflow-capacity</c>,
/// against the example bodies the Ethereum service's own handler test produces
/// (<c>sidecar-ethereum/contracts/</c>). Every way an answer can fail reads as
/// "wait" (progress) or "no room" (capacity).
/// </summary>
public sealed class MonitorProgressAndCapacityContractTests
{
    private const string OkAddress = "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed";

    private static readonly string MaxDecimal = decimal.MaxValue.ToString(CultureInfo.InvariantCulture);

    /// <summary>The examples' <c>readAt</c>.</summary>
    private static readonly DateTimeOffset ReadAt = new(2026, 12, 27, 18, 20, 5, TimeSpan.Zero);

    // ---- POST /api/monitor/progress ----

    [Fact]
    public async Task Progress_SendsTheBodyTheServiceAccepts_AndReadsTheFourStates()
    {
        var expected = Load("monitor-progress", "request.json");
        var addresses = expected["addresses"]!.AsArray().Select(a => a!.GetValue<string>()).ToList();
        var service = new Service(HttpStatusCode.OK, Load("monitor-progress", "response.json").ToJsonString());

        var result = await service.Client().ReadMonitorProgressAsync(addresses, default);

        var (method, path, body) = Assert.Single(service.Requests);
        Assert.Equal((HttpMethod.Post, "/api/monitor/progress"), (method, path));
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(body!)), body);

        Assert.Equal(
            new DepositMonitorProgress(
                DepositMonitorState.Ok, new DateTime(2026, 12, 27, 18, 5, 11, DateTimeKind.Utc), 21_500_031),
            result.For(addresses[0]));
        Assert.Equal(DateTimeKind.Utc, result.For(addresses[0]).DeliveredThroughUtc!.Value.Kind);
        Assert.Equal(new DepositMonitorProgress(DepositMonitorState.CatchingUp, null, null), result.For(addresses[1]));
        Assert.Equal(new DepositMonitorProgress(DepositMonitorState.RefusedEvent, null, null), result.For(addresses[2]));
        Assert.Equal(new DepositMonitorProgress(DepositMonitorState.NotWatched, null, null), result.For(addresses[3]));
        Assert.Empty(service.Alarms);
    }

    [Fact]
    public async Task Progress_TheAddressIsFound_WhateverItsLetterCase()
    {
        var service = new Service(HttpStatusCode.OK, Progress());

        var result = await service.Client().ReadMonitorProgressAsync([OkAddress.ToLowerInvariant()], default);

        Assert.Equal(DepositMonitorState.Ok, result.For(OkAddress.ToLowerInvariant()).State);
        Assert.Equal(DepositMonitorState.Ok, result.For(OkAddress).State);
    }

    public static TheoryData<string, HttpStatusCode, string> FaultyProgress() => new()
    {
        { "401", HttpStatusCode.Unauthorized, Progress() },
        { "400", HttpStatusCode.BadRequest, Progress() },
        { "404", HttpStatusCode.NotFound, Progress() },
        { "501", HttpStatusCode.NotImplemented, Progress() },
        { "500", HttpStatusCode.InternalServerError, Progress() },
        { "502", HttpStatusCode.BadGateway, Progress() },
        { "503", HttpStatusCode.ServiceUnavailable, Progress() },
        { "202, not 200", HttpStatusCode.Accepted, Progress() },
        { "empty body", HttpStatusCode.OK, "" },
        { "not JSON", HttpStatusCode.OK, "<html></html>" },
        { "cut JSON", HttpStatusCode.OK, Progress()[..^20] },
        { "null", HttpStatusCode.OK, "null" },
        { "a list", HttpStatusCode.OK, "[]" },
        { "nothing in it", HttpStatusCode.OK, "{}" },
        { "no addresses", HttpStatusCode.OK, Progress(b => b.Remove("addresses")) },
        { "addresses null", HttpStatusCode.OK, Progress(b => b["addresses"] = null) },
        { "addresses a text", HttpStatusCode.OK, Progress(b => b["addresses"] = "x") },
        { "null row", HttpStatusCode.OK, Progress(b => b["addresses"] = new JsonArray(null, null)) },
        { "the address missing", HttpStatusCode.OK, Progress(b => b["addresses"] = new JsonArray()) },
        { "another address", HttpStatusCode.OK, Row(r => r["address"] = "0xfB6916095ca1df60bB79Ce92cE3Ea74c37c5d359") },
        { "address null", HttpStatusCode.OK, Row(r => r["address"] = null) },
        { "the address twice", HttpStatusCode.OK, Progress(b => b["addresses"]!.AsArray().Add(b["addresses"]![0]!.DeepClone())) },
        { "network missing", HttpStatusCode.OK, Progress(b => b.Remove("network")) },
        { "network null", HttpStatusCode.OK, Progress(b => b["network"] = null) },
        { "network TRON", HttpStatusCode.OK, Progress(b => b["network"] = "TRON") },
        { "unknown state", HttpStatusCode.OK, Row(r => r["state"] = "DONE") },
        { "state in lower case", HttpStatusCode.OK, Row(r => r["state"] = "ok") },
        { "state null", HttpStatusCode.OK, Row(r => r["state"] = null) },
        { "OK without a time", HttpStatusCode.OK, Row(r => r["deliveredThroughTime"] = null) },
        { "OK without a block", HttpStatusCode.OK, Row(r => r["deliveredThroughBlock"] = null) },
        { "OK with block 0", HttpStatusCode.OK, Row(r => r["deliveredThroughBlock"] = "0") },
        { "OK with a negative block", HttpStatusCode.OK, Row(r => r["deliveredThroughBlock"] = "-1") },
        { "time without a zone", HttpStatusCode.OK, Row(r => r["deliveredThroughTime"] = "2026-12-27T18:05:11") },
        { "time with an offset", HttpStatusCode.OK, Row(r => r["deliveredThroughTime"] = "2026-12-27T18:05:11+03:00") },
        { "time not a time", HttpStatusCode.OK, Row(r => r["deliveredThroughTime"] = "soon") },
        { "time a number", HttpStatusCode.OK, Row(r => r["deliveredThroughTime"] = 1_798_000_000) },
        { "time after the read", HttpStatusCode.OK, Row(r => r["deliveredThroughTime"] = "2026-12-27T18:20:06Z") },
        { "readAt missing", HttpStatusCode.OK, Progress(b => b.Remove("readAt")) },
        { "readAt unreadable", HttpStatusCode.OK, Progress(b => b["readAt"] = "now") },
        { "61 s old", HttpStatusCode.OK, Progress(b => b["readAt"] = "2026-12-27T18:19:04Z") },
        { "6 s ahead of our clock", HttpStatusCode.OK, Progress(b => b["readAt"] = "2026-12-27T18:20:11Z") },
    };

    [Theory]
    [MemberData(nameof(FaultyProgress))]
    public async Task Progress_EveryFaultyAnswer_IsWait(string fault, HttpStatusCode status, string body)
    {
        var result = await new Service(status, body).Client().ReadMonitorProgressAsync([OkAddress], default);

        Assert.True(DepositMonitorProgress.Unreadable == result.For(OkAddress), fault);
    }

    [Fact]
    public async Task Progress_AControlAnswer_IsRead_SoTheFaultsAboveAreTheReason()
    {
        var result = await new Service(HttpStatusCode.OK, Progress()).Client()
            .ReadMonitorProgressAsync([OkAddress], default);

        Assert.Equal(DepositMonitorState.Ok, result.For(OkAddress).State);
    }

    [Fact]
    public async Task Progress_ATimeAheadOfOurClock_IsWait_EvenIfTheServiceAgreesWithItself()
    {
        // The service's clock runs 4 s ahead, inside the tolerance; its block time still may not pass ours.
        var body = Progress(b =>
        {
            b["readAt"] = "2026-12-27T18:20:09Z";
            b["addresses"]![0]!["deliveredThroughTime"] = "2026-12-27T18:20:08Z";
        });

        var result = await new Service(HttpStatusCode.OK, body).Client().ReadMonitorProgressAsync([OkAddress], default);

        Assert.Equal(DepositMonitorProgress.Unreadable, result.For(OkAddress));
    }

    [Fact]
    public async Task Progress_ATimeAfterTheRead_IsWait_EvenIfOurClockHasPassedIt()
    {
        // Read 30 s ago: a time 20 s later than that is in our past, and the service cannot have known it.
        var body = Progress(b =>
        {
            b["readAt"] = "2026-12-27T18:19:35Z";
            b["addresses"]![0]!["deliveredThroughTime"] = "2026-12-27T18:19:55Z";
        });

        var result = await new Service(HttpStatusCode.OK, body).Client().ReadMonitorProgressAsync([OkAddress], default);

        Assert.Equal(DepositMonitorProgress.Unreadable, result.For(OkAddress));
    }

    [Theory]
    [InlineData("CATCHING_UP", DepositMonitorState.CatchingUp)]
    [InlineData("REFUSED_EVENT", DepositMonitorState.RefusedEvent)]
    [InlineData("NOT_WATCHED", DepositMonitorState.NotWatched)]
    public async Task Progress_AStateOtherThanOk_NeverCarriesATime(string state, DepositMonitorState expected)
    {
        var body = Row(r => r["state"] = state); // the row still has the OK row's block and time

        var result = await new Service(HttpStatusCode.OK, body).Client().ReadMonitorProgressAsync([OkAddress], default);

        Assert.Equal(new DepositMonitorProgress(expected, null, null), result.For(OkAddress));
    }

    [Fact]
    public async Task Progress_MoreThan100Addresses_AreAskedInParts_AndAFailedPartWaits()
    {
        var addresses = Enumerable.Range(1, 150).Select(i => "0x" + i.ToString("x40")).ToList();
        var service = new Service(request =>
        {
            var asked = JsonNode.Parse(request)!["addresses"]!.AsArray().Select(a => a!.GetValue<string>()).ToList();
            Assert.InRange(asked.Count, 1, 100);
            if (asked.Count < 100) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return Json(HttpStatusCode.OK, Progress(b => b["addresses"] = new JsonArray(asked.Select(a => (JsonNode)new JsonObject
            {
                ["address"] = a,
                ["state"] = "OK",
                ["deliveredThroughBlock"] = "5",
                ["deliveredThroughTime"] = "2026-12-27T18:05:11Z",
            }).ToArray())));
        });

        var result = await service.Client().ReadMonitorProgressAsync([.. addresses, addresses[0].ToUpperInvariant().Replace('X', 'x')], default);

        Assert.Equal(2, service.Requests.Count);
        Assert.All(addresses[..100], a => Assert.Equal(DepositMonitorState.Ok, result.For(a).State));
        Assert.All(addresses[100..], a => Assert.Equal(DepositMonitorState.Unreadable, result.For(a).State));
    }

    [Fact]
    public async Task Progress_NoAddresses_AsksNothing()
    {
        var service = new Service(HttpStatusCode.OK, Progress());

        await service.Client().ReadMonitorProgressAsync([], default);

        Assert.Empty(service.Requests);
    }

    // ---- GET /api/transfer/outflow-capacity ----

    [Fact]
    public async Task Capacity_ReadsTheServicesExample()
    {
        var service = new Service(HttpStatusCode.OK, Load("outflow-capacity", "response.json").ToJsonString());

        var capacity = await service.Client().ReadOutflowCapacityAsync(default);

        Assert.Equal((HttpMethod.Get, "/api/transfer/outflow-capacity", null), Assert.Single(service.Requests));
        Assert.Equal(new OutflowCapacity(9_000m, 2_450m, 120m, 6_430m, 3_000m, ReadAt.UtcDateTime), capacity);
        Assert.Empty(service.Alarms);
    }

    public static TheoryData<string, HttpStatusCode, string> FaultyCapacity() => new()
    {
        { "401", HttpStatusCode.Unauthorized, Capacity() },
        { "404", HttpStatusCode.NotFound, Capacity() },
        { "500", HttpStatusCode.InternalServerError, Capacity() },
        { "503 unavailable", HttpStatusCode.ServiceUnavailable, "{\"error\":\"OUTFLOW_HISTORY_UNAVAILABLE\"}" },
        { "503 incomplete", HttpStatusCode.ServiceUnavailable, "{\"error\":\"OUTFLOW_HISTORY_INCOMPLETE\"}" },
        { "503 not configured", HttpStatusCode.ServiceUnavailable, "{\"error\":\"TRANSFER_LIMIT_NOT_CONFIGURED\"}" },
        { "503 with a good body", HttpStatusCode.ServiceUnavailable, Capacity() },
        { "202, not 200", HttpStatusCode.Accepted, Capacity() },
        { "empty body", HttpStatusCode.OK, "" },
        { "not JSON", HttpStatusCode.OK, "<html></html>" },
        { "cut JSON", HttpStatusCode.OK, Capacity()[..^10] },
        { "null", HttpStatusCode.OK, "null" },
        { "an error with 200", HttpStatusCode.OK, "{\"network\":\"ETHEREUM\",\"error\":\"OUTFLOW_HISTORY_UNAVAILABLE\"}" },
        { "network missing", HttpStatusCode.OK, Capacity(b => b.Remove("network")) },
        { "network TRON", HttpStatusCode.OK, Capacity(b => b["network"] = "TRON") },
        { "network in lower case", HttpStatusCode.OK, Capacity(b => b["network"] = "ethereum") },
        { "another token", HttpStatusCode.OK, Capacity(b => b["token"] = "USDC") },
        { "token missing", HttpStatusCode.OK, Capacity(b => b.Remove("token")) },
        { "another window", HttpStatusCode.OK, Capacity(b => b["windowHours"] = 1) },
        { "window missing", HttpStatusCode.OK, Capacity(b => b.Remove("windowHours")) },
        { "cap missing", HttpStatusCode.OK, Capacity(b => b.Remove("dailyCap")) },
        { "used missing", HttpStatusCode.OK, Capacity(b => b.Remove("usedOnChain")) },
        { "in flight missing", HttpStatusCode.OK, Capacity(b => b.Remove("inFlight")) },
        { "remaining missing", HttpStatusCode.OK, Capacity(b => b.Remove("remaining")) },
        { "single cap missing", HttpStatusCode.OK, Capacity(b => b.Remove("maxSingleTransfer")) },
        { "remaining larger than its parts", HttpStatusCode.OK, Capacity(b => b["remaining"] = "6430.01") },
        { "remaining smaller than its parts", HttpStatusCode.OK, Capacity(b => b["remaining"] = "643.00") },
        { "negative in flight that agrees", HttpStatusCode.OK, Capacity(b => { b["inFlight"] = "-120.00"; b["remaining"] = "6670.00"; }) },
        { "thousands separator", HttpStatusCode.OK, Capacity(b => b["maxSingleTransfer"] = "3,000.00") },
        { "exponent", HttpStatusCode.OK, Capacity(b => b["maxSingleTransfer"] = "3e3") },
        { "a number, not a text", HttpStatusCode.OK, Capacity(b => b["maxSingleTransfer"] = 3000) },
        { "too large to hold", HttpStatusCode.OK, Capacity(b => b["maxSingleTransfer"] = new string('9', 40)) },
        { "parts too large to add up", HttpStatusCode.OK, Capacity(b => { b["usedOnChain"] = MaxDecimal; b["inFlight"] = MaxDecimal; b["remaining"] = "0.00"; }) },
        { "readAt missing", HttpStatusCode.OK, Capacity(b => b.Remove("readAt")) },
        { "readAt without a zone", HttpStatusCode.OK, Capacity(b => b["readAt"] = "2026-12-27T18:20:05") },
        { "61 s old", HttpStatusCode.OK, Capacity(b => b["readAt"] = "2026-12-27T18:19:04Z") },
        { "6 s ahead of our clock", HttpStatusCode.OK, Capacity(b => b["readAt"] = "2026-12-27T18:20:11Z") },
    };

    [Theory]
    [MemberData(nameof(FaultyCapacity))]
    public async Task Capacity_EveryFaultyAnswer_IsNoRoom(string fault, HttpStatusCode status, string body)
    {
        Assert.True(await new Service(status, body).Client().ReadOutflowCapacityAsync(default) is null, fault);
    }

    [Theory]
    [InlineData("2026-12-27T18:19:05Z")] // exactly 60 s old
    [InlineData("2026-12-27T18:20:10Z")] // 5 s ahead
    [InlineData("2026-12-27T18:20:05.123Z")]
    public async Task Capacity_InsideTheAgeLimit_IsRead(string readAt)
    {
        var service = new Service(HttpStatusCode.OK, Capacity(b => b["readAt"] = readAt));

        Assert.NotNull(await service.Client().ReadOutflowCapacityAsync(default));
    }

    [Fact]
    public async Task Capacity_AgesAfterItWasRead()
    {
        var capacity = await new Service(HttpStatusCode.OK, Capacity()).Client().ReadOutflowCapacityAsync(default);

        Assert.True(capacity!.IsFreshAt(ReadAt.UtcDateTime.AddSeconds(60)));
        Assert.False(capacity.IsFreshAt(ReadAt.UtcDateTime.AddSeconds(61)));
        Assert.False(capacity.IsFreshAt(ReadAt.UtcDateTime.AddSeconds(-6)));
    }

    [Fact]
    public async Task Capacity_NothingLeft_IsZero_NotNegative()
    {
        var service = new Service(HttpStatusCode.OK, Capacity(b =>
        {
            b["usedOnChain"] = "9500.00";
            b["remaining"] = "0.00";
        }));

        Assert.Equal(0m, (await service.Client().ReadOutflowCapacityAsync(default))!.Remaining);
    }

    // ---- both ----

    [Fact]
    public async Task AnotherNetworksAnswer_RaisesTheMoneyAlarm()
    {
        var capacity = new Service(HttpStatusCode.OK, Capacity(b => b["network"] = "TRON"));
        var progress = new Service(HttpStatusCode.OK, Progress(b => b["network"] = "TRON"));

        Assert.Null(await capacity.Client().ReadOutflowCapacityAsync(default));
        await progress.Client().ReadMonitorProgressAsync([OkAddress], default);

        Assert.Equal([HttpBlockchainSidecarClient.WrongNetworkAlarmKind], capacity.Alarms);
        Assert.Equal([HttpBlockchainSidecarClient.WrongNetworkAlarmKind], progress.Alarms);
    }

    [Fact]
    public async Task AFaultThatNamesNoOtherNetwork_RaisesNoAlarm()
    {
        foreach (var (status, body) in new[]
                 {
                     (HttpStatusCode.OK, "{}"),
                     (HttpStatusCode.OK, "not json"),
                     (HttpStatusCode.ServiceUnavailable, Capacity(b => b["network"] = "TRON")),
                 })
        {
            var service = new Service(status, body);
            Assert.Null(await service.Client().ReadOutflowCapacityAsync(default));
            Assert.Empty(service.Alarms);
        }
    }

    public static TheoryData<Exception> NoAnswer() => new()
    {
        new HttpRequestException("connection refused"),
        new TaskCanceledException("timeout", new TimeoutException()),
        new IOException("connection reset while reading the body"),
    };

    [Theory]
    [MemberData(nameof(NoAnswer))]
    public async Task NoAnswerAtAll_IsWait_AndNoRoom(Exception failure)
    {
        var client = new Service(_ => throw failure).Client();

        Assert.Equal(DepositMonitorState.Unreadable,
            (await client.ReadMonitorProgressAsync([OkAddress], default)).For(OkAddress).State);
        Assert.Null(await client.ReadOutflowCapacityAsync(default));
    }

    [Fact]
    public async Task AServiceThatAnswersTooLate_IsWait_AndNoRoom()
    {
        var client = new Service(HttpStatusCode.OK, Progress(), delay: TimeSpan.FromSeconds(30))
            .Client(timeout: TimeSpan.FromMilliseconds(100));

        Assert.Equal(DepositMonitorState.Unreadable,
            (await client.ReadMonitorProgressAsync([OkAddress], default)).For(OkAddress).State);
        Assert.Null(await client.ReadOutflowCapacityAsync(default));
    }

    [Fact]
    public async Task TronAndAnUnconfiguredNetwork_AreNotAsked_AndWait()
    {
        var service = new Service(HttpStatusCode.OK, Progress());
        IBlockchainSidecarClient[] clients =
        [
            service.Client(BlockchainNetwork.TRON),
            new UnconfiguredBlockchainService(BlockchainNetwork.ETHEREUM, NullLogger.Instance),
        ];

        foreach (var client in clients)
        {
            Assert.Equal(DepositMonitorProgress.Unreadable,
                (await client.ReadMonitorProgressAsync([OkAddress], default)).For(OkAddress));
            Assert.Null(await client.ReadOutflowCapacityAsync(default));
        }

        Assert.Empty(service.Requests);
    }

    // ---- helpers ----

    /// <summary>The example answer with only its OK row, changed by the test.</summary>
    private static string Progress(Action<JsonObject>? change = null)
    {
        var body = Load("monitor-progress", "response.json").AsObject();
        body["addresses"] = new JsonArray(body["addresses"]![0]!.DeepClone());
        change?.Invoke(body);
        return body.ToJsonString();
    }

    private static string Row(Action<JsonObject> change) =>
        Progress(b => change(b["addresses"]![0]!.AsObject()));

    private static string Capacity(Action<JsonObject>? change = null)
    {
        var body = Load("outflow-capacity", "response.json").AsObject();
        change?.Invoke(body);
        return body.ToJsonString();
    }

    private static JsonNode Load(string directory, string file)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "sidecar-ethereum", "contracts", directory, file);
            if (File.Exists(path)) return JsonNode.Parse(File.ReadAllText(path))!;
        }

        throw new FileNotFoundException($"sidecar-ethereum/contracts/{directory}/{file}");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Service(Func<string, HttpResponseMessage> answer, TimeSpan delay = default)
        : HttpMessageHandler, IAdminMoneyAlarmObserver
    {
        public Service(HttpStatusCode status, string body, TimeSpan delay = default)
            : this(_ => Json(status, body), delay)
        {
        }

        public List<(HttpMethod Method, string Path, string? Body)> Requests { get; } = [];

        public List<string> Alarms { get; } = [];

        public void Raised(string kind) => Alarms.Add(kind);

        public HttpBlockchainSidecarClient Client(
            BlockchainNetwork network = BlockchainNetwork.ETHEREUM, TimeSpan? timeout = null)
        {
            var http = new HttpClient(this, disposeHandler: false)
            {
                BaseAddress = new Uri("http://service.test"),
                Timeout = timeout ?? TimeSpan.FromSeconds(10),
            };
            return new HttpBlockchainSidecarClient(
                network, http, http, new BlockchainSidecarOptions { InternalKey = "k" },
                NullLogger<HttpBlockchainSidecarClient>.Instance, this, new FakeTimeProvider(ReadAt));
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("k", Assert.Single(request.Headers.GetValues("X-Internal-Key")));
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!.AbsolutePath, body));
            if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken);
            return answer(body ?? "");
        }
    }
}
