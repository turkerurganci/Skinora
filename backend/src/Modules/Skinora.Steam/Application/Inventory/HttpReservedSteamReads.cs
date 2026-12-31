using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Steam.Application.Inventory;

/// <summary>
/// T186 — the marketplace's reads through the Steam service (08 §11.2, §11.3).
/// The answers it understands are the ones in
/// <c>sidecar-steam/contracts/market-reads/answers.json</c>, which the service's
/// own test produces.
/// </summary>
/// <remarks>
/// The status code and the body must agree; anything else is "unavailable".
/// No log line carries a SteamID (05 §12.11): the client is registered without
/// <c>HttpClient</c>'s own loggers, which write the request path.
/// </remarks>
public sealed class HttpReservedSteamReads : IReservedSteamReads
{
    public const string HttpClientName = "SteamSidecarReservedReads";

    private const string InternalKeyHeader = "X-Internal-Key";

    /// <summary>Used when the service names a refusal but not its length.</summary>
    private const int DefaultBusySeconds = 60;
    private const int DefaultBlockSeconds = 240;

    /// <summary>The longest the service keeps "clean" (08 §2.2a).</summary>
    private const int MaxCleanSeconds = 86_400;

    private readonly HttpClient _http;
    private readonly SteamSidecarOptions _options;
    private readonly ILogger<HttpReservedSteamReads> _logger;

