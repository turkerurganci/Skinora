using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Skinora.Steam.Application.Inventory;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Steam.Tests.Contract;

/// <summary>
/// T186 — the Steam service's own answers to a marketplace read
/// (<c>sidecar-steam/contracts/market-reads/answers.json</c>, produced by the
/// real routes in <c>marketReads.test.ts</c>), read by the backend's client.
/// </summary>
[Trait("Category", "Contract")]
public class MarketReadsContractTests
{
    private const string SteamId = "76561198000000001";
    private static readonly Guid ReservationId = Guid.Parse("6f1c2f0e-6c0b-4e55-9a51-0d5a1f0f8a11");
    private static readonly JsonObject Answers = Load();

    [Theory]
    [InlineData("reservationPartial", SteamReadReservationStatus.Granted, false, 3, 0, 0)]
    [InlineData("reservationInventoryOnly", SteamReadReservationStatus.Granted, true, 0, 0, 0)]
    [InlineData("reservationKnownClean", SteamReadReservationStatus.Granted, true, 0, 0, 86_399)]
    [InlineData("reservationBusy", SteamReadReservationStatus.Busy, false, 0, 20, 0)]
    [InlineData("reservationKnownCleanBusy", SteamReadReservationStatus.Busy, false, 0, 20, 86_399)]
    [InlineData("reservationBlocked", SteamReadReservationStatus.Blocked, false, 0, 240, 0)]
    [InlineData("reservationKnownCleanBlocked", SteamReadReservationStatus.Blocked, false, 0, 240, 86_399)]
    [InlineData("reservationInvalid", SteamReadReservationStatus.Unavailable, false, 0, 0, 0)]
    public async Task Reservation(
        string answer, SteamReadReservationStatus status, bool inventory, int samples, int retryAfter, int cleanFor)
    {
        var place = await Client(answer).ReserveAsync(
            new SteamReadReservationRequest(SteamReadClass.MARKET_BUY, SteamId, SteamId, 3, 10), default);

        Assert.Equal(
            new SteamReadReservation(
                status, status == SteamReadReservationStatus.Granted ? ReservationId : Guid.Empty,
                inventory, samples, retryAfter, cleanFor),
            place);
    }

    /// <summary>The bodies <c>marketReads.test.ts</c> puts to the real queue are the ones sent from here.</summary>
    [Theory]
    [InlineData("purchase", SteamReadClass.MARKET_BUY, 3, 4)]
    [InlineData("purchaseWithOneReadLeft", SteamReadClass.MARKET_BUY, 3, 1)]
    [InlineData("purchaseOfStoredBuyer", SteamReadClass.MARKET_BUY, 0, 1)]
    [InlineData("approval", SteamReadClass.MARKET_APPROVE, 3, null)]
    [InlineData("publish", SteamReadClass.MARKET_PUBLISH, 0, null)]
    public async Task Request(string name, SteamReadClass readClass, int samples, int? maxReads)
    {
        var requests = Load("requests.json");
        var service = new OneAnswer(Answers["reservationInvalid"]!);

        await Client(service).ReserveAsync(
            new SteamReadReservationRequest(
                readClass, SteamId, samples > 0 ? "76561198000000002" : null, samples, 4, maxReads), default);

        Assert.True(JsonNode.DeepEquals(requests[name], JsonNode.Parse(service.Asked!)), service.Asked);
        Assert.Equal(5, requests.Count);
    }

    [Theory]
    [InlineData("inventoryPublic", ReservedInventoryStatus.Read, 0, true)]
    [InlineData("inventoryNotComplete", ReservedInventoryStatus.Read, 0)]
    [InlineData("inventoryEmpty", ReservedInventoryStatus.Read, 0, true)]
    [InlineData("inventoryWithoutTotal", ReservedInventoryStatus.Unavailable, 0)]
    [InlineData("inventoryPrivate", ReservedInventoryStatus.Private, 0)]
    [InlineData("inventoryNone", ReservedInventoryStatus.NoInventory, 0)]
    [InlineData("inventoryBlocked", ReservedInventoryStatus.Blocked, 240)]
    [InlineData("inventorySteamError", ReservedInventoryStatus.Unavailable, 0)]
    [InlineData("reservationExpired", ReservedInventoryStatus.Unavailable, 0)]
    [InlineData("reservationMismatch", ReservedInventoryStatus.Unavailable, 0)]
    public async Task Inventory(
        string answer, ReservedInventoryStatus status, int retryAfter, bool complete = false)
    {
        var read = await Client(answer).ReadInventoryAsync(SteamId, ReservationId, default);

        Assert.Equal((status, retryAfter, complete), (read.Status, read.RetryAfterSeconds, read.IsComplete));
        Assert.Equal(answer is "inventoryPublic" or "inventoryNotComplete", read.Items.Count > 0);
    }

