using System.Globalization;
using System.Text;
using Skinora.Shared.Steam;

namespace Skinora.Shared.Tests.TestSupport;

/// <summary>
/// T172g — the inputs of one synthetic CS2 "Item Certificate". Defaults are the
/// fields of the Tec-9 measured on 2026-12-08 (defindex 30, paint 2, wear bits
/// 0x3e0e0211, seed 666).
/// </summary>
public sealed record ItemCertificateSpec
{
    public ulong ItemId { get; init; }
    public uint? DefIndex { get; init; } = 30;
    public uint? PaintIndex { get; init; } = 2;
    public uint? Rarity { get; init; } = 3;
    public uint? Quality { get; init; } = 4;
    public uint? PaintWearBits { get; init; } = 0x3e0e0211;
    public uint? PaintSeed { get; init; } = 666;
    public uint? KillEaterScoreType { get; init; }
    public uint? KillEaterValue { get; init; }
    public string? CustomName { get; init; }
    public ulong? Inventory { get; init; } = 3221225492;
    public uint? Origin { get; init; } = 8;
    public IReadOnlyList<ItemCertificateSticker> Stickers { get; init; } = [];
    public IReadOnlyList<ItemCertificateSticker> Keychains { get; init; } = [];

    /// <summary>First byte of the certificate; every other byte is XORed with it.</summary>
    public byte XorKey { get; init; } = 0x5A;

    /// <summary>The trailing 4 bytes. The decoder does not check them (formula unknown).</summary>
    public uint Checksum { get; init; } = 0xA1B2C3D4;
}

/// <summary>
/// T172g — writes a certificate in the layout <see cref="ItemCertificateDecoder"/>
/// reads: <c>key || (protobuf XOR key) || 4-byte checksum</c>, hex, upper case.
/// Test support only.
/// </summary>
public static class ItemCertificateBuilder
{
    /// <summary>Encode <paramref name="spec"/> as certificate hex.</summary>
    public static string Build(ItemCertificateSpec spec) =>
        Wrap(BuildProtobuf(spec), spec.XorKey, spec.Checksum);

    /// <summary>The plain <c>CEconItemPreviewDataBlock</c> body of <paramref name="spec"/> (before XOR).</summary>
    public static List<byte> BuildProtobuf(ItemCertificateSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var proto = new List<byte>();
        Varint(proto, 2, spec.ItemId);
        Varint(proto, 3, spec.DefIndex);
        Varint(proto, 4, spec.PaintIndex);
        Varint(proto, 5, spec.Rarity);
        Varint(proto, 6, spec.Quality);
        Varint(proto, 7, spec.PaintWearBits);
        Varint(proto, 8, spec.PaintSeed);
        Varint(proto, 9, spec.KillEaterScoreType);
        Varint(proto, 10, spec.KillEaterValue);
        if (spec.CustomName is not null) Bytes(proto, 11, Encoding.UTF8.GetBytes(spec.CustomName));
        foreach (var sticker in spec.Stickers) Bytes(proto, 12, Sticker(sticker));
        Varint(proto, 13, spec.Inventory);
        Varint(proto, 14, spec.Origin);
        foreach (var keychain in spec.Keychains) Bytes(proto, 20, Sticker(keychain));
        return proto;
    }

    /// <summary>
    /// Wrap a raw (already encoded) protobuf body. Lets a test hand the decoder
    /// structurally broken bodies the spec cannot express.
    /// </summary>
    public static string Wrap(IReadOnlyList<byte> protobuf, byte xorKey = 0x5A, uint checksum = 0xA1B2C3D4)
    {
        var raw = new byte[1 + protobuf.Count + 4];
        raw[0] = xorKey;
        for (var i = 0; i < protobuf.Count; i++) raw[i + 1] = (byte)(protobuf[i] ^ xorKey);
        raw[^4] = (byte)(checksum >> 24);
        raw[^3] = (byte)(checksum >> 16);
        raw[^2] = (byte)(checksum >> 8);
        raw[^1] = (byte)checksum;
        return Convert.ToHexString(raw);
    }

