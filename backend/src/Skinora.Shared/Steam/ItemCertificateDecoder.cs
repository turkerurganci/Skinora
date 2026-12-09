using System.Globalization;
using System.Text;

namespace Skinora.Shared.Steam;

/// <summary>
/// T172g — decodes the CS2 "Item Certificate" (Steam <c>asset_properties</c>
/// propertyid 6) into the fields of a <c>CEconItemPreviewDataBlock</c> and
/// builds the item's <see cref="ItemTrace"/> from them (08 §2.3).
/// </summary>
/// <remarks>
/// <para>
/// <b>Layout</b> (2026-12-08 measurement, three real certificates; McKay forum):
/// byte 0 is an XOR key <c>k</c>; every byte of the certificate XOR <c>k</c>
/// gives the plain buffer, whose byte 0 is therefore 0; plain bytes
/// <c>1 .. n-5</c> are the protobuf; the last 4 bytes are a checksum.
/// </para>
/// <para>
/// <b>The checksum is not checked.</b> The formula is not documented, and the
/// candidate published by the community (crc32 of the plain buffer mixed with
/// the protobuf length) matched none of the three recorded certificates in any
/// of twelve byte-order/input variants (T172g report). A check that rejects
/// every real certificate is worse than none, so safety rests on the rest:
/// the protobuf must parse completely with the expected wire types and carry
/// an <c>itemid</c> (this decoder), the trace needs <c>paintwear</c> and
/// <c>paintseed</c> — without them the item is untraceable; a missing
/// <c>defindex</c> / <c>paintindex</c> is written as <c>-</c> in the trace key
/// (<see cref="ItemTrace"/>) — and the caller must find the decoded
/// <c>itemid</c> equal to the asset id it read the certificate from.
/// </para>
/// <para>
/// Pure function — no I/O, no clock — so the money decisions that consume it
/// are testable and mutation-testable in isolation.
/// </para>
/// </remarks>
public static class ItemCertificateDecoder
{
    /// <summary>Steam's propertyid for the Item Certificate.</summary>
    public const int CertificatePropertyId = 6;

    /// <summary>Upper bound on the certificate length we accept (hex characters).</summary>
    public const int MaxHexLength = 2048;

    private const int ChecksumLength = 4;

