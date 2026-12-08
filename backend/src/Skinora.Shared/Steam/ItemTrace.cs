using System.Globalization;
using System.Text;

namespace Skinora.Shared.Steam;

/// <summary>
/// T172g — the identity of one CS2 item that survives a trade (02 §9.2, 08 §2.3).
/// </summary>
/// <remarks>
/// <para>
/// Steam rotates the asset id on every trade and no permanent id is exposed any
/// more (<c>original_id</c> went in 2017; <c>IEconItems_730/GetPlayerItems</c>
/// answers 410). What does survive is the item's generated appearance:
/// definition, paint, the exact float32 wear and the pattern seed, plus any
/// applied stickers and keychains — the same tuple third-party float databases
/// track items by. The 2026-12-08 measurement read it from three certificates
/// of one Tec-9 across two trades: identical every time, while itemid changed.
/// </para>
/// <para>
/// <b>Deliberately outside the trace:</b> itemid (rotates), the <c>inventory</c>
/// field (differed between two reads of the same item), accountid, kill-eater
/// count (grows in game, and a trade-protected item can still be played) and the
/// custom name (owner decision K8 — a name tag applied after protection ends
/// must not break the second sighting; the raw certificate is kept for audit).
/// Wear is compared as bits: the <c>float_value</c> Steam prints next to it is
/// rounded to six places and is never read.
/// </para>
/// </remarks>
public static class ItemTrace
{
    /// <summary>Prefix of every trace key; bump when the composition changes.</summary>
    public const string KeyVersion = "v1";

    /// <summary>Longest trace key the data model stores (06 §3.5 <c>ItemTraceKey</c>).</summary>
    public const int MaxKeyLength = 1024;

    /// <summary>
    /// Build the trace of the asset <paramref name="assetId"/> from its
    /// certificate. The decoded itemid must equal <paramref name="assetId"/>:
    /// the certificate names the asset it belongs to, and a certificate that
    /// names another one is not evidence about this one.
    /// </summary>
    public static ItemTraceResult FromCertificate(string? certificateHex, string assetId)
    {
        var decoded = ItemCertificateDecoder.Decode(certificateHex);
        switch (decoded.Status)
        {
            case ItemCertificateDecodeStatus.Missing:
                return ItemTraceResult.Untraceable(ItemTraceFailure.NoCertificate);
            case ItemCertificateDecodeStatus.Malformed:
                return ItemTraceResult.Invalid(ItemTraceFailure.MalformedCertificate);
        }

        var data = decoded.Data!;
        if (!string.Equals(
                data.ItemId.ToString(CultureInfo.InvariantCulture), assetId?.Trim(), StringComparison.Ordinal))
            return ItemTraceResult.Invalid(ItemTraceFailure.ItemIdMismatch);

        if (data.PaintWearBits is null || data.PaintSeed is null)
            return ItemTraceResult.Untraceable(ItemTraceFailure.NoPaintFields);

        var key = BuildKey(data);
        if (key.Length > MaxKeyLength)
            return ItemTraceResult.Untraceable(ItemTraceFailure.KeyTooLong);

        return ItemTraceResult.Traced(key, certificateHex!.Trim().ToUpperInvariant());
    }

    /// <summary>The canonical trace key. Stickers and keychains are sorted so read order never matters.</summary>
    public static string BuildKey(ItemCertificateData data)
    {
        var sb = new StringBuilder(KeyVersion);
        sb.Append(":d").Append(Num(data.DefIndex));
        sb.Append(":p").Append(Num(data.PaintIndex));
        sb.Append(":w").Append(data.PaintWearBits?.ToString("x8", CultureInfo.InvariantCulture) ?? "-");
        sb.Append(":s").Append(Num(data.PaintSeed));
        AppendList(sb, ":st", data.Stickers);
        AppendList(sb, ":kc", data.Keychains);
        return sb.ToString();

        static string Num(uint? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "-";
    }

    private static void AppendList(StringBuilder sb, string tag, IReadOnlyList<ItemCertificateSticker> entries)
    {
        if (entries.Count == 0) return;
        var segments = entries.Select(e => e.ToTraceSegment()).OrderBy(s => s, StringComparer.Ordinal);
        sb.Append(tag).Append('[').Append(string.Join('|', segments)).Append(']');
    }
}

public enum ItemTraceStatus
{
    /// <summary>A trace key was built.</summary>
    Traced,

    /// <summary>The item carries no usable certificate (no value, or no paint fields) — an item type the trace path does not cover.</summary>
    Untraceable,

    /// <summary>A certificate was present but cannot be trusted (does not parse, or names another asset).</summary>
    Invalid,
}

public enum ItemTraceFailure
{
    None,
    NoCertificate,
    NoPaintFields,
    KeyTooLong,
    MalformedCertificate,
    ItemIdMismatch,
}

public sealed record ItemTraceResult(
    ItemTraceStatus Status,
    string? Key,
    string? CertificateHex,
    ItemTraceFailure Failure)
{
    public static ItemTraceResult Traced(string key, string certificateHex) =>
        new(ItemTraceStatus.Traced, key, certificateHex, ItemTraceFailure.None);

    public static ItemTraceResult Untraceable(ItemTraceFailure failure) =>
        new(ItemTraceStatus.Untraceable, null, null, failure);

    public static ItemTraceResult Invalid(ItemTraceFailure failure) =>
        new(ItemTraceStatus.Invalid, null, null, failure);
}