    /// <summary>A certificate for asset <paramref name="assetId"/> (itemid = asset id) with the given look.</summary>
    public static string ForAsset(string assetId, uint paintSeed = 666, uint paintWearBits = 0x3e0e0211) =>
        Build(new ItemCertificateSpec
        {
            ItemId = ulong.Parse(assetId, CultureInfo.InvariantCulture),
            PaintSeed = paintSeed,
            PaintWearBits = paintWearBits,
        });

    /// <summary>The trace key a certificate built from <paramref name="spec"/> decodes to.</summary>
    public static string TraceKeyOf(ItemCertificateSpec spec)
    {
        var assetId = spec.ItemId.ToString(CultureInfo.InvariantCulture);
        var trace = ItemTrace.FromCertificate(Build(spec), assetId);
        return trace.Key ?? throw new InvalidOperationException(
            $"Spec does not produce a trace ({trace.Status}, {trace.Failure}).");
    }

    /// <summary>The trace key of <see cref="ForAsset"/> with the same look (the asset id is not part of it).</summary>
    public static string TraceKeyFor(uint paintSeed = 666, uint paintWearBits = 0x3e0e0211) =>
        TraceKeyOf(new ItemCertificateSpec { ItemId = 1, PaintSeed = paintSeed, PaintWearBits = paintWearBits });

    /// <summary>
    /// A stable per-asset look (seed + wear) derived from the asset id with
    /// FNV-1a — so two different assets get different traces by default and
    /// one asset always gets the same one, run after run.
    /// </summary>
    public static (uint PaintSeed, uint PaintWearBits) LookOf(string assetId)
    {
        var hash = 2166136261u;
        foreach (var c in assetId)
        {
            hash ^= c;
            hash *= 16777619u;
        }
        // Seed 0..999 like the game; wear a float32 in [0.01, 0.99).
        var seed = hash % 1000;
        var wear = 0.01f + (hash >> 10) % 98000 / 100000f;
        return (seed, BitConverter.SingleToUInt32Bits(wear));
    }

    private static byte[] Sticker(ItemCertificateSticker s)
    {
        var body = new List<byte>();
        Varint(body, 1, s.Slot);
        Varint(body, 2, s.StickerId);
        Fixed32(body, 3, s.WearBits);
        Fixed32(body, 7, s.OffsetXBits);
        Fixed32(body, 8, s.OffsetYBits);
        Fixed32(body, 9, s.OffsetZBits);
        Varint(body, 10, s.Pattern);
        return [.. body];
    }

    private static void Varint(List<byte> buffer, int field, ulong? value)
    {
        if (value is null) return;
        WriteVarint(buffer, (ulong)field << 3);
        WriteVarint(buffer, value.Value);
    }

    private static void Varint(List<byte> buffer, int field, uint? value) =>
        Varint(buffer, field, (ulong?)value);

    private static void Fixed32(List<byte> buffer, int field, uint? value)
    {
        if (value is null) return;
        WriteVarint(buffer, ((ulong)field << 3) | 5);
        buffer.Add((byte)value.Value);
        buffer.Add((byte)(value.Value >> 8));
        buffer.Add((byte)(value.Value >> 16));
        buffer.Add((byte)(value.Value >> 24));
    }

    private static void Bytes(List<byte> buffer, int field, byte[] value)
    {
        WriteVarint(buffer, ((ulong)field << 3) | 2);
        WriteVarint(buffer, (ulong)value.Length);
        buffer.AddRange(value);
    }

    /// <summary>Protobuf base-128 varint.</summary>
    public static void WriteVarint(List<byte> buffer, ulong value)
    {
        while (value >= 0x80)
        {
            buffer.Add((byte)(value | 0x80));
            value >>= 7;
        }
        buffer.Add((byte)value);
    }
}