    /// <summary>
    /// Decode <paramref name="hex"/>. Never throws: any defect is reported as a
    /// <see cref="ItemCertificateDecodeStatus"/> other than <see cref="ItemCertificateDecodeStatus.Decoded"/>.
    /// </summary>
    public static ItemCertificateDecodeResult Decode(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return ItemCertificateDecodeResult.Fail(ItemCertificateDecodeStatus.Missing);

        hex = hex.Trim();
        if (hex.Length > MaxHexLength || hex.Length % 2 != 0)
            return ItemCertificateDecodeResult.Fail(ItemCertificateDecodeStatus.Malformed);

        byte[] raw;
        try
        {
            raw = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return ItemCertificateDecodeResult.Fail(ItemCertificateDecodeStatus.Malformed);
        }

        // key byte + at least one protobuf byte + checksum
        if (raw.Length < 1 + 1 + ChecksumLength)
            return ItemCertificateDecodeResult.Fail(ItemCertificateDecodeStatus.Malformed);

        var key = raw[0];
        var protoLength = raw.Length - 1 - ChecksumLength;
        var proto = new byte[protoLength];
        for (var i = 0; i < protoLength; i++) proto[i] = (byte)(raw[i + 1] ^ key);

        var reader = new ProtoReader(proto);
        ulong? itemId = null;
        uint? defIndex = null, paintIndex = null, paintWearBits = null, paintSeed = null;
        string? customName = null;
        var stickers = new List<ItemCertificateSticker>();
        var keychains = new List<ItemCertificateSticker>();

        while (!reader.AtEnd)
        {
            if (!reader.TryReadTag(out var field, out var wireType))
                return ItemCertificateDecodeResult.Fail(ItemCertificateDecodeStatus.Malformed);

            switch (field)
            {
                case 2 when wireType == WireType.Varint:
                    if (!reader.TryReadVarint(out var id)) return Malformed();
                    itemId = id;
                    break;
                case 3 when wireType == WireType.Varint:
                    if (!reader.TryReadUInt32(out var d)) return Malformed();
                    defIndex = d;
                    break;
                case 4 when wireType == WireType.Varint:
                    if (!reader.TryReadUInt32(out var p)) return Malformed();
                    paintIndex = p;
                    break;
                case 7 when wireType == WireType.Varint:
                    // paintwear travels as the uint32 bit pattern of a float32.
                    if (!reader.TryReadUInt32(out var w)) return Malformed();
                    paintWearBits = w;
                    break;
                case 8 when wireType == WireType.Varint:
                    if (!reader.TryReadUInt32(out var s)) return Malformed();
                    paintSeed = s;
                    break;
                case 11 when wireType == WireType.LengthDelimited:
                    if (!reader.TryReadBytes(out var nameBytes)) return Malformed();
                    customName = Encoding.UTF8.GetString(nameBytes);
                    break;
                case 12 when wireType == WireType.LengthDelimited:
                case 20 when wireType == WireType.LengthDelimited:
                    if (!reader.TryReadBytes(out var stickerBytes)) return Malformed();
                    var sticker = DecodeSticker(stickerBytes);
                    if (sticker is null) return Malformed();
                    (field == 12 ? stickers : keychains).Add(sticker);
                    break;
                case 2 or 3 or 4 or 7 or 8 or 11 or 12 or 20:
                    // A known field on an unexpected wire type is a structural
                    // defect, not an extension we may skip.
                    return Malformed();
                default:
                    if (!reader.TrySkip(wireType)) return Malformed();
                    break;
            }
        }

        if (itemId is null)
            return ItemCertificateDecodeResult.Fail(ItemCertificateDecodeStatus.Malformed);

        var data = new ItemCertificateData(
            ItemId: itemId.Value,
            DefIndex: defIndex,
            PaintIndex: paintIndex,
            PaintWearBits: paintWearBits,
            PaintSeed: paintSeed,
            CustomName: customName,
            Stickers: stickers,
            Keychains: keychains);

        return ItemCertificateDecodeResult.Ok(data);

        static ItemCertificateDecodeResult Malformed() =>
            ItemCertificateDecodeResult.Fail(ItemCertificateDecodeStatus.Malformed);
    }

    private static ItemCertificateSticker? DecodeSticker(byte[] bytes)
    {
        var reader = new ProtoReader(bytes);
        uint? slot = null, stickerId = null, pattern = null;
        uint? wear = null, offsetX = null, offsetY = null, offsetZ = null;
        while (!reader.AtEnd)
        {
            if (!reader.TryReadTag(out var field, out var wireType)) return null;
            switch (field)
            {
                case 1 when wireType == WireType.Varint:
                    if (!reader.TryReadUInt32(out var sl)) return null;
                    slot = sl;
                    break;
                case 2 when wireType == WireType.Varint:
                    if (!reader.TryReadUInt32(out var id)) return null;
                    stickerId = id;
                    break;
                case 3 when wireType == WireType.Fixed32:
                    if (!reader.TryReadFixed32(out var we)) return null;
                    wear = we;
                    break;
                case 7 when wireType == WireType.Fixed32:
                    if (!reader.TryReadFixed32(out var ox)) return null;
                    offsetX = ox;
                    break;
                case 8 when wireType == WireType.Fixed32:
                    if (!reader.TryReadFixed32(out var oy)) return null;
                    offsetY = oy;
                    break;
                case 9 when wireType == WireType.Fixed32:
                    if (!reader.TryReadFixed32(out var oz)) return null;
                    offsetZ = oz;
                    break;
                case 10 when wireType == WireType.Varint:
                    if (!reader.TryReadUInt32(out var pa)) return null;
                    pattern = pa;
                    break;
                case 1 or 2 or 3 or 7 or 8 or 9 or 10:
                    return null;
                default:
                    if (!reader.TrySkip(wireType)) return null;
                    break;
            }
        }

        return new ItemCertificateSticker(slot, stickerId, wear, offsetX, offsetY, offsetZ, pattern);
    }

    private enum WireType
    {
        Varint = 0,
        Fixed64 = 1,
        LengthDelimited = 2,
        Fixed32 = 5,
    }

