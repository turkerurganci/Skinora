using System.Text.Json;
using System.Text.RegularExpressions;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.API.Services.Telemetry;

/// <summary>One accepted sign. <paramref name="Kind"/> is null for a heartbeat.</summary>
public sealed record VisitSign(
    VisitEventKind? Kind,
    string RouteKey,
    Guid? TransactionId,
    string? ActionKey,
    string? Detail,
    int AgeMs);

/// <summary>
/// The parsed body of <c>POST /telemetry/events</c> (07 §10.4). Parsed by hand
/// rather than model-bound: one bad event is dropped on its own instead of
/// failing the batch, and nothing the parser rejects is echoed or logged.
/// </summary>
public sealed partial record VisitEventBatch(
    Guid ClientVisitId,
    string Locale,
    string? ReferrerHost,
    IReadOnlyList<VisitSign> Signs)
{
    public const int MaxBodyBytes = 16 * 1024;
    public const int MaxEvents = 50;
    public const int MaxAgeMs = 60_000;
    public const string Heartbeat = "HEARTBEAT";

    /// <summary>Null when the envelope itself is unusable.</summary>
    public static VisitEventBatch? TryParse(ReadOnlyMemory<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!Guid.TryParse(Text(root, "visitId"), out var visitId) || visitId == Guid.Empty) return null;

            var locale = Text(root, "locale");
            if (!SupportedLanguages.IsSupported(locale)) return null;

            if (!root.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array)
                return null;

            var signs = new List<VisitSign>();
            foreach (var element in events.EnumerateArray().Take(MaxEvents))
            {
                if (TryParseSign(element) is { } sign) signs.Add(sign);
            }

            return new VisitEventBatch(
                visitId, locale!.ToLowerInvariant(), NormalizeHost(Text(root, "referrerHost")), signs);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static VisitSign? TryParseSign(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;

        var age = element.TryGetProperty("ageMs", out var ageElement)
            && ageElement.ValueKind == JsonValueKind.Number
            && ageElement.TryGetDouble(out var rawAge)
                ? (int)Math.Clamp(rawAge, 0, MaxAgeMs)
                : 0;

        var kindText = Text(element, "kind");
        if (kindText == Heartbeat)
            return new VisitSign(null, string.Empty, null, null, null, age);

        // Enum.TryParse would also accept "0" and "page_view".
        if (kindText is null
            || !Enum.GetNames<VisitEventKind>().Contains(kindText, StringComparer.Ordinal))
        {
            return null;
        }
        var kind = Enum.Parse<VisitEventKind>(kindText);

        var routeKey = Text(element, "routeKey");
        if (routeKey is null || !TelemetryCatalog.RouteKeys.Contains(routeKey)) return null;

        var actionKey = Text(element, "actionKey");
        if (kind == VisitEventKind.ACTION)
        {
            if (actionKey is null || !TelemetryCatalog.ActionKeys.Contains(actionKey)) return null;
        }
        else
        {
            actionKey = null;
        }

        // A detail that is not code-shaped is what could carry typed text, so
        // the whole event is dropped rather than stored without it.
        var detail = Text(element, "detail");
        if (string.IsNullOrEmpty(detail)) detail = null;
        if (detail is not null && !DetailPattern().IsMatch(detail)) return null;

        Guid? transactionId = Guid.TryParse(Text(element, "transactionId"), out var parsed) && parsed != Guid.Empty
            ? parsed
            : null;

        return new VisitSign(kind, routeKey, transactionId, actionKey, detail, age);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var normalized = host.Trim().ToLowerInvariant();
        return normalized.Length <= VisitConfiguration.ReferrerHostMaxLength && HostPattern().IsMatch(normalized)
            ? normalized
            : null;
    }

    [GeneratedRegex(@"\A[A-Z0-9_]{1,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DetailPattern();

    // A bare domain name: no scheme, port, path, query or address literal.
    [GeneratedRegex(@"\A(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]{0,61}[a-z0-9]\z", RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();
}
