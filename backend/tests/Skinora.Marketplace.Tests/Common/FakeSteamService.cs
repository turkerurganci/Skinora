using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Skinora.Steam.Application.Inventory;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Marketplace.Tests.Common;

/// <summary>
/// T186 — the Steam service behind the real client: its answers have the form of
/// <c>sidecar-steam/contracts/market-reads/answers.json</c>. A trade check that
/// arrives while one for the same account runs joins it, as the service does.
/// </summary>
public sealed class FakeSteamService : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, JsonObject> _reservations = [];
    private readonly Dictionary<string, Task<Answer>> _runningChecks = [];

    public sealed record Answer(int Status, JsonObject Body);

    /// <summary>The reservations asked for, in order.</summary>
    public List<JsonObject> Reservations { get; } = [];

    public int InventoryReads { get; private set; }

    /// <summary>Trade samples really read from Steam.</summary>
    public int SamplesRead { get; private set; }

    /// <summary>What is granted: (inventory, samples). By default everything asked for.</summary>
    public Func<bool, int, (bool Inventory, int Samples)> Grant { get; set; } = (inventory, samples) => (inventory, samples);

    /// <summary>Answers a reservation instead of granting it.</summary>
    public Answer? Refusal { get; set; }

    /// <summary>
    /// The 24-hour record of the buyer's trade check: how long it still holds. Used
    /// only for a caller that accepts it, as in the service.
    /// </summary>
    public int? CleanForSeconds { get; set; }

    /// <summary>Runs while a reservation is being made.</summary>
    public Func<Task>? Reserving { get; set; }

    public Func<Task<HttpResponseMessage>> Inventory { get; set; } = () => Task.FromResult(Items());

    /// <summary>The check's answer for the granted number of samples.</summary>
    public Func<int, Task<Answer>> TradeCheck { get; set; } = samples => Task.FromResult(Clean(samples));

    public HttpReservedSteamReads Client() => new(
        new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri("http://steam.test/"), Timeout = TimeSpan.FromSeconds(5) },
        Options.Create(new SteamSidecarOptions()), NullLogger<HttpReservedSteamReads>.Instance);

    // ---------------- answers ----------------

    public static Answer Busy(int seconds) => new(503, new JsonObject
    {
        ["code"] = "MARKET_QUEUE_BUSY",
        ["error"] = "busy",
        ["retryAfterSeconds"] = seconds,
    });

    public static Answer Blocked(int seconds) => new(503, new JsonObject
    {
        ["visibility"] = "UNAVAILABLE",
        ["code"] = "STEAM_RATE_LIMITED",
        ["error"] = "429",
        ["samples"] = 0,
        ["retryAfterSeconds"] = seconds,
    });

    public static Answer Clean(int samples) => new(200, new JsonObject
    {
        ["limited"] = false,
        ["samples"] = samples,
        ["source"] = "live",
    });

    public static Answer KnownClean() => new(200, new JsonObject
    {
        ["limited"] = false,
        ["samples"] = 0,
        ["source"] = "cache",
    });

    public static Answer Restricted() => new(200, new JsonObject
    {
        ["limited"] = true,
        ["samples"] = 1,
        ["source"] = "live",
    });

    public static Answer Unreadable(int samplesBefore) => new(503, new JsonObject
    {
        ["code"] = "STEAM_PROFILE_UNREADABLE",
        ["error"] = "html",
        ["samples"] = samplesBefore,
    });

    public static HttpResponseMessage Private() => Response(422, "{\"visibility\":\"PRIVATE\",\"code\":\"INVENTORY_PRIVATE\"}");

    public static HttpResponseMessage NoInventory() =>
        Response(404, "{\"visibility\":\"NO_INVENTORY\",\"code\":\"INVENTORY_NOT_FOUND\"}");

    public static HttpResponseMessage Items(params string[] assetIds) => List(assetIds, assetIds.Length, complete: true);

    /// <summary>Steam states one item more than it sends.</summary>
    public static HttpResponseMessage NotComplete(params string[] assetIds) =>
        List(assetIds, assetIds.Length + 1, complete: false);

    /// <summary>A service from before the field: it does not say whether the list is complete.</summary>
    public static HttpResponseMessage ItemsFromOldService(params string[] assetIds) =>
        List(assetIds, assetIds.Length, complete: null);

    private static HttpResponseMessage List(string[] assetIds, int total, bool? complete)
    {
        var body = new JsonObject
        {
            ["visibility"] = "PUBLIC",
            ["items"] = new JsonArray([.. assetIds.Select(id => new JsonObject
            {
                ["assetId"] = id,
                ["classId"] = "2",
                ["name"] = "AK-47 | Redline",
                ["marketHashName"] = "AK-47 | Redline (Field-Tested)",
                ["tradable"] = true,
            })]),
            ["totalCount"] = total,
            ["tradeableCount"] = assetIds.Length,
        };
        if (complete is not null) body["complete"] = complete;
        return Response(200, body.ToJsonString());
    }

    public static HttpResponseMessage Response(int status, string body) =>
        new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    // ---------------- the service ----------------

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Post)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            if (Reserving is not null) await Reserving().WaitAsync(cancellationToken);
            return Response(Reserve(body));
        }

        var reservation = request.RequestUri.Query.Split('=')[1];
        if (path.StartsWith("/api/inventory/", StringComparison.Ordinal))
        {
            Task<HttpResponseMessage> read;
            lock (_gate)
            {
                if (_reservations[reservation]["inventory"]?.GetValue<string>() != path.Split('/')[^1])
                    return Response(409, "{\"code\":\"RESERVATION_MISMATCH\"}");
                InventoryReads++;
                read = Inventory();
            }
            return await read.WaitAsync(cancellationToken);
        }

        return Response(await CheckAsync(path.Split('/')[^1], reservation).WaitAsync(cancellationToken));
    }

    private Answer Reserve(JsonObject body)
    {
        lock (_gate)
        {
            Reservations.Add(body);
            var asked = body["tradeSamples"]!.GetValue<int>();
            var known = asked > 0 && body["acceptKnownClean"]?.GetValue<bool>() == true ? CleanForSeconds : null;
            if (Refusal is not null) return WithRecord(Refusal, known);

            var atMost = body["maxReads"]?.GetValue<int>() ?? 4;
            asked = known is null ? Math.Min(asked, atMost) : 0;
            var (inventory, samples) = Grant(body["inventory"] is not null && asked < atMost, asked);
            var id = Guid.NewGuid().ToString();
            _reservations[id] = new JsonObject
            {
                ["inventory"] = inventory ? body["inventory"]!.GetValue<string>() : null,
                ["samples"] = samples,
            };
            return WithRecord(new Answer(200, new JsonObject
            {
                ["reservationId"] = id,
                ["granted"] = new JsonObject { ["inventory"] = inventory, ["tradeSamples"] = samples },
                ["expiresInSeconds"] = 20,
            }), known);
        }
    }

    private static Answer WithRecord(Answer answer, int? cleanForSeconds)
    {
        if (cleanForSeconds is null) return answer;
        var body = answer.Body.DeepClone().AsObject();
        body["tradeCheckCleanForSeconds"] = cleanForSeconds;
        return answer with { Body = body };
    }

    private async Task<Answer> CheckAsync(string steamId, string reservation)
    {
        Task<Answer>? running;
        Task<Answer> own;
        lock (_gate)
        {
            if (!_runningChecks.TryGetValue(steamId, out running))
            {
                own = TradeCheck(_reservations[reservation]["samples"]!.GetValue<int>());
                _runningChecks[steamId] = own;
            }
            else
            {
                own = running;
            }
        }

        var answer = await own;
        var body = answer.Body.DeepClone().AsObject();
        if (running is not null)
        {
            body["joined"] = true;
            body["samples"] = 0;
            return answer with { Body = body };
        }
        lock (_gate)
        {
            _runningChecks.Remove(steamId);
            SamplesRead += body["samples"]?.GetValue<int>() ?? 0;
        }
        return answer with { Body = body };
    }

    private static HttpResponseMessage Response(Answer answer) => Response(answer.Status, answer.Body.ToJsonString());
}