    /// <summary>Minimal bounds-checked protobuf reader (no allocation beyond length-delimited copies).</summary>
    private sealed class ProtoReader(byte[] buffer)
    {
        private int _position;

        public bool AtEnd => _position >= buffer.Length;

        public bool TryReadTag(out int field, out WireType wireType)
        {
            field = 0;
            wireType = WireType.Varint;
            if (!TryReadVarint(out var tag) || tag > int.MaxValue) return false;
            field = (int)(tag >> 3);
            var wt = (int)(tag & 7);
            if (field == 0 || wt is not (0 or 1 or 2 or 5)) return false;
            wireType = (WireType)wt;
            return true;
        }

        public bool TryReadVarint(out ulong value)
        {
            value = 0;
            for (var shift = 0; shift < 64; shift += 7)
            {
                if (_position >= buffer.Length) return false;
                var b = buffer[_position++];
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return true;
            }
            return false;
        }

        public bool TryReadUInt32(out uint value)
        {
            value = 0;
            if (!TryReadVarint(out var v) || v > uint.MaxValue) return false;
            value = (uint)v;
            return true;
        }

        public bool TryReadFixed32(out uint value)
        {
            value = 0;
            if (_position + 4 > buffer.Length) return false;
            value = (uint)(buffer[_position]
                           | (buffer[_position + 1] << 8)
                           | (buffer[_position + 2] << 16)
                           | (buffer[_position + 3] << 24));
            _position += 4;
            return true;
        }

        public bool TryReadBytes(out byte[] bytes)
        {
            bytes = [];
            if (!TryReadVarint(out var length) || length > (ulong)(buffer.Length - _position)) return false;
            bytes = buffer.AsSpan(_position, (int)length).ToArray();
            _position += (int)length;
            return true;
        }

        public bool TrySkip(WireType wireType)
        {
            switch (wireType)
            {
                case WireType.Varint:
                    return TryReadVarint(out _);
                case WireType.Fixed64:
                    if (_position + 8 > buffer.Length) return false;
                    _position += 8;
                    return true;
                case WireType.Fixed32:
                    if (_position + 4 > buffer.Length) return false;
                    _position += 4;
                    return true;
                case WireType.LengthDelimited:
                    return TryReadBytes(out _);
                default:
                    return false;
            }
        }
    }
}

/// <summary>Outcome of <see cref="ItemCertificateDecoder.Decode"/>.</summary>
public enum ItemCertificateDecodeStatus
{
    Decoded,

    /// <summary>No certificate value at all (Steam sent none for this asset).</summary>
    Missing,

    /// <summary>A value that does not parse as a certificate.</summary>
    Malformed,
}

public sealed record ItemCertificateDecodeResult(
    ItemCertificateDecodeStatus Status,
    ItemCertificateData? Data)
{
    public static ItemCertificateDecodeResult Ok(ItemCertificateData data) =>
        new(ItemCertificateDecodeStatus.Decoded, data);

    public static ItemCertificateDecodeResult Fail(ItemCertificateDecodeStatus status) =>
        new(status, null);
}

/// <summary>Fields of <c>CEconItemPreviewDataBlock</c> the trace and its audit need.</summary>
public sealed record ItemCertificateData(
    ulong ItemId,
    uint? DefIndex,
    uint? PaintIndex,
    uint? PaintWearBits,
    uint? PaintSeed,
    string? CustomName,
    IReadOnlyList<ItemCertificateSticker> Stickers,
    IReadOnlyList<ItemCertificateSticker> Keychains);

/// <summary>
/// A sticker or keychain entry. Float fields are kept as their raw float32 bits:
/// the trace compares bits, never a rounded decimal.
/// </summary>
public sealed record ItemCertificateSticker(
    uint? Slot,
    uint? StickerId,
    uint? WearBits,
    uint? OffsetXBits,
    uint? OffsetYBits,
    uint? OffsetZBits,
    uint? Pattern)
{
    internal string ToTraceSegment() => string.Join(
        ',',
        Field(Slot), Field(StickerId), Bits(WearBits),
        Bits(OffsetXBits), Bits(OffsetYBits), Bits(OffsetZBits), Field(Pattern));

    private static string Field(uint? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "-";

    private static string Bits(uint? v) => v?.ToString("x8", CultureInfo.InvariantCulture) ?? "-";
}