    public HttpReservedSteamReads(
        HttpClient http, IOptions<SteamSidecarOptions> options, ILogger<HttpReservedSteamReads> logger)
    {
        _http = http;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<SteamReadReservation> ReserveAsync(
        SteamReadReservationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/inventory-queue/reservations")
        {
            Content = JsonContent.Create(new
            {
                queueClass = request.Class.ToString(),
                inventory = request.InventorySteamId,
                tradeCheck = request.TradeCheckSteamId,
                tradeSamples = request.TradeSamples,
                acceptKnownClean = request.TradeSamples > 0,
                maxReads = request.MaxReads,
                marketLimitPerMinute = request.MarketLimitPerMinute,
            }),
        };
        if (await SendAsync(message, "reservation", cancellationToken) is not { } answer)
            return SteamReadReservation.Unavailable;

        // Left out when the account is not known; anything unusual counts as that.
        var cleanFor = request.TradeSamples > 0
            ? Count(answer.Body, "tradeCheckCleanForSeconds", MaxCleanSeconds) ?? 0
            : 0;
        if (answer.Status == HttpStatusCode.ServiceUnavailable)
        {
            switch (answer.Code)
            {
                case "MARKET_QUEUE_BUSY":
                    return SteamReadReservation.Refused(
                        SteamReadReservationStatus.Busy, answer.RetryAfter(DefaultBusySeconds), cleanFor);
                case "STEAM_RATE_LIMITED":
                    return SteamReadReservation.Refused(
                        SteamReadReservationStatus.Blocked, answer.RetryAfter(DefaultBlockSeconds), cleanFor);
            }
        }
        else if (answer.Status == HttpStatusCode.OK
            && Guid.TryParse(answer.Text("reservationId"), out var id)
            && answer.Body.TryGetProperty("granted", out var granted)
            && Bool(granted, "inventory") is { } inventory
            && Count(granted, "tradeSamples", request.TradeSamples) is { } samples
            && (inventory || samples > 0)
            && (!inventory || request.InventorySteamId is not null)
            && samples + (inventory ? 1 : 0) <= (request.MaxReads ?? int.MaxValue))
        {
            return new SteamReadReservation(
                SteamReadReservationStatus.Granted, id, inventory, samples, 0,
                samples == 0 ? cleanFor : 0);
        }

        LogUnusable("reservation", answer);
        return SteamReadReservation.Unavailable;
    }

    public async Task<ReservedInventoryRead> ReadInventoryAsync(
        string steamId64, Guid reservationId, CancellationToken cancellationToken)
    {
        using var message = Get($"api/inventory/{steamId64}", reservationId);
        if (await SendAsync(message, "inventory", cancellationToken) is not { } answer)
            return ReservedInventoryRead.Unavailable;

        switch (answer.Status, answer.Text("visibility"))
        {
            case (HttpStatusCode.OK, "PUBLIC") when List(answer.Body) is { } list:
                return list;
            case (HttpStatusCode.UnprocessableEntity, "PRIVATE"):
                return ReservedInventoryRead.Private;
            case (HttpStatusCode.NotFound, "NO_INVENTORY"):
                return ReservedInventoryRead.NoInventory;
            case (HttpStatusCode.ServiceUnavailable, _) when answer.Code == "STEAM_RATE_LIMITED":
                return new ReservedInventoryRead(
                    ReservedInventoryStatus.Blocked, [], answer.RetryAfter(DefaultBlockSeconds));
            default:
                LogUnusable("inventory", answer);
                return ReservedInventoryRead.Unavailable;
        }
    }

    public async Task<ReservedTradeCheck> ReadTradeSamplesAsync(
        string steamId64, Guid reservationId, int grantedSamples, CancellationToken cancellationToken)
    {
        using var message = Get($"api/account-limited/{steamId64}", reservationId);
        if (await SendAsync(message, "trade-check", cancellationToken) is not { } answer)
            return ReservedTradeCheck.Unavailable;

        var joined = Bool(answer.Body, "joined") == true;
        // ⚠ PARA — a joined call's samples are reported by the call that made
        // them; counting them here would make one Steam answer two samples.
        var samples = joined ? 0 : Count(answer.Body, "samples", grantedSamples);
        if (samples is { } read)
        {
            if (answer.Status == HttpStatusCode.OK && Bool(answer.Body, "limited") is { } limited)
            {
                if (limited)
                    return new ReservedTradeCheck(ReservedTradeCheckStatus.Restricted, 0, false, !joined, 0);
                var known = !joined && read == 0 && answer.Text("source") == "cache";
                return new ReservedTradeCheck(
                    ReservedTradeCheckStatus.Clean, read, known, StartedReads: !joined && !known, 0);
            }
            if (answer.Status == HttpStatusCode.ServiceUnavailable)
            {
                // The service reads one sample after the other and stops at the
                // first failure. The failed one may have reached Steam.
                var unread = joined ? 0 : Math.Max(0, grantedSamples - read - 1);
                switch (answer.Code)
                {
                    case "STEAM_RATE_LIMITED":
                        return new ReservedTradeCheck(
                            ReservedTradeCheckStatus.Blocked, read, false, !joined,
                            answer.RetryAfter(DefaultBlockSeconds), unread);
                    case "STEAM_PROFILE_UNREADABLE":
                        LogUnusable("trade-check", answer);
                        return new ReservedTradeCheck(
                            ReservedTradeCheckStatus.Unavailable, read, false, !joined, 0, unread);
                }
            }
        }

        LogUnusable("trade-check", answer);
        return ReservedTradeCheck.Unavailable;
    }

    private static HttpRequestMessage Get(string path, Guid reservationId) =>
        new(HttpMethod.Get, $"{path}?reservationId={reservationId:D}");

    /// <summary>The answer with its JSON object, or null when there was none to read.</summary>
    private async Task<Answer?> SendAsync(
        HttpRequestMessage message, string call, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_options.InternalKey))
            message.Headers.TryAddWithoutValidation(InternalKeyHeader, _options.InternalKey);