    [Fact]
    public async Task Inventory_Item_Keeps_What_A_Listing_Needs()
    {
        var read = await Client("inventoryPublic").ReadInventoryAsync(SteamId, ReservationId, default);
        var sent = Answers["inventoryPublic"]!["body"]!["items"]!.AsArray();

        Assert.Equal(sent.Count, read.Items.Count);
        var item = read.Items[0];
        Assert.Equal(
            ("27348562891", "310776557", "302028390", "AK-47 | Redline (Field-Tested)", "Field-Tested", true),
            (item.AssetId, item.ClassId, item.InstanceId, item.MarketHashName, item.Exterior, item.IsTradeable));
        Assert.Equal(
            sent[0]!["assetProperties"]!.AsArray().Select(p => p!["propertyId"]!.GetValue<int>()),
            item.AssetProperties.Select(p => p.PropertyId));
        Assert.NotEmpty(item.AssetProperties);
    }

    [Theory]
    //                                   status                                samples known  started retry unread
    [InlineData("tradeClean", ReservedTradeCheckStatus.Clean, 2, false, true, 0, 0)]
    [InlineData("tradeKnownClean", ReservedTradeCheckStatus.Clean, 0, true, false, 0, 0)]
    [InlineData("tradeJoined", ReservedTradeCheckStatus.Clean, 0, false, false, 0, 0)]
    [InlineData("tradeRestricted", ReservedTradeCheckStatus.Restricted, 0, false, true, 0, 0)]
    [InlineData("tradeBlocked", ReservedTradeCheckStatus.Blocked, 0, false, true, 240, 2)]
    [InlineData("tradeUnreadableAfterOne", ReservedTradeCheckStatus.Unavailable, 1, false, true, 0, 1)]
    [InlineData("tradeReservationExpired", ReservedTradeCheckStatus.Unavailable, 0, false, true, 0, 2)]
    [InlineData("reservationMismatch", ReservedTradeCheckStatus.Unavailable, 0, false, true, 0, 0)]
    public async Task Trade_Check(
        string answer, ReservedTradeCheckStatus status, int samples, bool known, bool started, int retryAfter, int unread)
    {
        var check = await Client(answer).ReadTradeSamplesAsync(SteamId, ReservationId, 3, default);

        Assert.Equal(new ReservedTradeCheck(status, samples, known, started, retryAfter, unread), check);
    }

    /// <summary>A new example in the file has to be read by a test here.</summary>
    [Fact]
    public void Every_Example_Is_Covered()
    {
        var covered = GetType().GetMethods()
            .Where(m => m.Name != nameof(Request))
            .SelectMany(m => m.GetCustomAttributes(typeof(InlineDataAttribute), false).Cast<InlineDataAttribute>()
                .SelectMany(a => a.GetData(m)))
            .Select(row => (string)row[0])
            .ToHashSet();

        Assert.Equal(Answers.Select(a => a.Key).Order(), covered.Order());
    }

    private static HttpReservedSteamReads Client(string answer) => Client(new OneAnswer(Answers[answer]!));

    private static HttpReservedSteamReads Client(OneAnswer service) => new(
        new HttpClient(service) { BaseAddress = new Uri("http://steam.test/") },
        Options.Create(new SteamSidecarOptions()), NullLogger<HttpReservedSteamReads>.Instance);

    private sealed class OneAnswer(JsonNode answer) : HttpMessageHandler
    {
        /// <summary>The body of the last request.</summary>
        public string? Asked { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage((HttpStatusCode)answer["status"]!.GetValue<int>())
            {
                Content = new StringContent(answer["body"]!.ToJsonString(), Encoding.UTF8, "application/json"),
            };
        }
    }

    private static JsonObject Load(string name = "answers.json")
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var file = Path.Combine(dir.FullName, "sidecar-steam", "contracts", "market-reads", name);
            if (File.Exists(file)) return JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        }
        throw new InvalidOperationException("The Steam service's contract files were not found above the test output.");
    }
}
