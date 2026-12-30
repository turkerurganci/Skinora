using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Skinora.Shared.SteamMarket;

/// <summary>
/// Pure parsing helpers for the Steam Market <c>priceoverview</c> JSON
/// response (08 §7.2). Kept dependency-free so unit tests can exercise
/// every fiyat parse edge case without an HTTP fake.
/// </summary>
/// <remarks>
/// 08 §7.2 prescribes a fixed (not locale-aware) parse rule for USD
/// responses: strip the currency symbol, drop the thousands separator
/// (<c>,</c>), use <c>.</c> as the decimal separator. The official
/// response format is something like <c>"$12.50"</c> or
/// <c>"$1,234.56"</c>; this parser is deliberately permissive — any
/// non-digit/non-dot character is treated as decoration so a future
/// currency switch (06 §3.24 "Sabitler" tablo, 08 §7.5 büyüme yolu) is
/// a one-config-line change rather than a parser rewrite.
/// </remarks>
public static partial class SteamMarketPriceParser
{
    /// <summary>
    /// Parse a raw Steam Market price token (e.g. <c>"$12.50"</c>) into
    /// a decimal. Returns <c>null</c> when the input is missing, empty
    /// or unparseable per 08 §7.2 fallback chain.
    /// </summary>
    public static decimal? TryParsePrice(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        Span<char> buffer = stackalloc char[raw.Length];
        var written = 0;
        foreach (var c in raw)
        {
            if (char.IsDigit(c) || c == '.')
            {
                buffer[written++] = c;
            }
        }

        if (written == 0)
        {
            return null;
        }

        var cleaned = new string(buffer[..written]);
        return decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    /// <summary>
    /// Project a parsed <c>priceoverview</c> JSON document onto the
    /// 08 §7.2 fallback chain: median → lowest → no-price. Throws
    /// <see cref="SteamMarketPermanentException"/> when the payload
    /// reports <c>success: false</c> (item not listed, deprecated, etc.)
    /// — the orchestrator maps that to "skip fraud check + log" the
    /// same way it handles a no-price row, but the distinct exception
    /// preserves diagnostic signal.
    /// </summary>
    public static SteamMarketPriceQuote ParseResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new SteamMarketPermanentException("priceoverview payload was not a JSON object");
        }

        if (root.TryGetProperty("success", out var successElement)
            && successElement.ValueKind == JsonValueKind.False)
        {
            throw new SteamMarketPermanentException("priceoverview returned success=false");
        }

        var median = root.TryGetProperty("median_price", out var medianEl) && medianEl.ValueKind == JsonValueKind.String
            ? TryParsePrice(medianEl.GetString())
            : null;

        var lowest = root.TryGetProperty("lowest_price", out var lowestEl) && lowestEl.ValueKind == JsonValueKind.String
            ? TryParsePrice(lowestEl.GetString())
            : null;

        // 08 §7.2 priority chain — median > lowest > no-price.
        if (median.HasValue)
        {
            return SteamMarketPriceQuote.Median(median.Value, lowest);
        }

        if (lowest.HasValue)
        {
            return SteamMarketPriceQuote.Lowest(lowest.Value);
        }

        return SteamMarketPriceQuote.NoPrice();
    }

    /// <summary>
    /// T188 — the same fallback chain for a caller that must not take a wrong number:
    /// <see cref="TryParsePrice"/> reads <c>"12,50€"</c> as 1250 and <c>"$0.00"</c> as a
    /// price. Here a price is <c>$1,234.56</c> above zero or it is not one. Throws when
    /// Steam does not say <c>success: true</c>, and when it sent a price field but none
    /// can be read; both fields absent or empty is an answer (no price).
    /// </summary>
    public static SteamMarketPriceQuote ParseUsdResponse(JsonElement root)
    {
        try
        {
            return ReadUsdResponse(root);
        }
        catch (InvalidOperationException ex)
        {
            // Valid JSON can still hold text that is not text (half a surrogate pair);
            // the reader only finds out when a value or a field name is read.
            throw new SteamMarketPermanentException("priceoverview payload held broken text", ex);
        }
    }

    private static SteamMarketPriceQuote ReadUsdResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("success", out var success)
            || success.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new SteamMarketPermanentException("priceoverview payload did not say whether it succeeded");
        }

        if (success.ValueKind == JsonValueKind.False)
        {
            throw new SteamMarketPermanentException("priceoverview returned success=false");
        }

        var (median, medianSent) = ReadUsd(root, "median_price");
        var (lowest, lowestSent) = ReadUsd(root, "lowest_price");
        if (median is { } medianPrice)
        {
            return SteamMarketPriceQuote.Median(medianPrice, lowest);
        }

        if (lowest is { } lowestPrice)
        {
            return SteamMarketPriceQuote.Lowest(lowestPrice);
        }

        return medianSent || lowestSent
            ? throw new SteamMarketPermanentException("priceoverview sent a price that is not a USD amount")
            : SteamMarketPriceQuote.NoPrice();
    }

    private static (decimal? Price, bool Sent) ReadUsd(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return (null, false);
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return (null, true);
        }

        var raw = element.GetString()!.Trim();
        if (!UsdPrice().IsMatch(raw))
        {
            return (null, raw.Length > 0);
        }

        var price = decimal.Parse(raw.AsSpan(1), NumberStyles.Number, CultureInfo.InvariantCulture);
        return (price > 0 ? price : null, true);
    }

    [GeneratedRegex(@"^\$([0-9]{1,3}(,[0-9]{3}){1,2}|[0-9]{1,9})(\.[0-9]{1,2})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex UsdPrice();
}