        try
        {
            using var response = await _http.SendAsync(message, cancellationToken);
            if (SteamSimulatedAnswer.MustRefuse(response, _options, _logger, call, steamId: null))
                return null;

            var status = response.StatusCode;
            var json = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            try
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                    return new Answer(status, document.RootElement.Clone());
            }
            catch (JsonException)
            {
                // Reported below, without the body.
            }
            _logger.LogWarning("Steam service {Call} answered HTTP {Status} without a JSON object", call, (int)status);
            return null;
        }
        catch (Exception ex)
            when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The type only: the exception's text may name the address asked for.
            _logger.LogWarning("Steam service {Call} request failed ({Error})", call, ex.GetType().Name);
            return null;
        }
    }

    private void LogUnusable(string call, Answer answer) =>
        _logger.LogWarning(
            "Steam service {Call} answered HTTP {Status} {Code}: treated as unreadable",
            call, (int)answer.Status, answer.Code ?? "-");

    /// <summary>
    /// The list, or null when nothing can be learned from it. A service that does
    /// not say <c>complete</c> is not taken to have sent every item, and an empty
    /// list that may not be whole says nothing.
    /// </summary>
    private static ReservedInventoryRead? List(JsonElement body)
    {
        var complete = Bool(body, "complete");
        if (Items(body) is not { } items || Count(body, "totalCount", int.MaxValue) is not { } total) return null;
        if (complete == false ? total <= items.Count : total != items.Count) return null;
        if (items.Count == 0 && complete != true) return null;
        return new ReservedInventoryRead(ReservedInventoryStatus.Read, items, 0, IsComplete: complete == true);
    }

    private static List<InventoryItemSnapshot>? Items(JsonElement body)
    {
        if (!body.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array) return null;

        var items = new List<InventoryItemSnapshot>(list.GetArrayLength());
        foreach (var item in list.EnumerateArray())
        {
            // An item without its number would later read as "the item is gone",
            // so one of them spoils the whole list. A missing name does not.
            if (item.ValueKind != JsonValueKind.Object
                || String(item, "assetId") is not { Length: > 0 } assetId
                || String(item, "classId") is not { Length: > 0 } classId
                || Bool(item, "tradable") is not { } tradable
                || Properties(item) is not { } properties)
                return null;

            items.Add(new InventoryItemSnapshot(
                assetId, classId, String(item, "instanceId"),
                Name: String(item, "name") ?? string.Empty,
                MarketHashName: String(item, "marketHashName") ?? string.Empty,
                IconUrl: String(item, "iconUrl"),
                Exterior: String(item, "exterior"),
                Type: String(item, "type"),
                InspectLink: null,
                IsTradeable: tradable)
            { AssetProperties = properties });
        }
        return items;
    }

    /// <summary>The service leaves the field out when Steam sent none.</summary>
    private static List<InventoryAssetProperty>? Properties(JsonElement item)
    {
        if (!item.TryGetProperty("assetProperties", out var list)) return [];
        if (list.ValueKind != JsonValueKind.Array) return null;

        var properties = new List<InventoryAssetProperty>(list.GetArrayLength());
        foreach (var property in list.EnumerateArray())
        {
            if (Count(property, "propertyId", int.MaxValue) is not { } id) return null;
            properties.Add(new InventoryAssetProperty(
                id, String(property, "name") ?? string.Empty,
                String(property, "intValue"), String(property, "floatValue"), String(property, "stringValue")));
        }
        return properties;
    }

    private static string? String(JsonElement from, string name) =>
        from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? Bool(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value)
            ? value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null }
            : null;

    /// <summary>A whole number from 0 to <paramref name="max"/>; null for anything else.</summary>
    private static int? Count(JsonElement from, string name, int max) =>
        from.ValueKind == JsonValueKind.Object
        && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number) && number >= 0 && number <= max
            ? number
            : null;

    private sealed record Answer(HttpStatusCode Status, JsonElement Body)
    {
        public string? Code => String(Body, "code");

        public string? Text(string name) => String(Body, name);

        public int RetryAfter(int otherwise) =>
            Count(Body, "retryAfterSeconds", int.MaxValue) is { } seconds and > 0 ? seconds : otherwise;
    }
}
