using Skinora.Shared.Steam;
using Skinora.Shared.Tests.TestSupport;

namespace Skinora.Shared.Tests.Unit.Steam;

/// <summary>
/// T172g — <see cref="ItemCertificateDecoder"/> and <see cref="ItemTrace.FromCertificate"/>
/// against the three real certificates recorded on 2026-12-08 (one Tec-9 across
/// two trades) and against deliberately damaged input. The trace is the input
/// of the delivery and settlement money decisions, so every way a certificate
/// can be wrong must end in "no trace", never in a trace that matches.
/// </summary>
public class ItemCertificateDecoderTests
{
    // Recorded 2026-12-08 (T172g plan §3, evidence b32_partnerinventory_*):
    // the same Tec-9 read three times; itemid rotated with each trade.
    public const string RealCertificate1 =
        "1000949D87EC54080E301238112014288194A8E013508A1578849090901C60086F2673D0";
    public const string RealCertificate2 =
        "5C4C81C48F87945D44427C5E745D6C5864CDD8E4AC5F1CC65934DFDCDCDC502C44C4A97E2C";
    public const string RealCertificate3 =
        "0111AA919990CD00191F210329003105399085B9F102419B0469828181810D711948930B75";

    public const string RealAssetId1 = "18514036356";
    public const string RealAssetId2 = "53879295069";
    public const string RealAssetId3 = "54796879915";

    /// <summary>defindex 30 (Tec-9), paint 2, wear bits 0x3e0e0211, seed 666 — no stickers.</summary>
    public const string RealTraceKey = "v1:d30:p2:w3e0e0211:s666";

    public static TheoryData<string, string> RealCertificates => new()
    {
        { RealCertificate1, RealAssetId1 },
        { RealCertificate2, RealAssetId2 },
        { RealCertificate3, RealAssetId3 },
    };

    // ================= The three real certificates =================

    [Theory]
    [MemberData(nameof(RealCertificates))]
    public void RealCertificate_DecodesToTheMeasuredFields(string certificate, string assetId)
    {
        var decoded = ItemCertificateDecoder.Decode(certificate);

        Assert.Equal(ItemCertificateDecodeStatus.Decoded, decoded.Status);
        var data = decoded.Data!;
        Assert.Equal(ulong.Parse(assetId), data.ItemId);
        Assert.Equal(30u, data.DefIndex);
        Assert.Equal(2u, data.PaintIndex);
        Assert.Equal(0x3e0e0211u, data.PaintWearBits);
        Assert.Equal(666u, data.PaintSeed);
        Assert.Empty(data.Stickers);
        Assert.Empty(data.Keychains);
    }

    [Theory]
    [MemberData(nameof(RealCertificates))]
    public void RealCertificate_ProducesTheSameTrace(string certificate, string assetId)
    {
        var trace = ItemTrace.FromCertificate(certificate, assetId);

        Assert.Equal(ItemTraceStatus.Traced, trace.Status);
        Assert.Equal(RealTraceKey, trace.Key);
        Assert.Equal(certificate, trace.CertificateHex);
    }

    [Fact]
    public void ThreeRealCertificates_AllYieldOneTrace_ThoughEveryItemIdDiffers()
    {
        var traces = new[]
        {
            ItemTrace.FromCertificate(RealCertificate1, RealAssetId1).Key,
            ItemTrace.FromCertificate(RealCertificate2, RealAssetId2).Key,
            ItemTrace.FromCertificate(RealCertificate3, RealAssetId3).Key,
        };
        Assert.Single(traces.Distinct());
        Assert.Equal(3, new[] { RealAssetId1, RealAssetId2, RealAssetId3 }.Distinct().Count());
    }

    [Fact]
    public void RealCertificate_IsAcceptedInLowerCase_AndWithSurroundingWhitespace()
    {
        var trace = ItemTrace.FromCertificate("  " + RealCertificate1.ToLowerInvariant() + "\n", RealAssetId1);

        Assert.Equal(ItemTraceStatus.Traced, trace.Status);
        Assert.Equal(RealTraceKey, trace.Key);
        // Stored canonically (upper case, trimmed) for the audit column.
        Assert.Equal(RealCertificate1, trace.CertificateHex);
    }

    // ================= Damaged input → never a matching trace =================

    [Fact]
    public void ItemIdNotEqualToAssetId_IsInvalid()
    {
        // A certificate that names another asset is no evidence about this one.
        var trace = ItemTrace.FromCertificate(RealCertificate1, RealAssetId2);

        Assert.Equal(ItemTraceStatus.Invalid, trace.Status);
        Assert.Equal(ItemTraceFailure.ItemIdMismatch, trace.Failure);
        Assert.Null(trace.Key);
    }

    [Fact]
    public void WrongXorKey_NeverYieldsTheTrace()
    {
        // Byte 0 is the key; changing it re-XORs every body byte.
        for (var key = 0; key < 256; key++)
        {
            var candidate = key.ToString("X2") + RealCertificate1[2..];
            if (candidate == RealCertificate1) continue;

            var trace = ItemTrace.FromCertificate(candidate, RealAssetId1);
            Assert.NotEqual(ItemTraceStatus.Traced, trace.Status);
        }
    }

    [Fact]
    public void FlippingAnyBitOfTheItemIdOrTraceFields_NeverYieldsTheSameTraceForTheSameAsset()
    {
        // Exhaustive single-bit flips over the body. Outcomes allowed: parse
        // failure, itemid mismatch, or a DIFFERENT trace — never the original
        // trace on the original asset unless the flipped byte belongs to a
        // field the trace deliberately leaves out (rarity, quality, inventory,
        // origin) or to the unchecked checksum.
        var spec = new ItemCertificateSpec { ItemId = 18514036356 };
        var body = ItemCertificateBuilder.BuildProtobuf(spec);
        var protectedBytes = TraceFieldByteIndexes(body);
        var original = ItemCertificateBuilder.Build(spec);
        var raw = Convert.FromHexString(original);
        var originalKey = ItemTrace.FromCertificate(original, "18514036356").Key;

        foreach (var bodyIndex in protectedBytes)
        {
            for (var bit = 0; bit < 8; bit++)
            {
                var flipped = (byte[])raw.Clone();
                flipped[bodyIndex + 1] ^= (byte)(1 << bit);
                var trace = ItemTrace.FromCertificate(Convert.ToHexString(flipped), "18514036356");
                Assert.False(
                    trace.Status == ItemTraceStatus.Traced && trace.Key == originalKey,
                    $"Flipping bit {bit} of body byte {bodyIndex} still produced the original trace.");
            }
        }
    }

    [Fact]
    public void ChecksumBytes_AreNotChecked()
    {
        // Documented limitation (formula unknown): the last 4 bytes may be
        // anything. Safety rests on the full parse + itemid = asset id.
        var raw = Convert.FromHexString(RealCertificate1);
        raw[^1] ^= 0xFF;
        raw[^4] ^= 0x55;

        var trace = ItemTrace.FromCertificate(Convert.ToHexString(raw), RealAssetId1);

        Assert.Equal(ItemTraceStatus.Traced, trace.Status);
        Assert.Equal(RealTraceKey, trace.Key);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(9)]
    [InlineData(20)]
    public void TruncatedCertificate_IsNotTraced(int bytesKept)
    {
        var raw = Convert.FromHexString(RealCertificate1);
        var cut = Convert.ToHexString(raw.AsSpan(0, bytesKept));

        var trace = ItemTrace.FromCertificate(cut, RealAssetId1);

        Assert.NotEqual(ItemTraceStatus.Traced, trace.Status);
    }

    [Fact]
    public void TruncatedInsideAVarint_IsMalformed()
    {
        // Cut the body in the middle of the multi-byte itemid varint.
        var body = ItemCertificateBuilder.BuildProtobuf(new ItemCertificateSpec { ItemId = 18514036356 });
        var cut = ItemCertificateBuilder.Wrap(body.Take(4).ToList());

        Assert.Equal(ItemCertificateDecodeStatus.Malformed, ItemCertificateDecoder.Decode(cut).Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoCertificate_IsUntraceable_NotInvalid(string? certificate)
    {
        var trace = ItemTrace.FromCertificate(certificate, RealAssetId1);

        Assert.Equal(ItemTraceStatus.Untraceable, trace.Status);
        Assert.Equal(ItemTraceFailure.NoCertificate, trace.Failure);
    }

    [Theory]
    [InlineData("ABC")]          // odd length
    [InlineData("ZZ00112233445566")] // not hex
    [InlineData("00")]           // too short for key + body + checksum
    public void NotACertificate_IsInvalid(string certificate)
    {
        var trace = ItemTrace.FromCertificate(certificate, RealAssetId1);

        Assert.Equal(ItemTraceStatus.Invalid, trace.Status);
        Assert.Equal(ItemTraceFailure.MalformedCertificate, trace.Failure);
    }

    [Fact]
    public void OverlongCertificate_IsInvalid()
    {
        var trace = ItemTrace.FromCertificate(new string('A', ItemCertificateDecoder.MaxHexLength + 2), "1");
        Assert.Equal(ItemTraceStatus.Invalid, trace.Status);
    }

    [Fact]
    public void MissingPaintWear_IsUntraceable()
    {
        var certificate = ItemCertificateBuilder.Build(new ItemCertificateSpec { ItemId = 42, PaintWearBits = null });

        var trace = ItemTrace.FromCertificate(certificate, "42");

        Assert.Equal(ItemTraceStatus.Untraceable, trace.Status);
        Assert.Equal(ItemTraceFailure.NoPaintFields, trace.Failure);
    }

    [Fact]
    public void MissingPaintSeed_IsUntraceable()
    {
        var certificate = ItemCertificateBuilder.Build(new ItemCertificateSpec { ItemId = 42, PaintSeed = null });

        var trace = ItemTrace.FromCertificate(certificate, "42");

        Assert.Equal(ItemTraceStatus.Untraceable, trace.Status);
        Assert.Equal(ItemTraceFailure.NoPaintFields, trace.Failure);
    }

    [Fact]
    public void MissingItemId_IsMalformed()
    {
        var body = new List<byte>();
        // Only field 3 (defindex) = 30.
        ItemCertificateBuilder.WriteVarint(body, 3 << 3);
        ItemCertificateBuilder.WriteVarint(body, 30);

        Assert.Equal(ItemCertificateDecodeStatus.Malformed,
            ItemCertificateDecoder.Decode(ItemCertificateBuilder.Wrap(body)).Status);
    }

    [Fact]
    public void KnownFieldOnTheWrongWireType_IsMalformed()
    {
        var body = ItemCertificateBuilder.BuildProtobuf(new ItemCertificateSpec { ItemId = 42 });
        // Append field 8 (paintseed) as a fixed32 instead of a varint.
        ItemCertificateBuilder.WriteVarint(body, (8 << 3) | 5);
        body.AddRange([1, 2, 3, 4]);

        Assert.Equal(ItemCertificateDecodeStatus.Malformed,
            ItemCertificateDecoder.Decode(ItemCertificateBuilder.Wrap(body)).Status);
    }

    [Fact]
    public void UnknownFields_AreSkipped()
    {
        var body = ItemCertificateBuilder.BuildProtobuf(new ItemCertificateSpec { ItemId = 42 });
        ItemCertificateBuilder.WriteVarint(body, (15 << 3) | 0); // varint
        ItemCertificateBuilder.WriteVarint(body, 7);
        ItemCertificateBuilder.WriteVarint(body, (16 << 3) | 2); // bytes
        ItemCertificateBuilder.WriteVarint(body, 2);
        body.AddRange([9, 9]);
        ItemCertificateBuilder.WriteVarint(body, (17 << 3) | 1); // fixed64
        body.AddRange([1, 2, 3, 4, 5, 6, 7, 8]);

        var trace = ItemTrace.FromCertificate(ItemCertificateBuilder.Wrap(body), "42");

        Assert.Equal(ItemTraceStatus.Traced, trace.Status);
        Assert.Equal(RealTraceKey, trace.Key);
    }

    [Fact]
    public void FloatValueText_IsNeverUsed_WearIsComparedAsBits()
    {
        // Steam prints the wear rounded to six places ("0.138680"); the float32
        // that text parses to has different bits from the certificate's.
        var printed = float.Parse("0.138680", System.Globalization.CultureInfo.InvariantCulture);
        Assert.NotEqual(0x3e0e0211u, BitConverter.SingleToUInt32Bits(printed));

        // Two items whose wear differs only below the printed precision have
        // different traces.
        var a = ItemCertificateBuilder.TraceKeyFor(paintWearBits: 0x3e0e0211);
        var b = ItemCertificateBuilder.TraceKeyFor(paintWearBits: 0x3e0e0212);
        Assert.NotEqual(a, b);
        Assert.Contains(":w3e0e0211:", a);
    }

    [Fact]
    public void BuilderRoundTrip_MatchesTheRealTraceForTheRealLook()
    {
        // The synthetic generator the test doubles use speaks the decoder's
        // format: same look → same trace as the real Tec-9.
        Assert.Equal(RealTraceKey, ItemCertificateBuilder.TraceKeyFor());
    }

    /// <summary>
    /// Body offsets that belong to the itemid and the four trace fields — the
    /// bytes whose corruption must never go unnoticed.
    /// </summary>
    private static List<int> TraceFieldByteIndexes(List<byte> body)
    {
        var indexes = new List<int>();
        var position = 0;
        while (position < body.Count)
        {
            var start = position;
            var tag = ReadVarint(body, ref position);
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            switch (wire)
            {
                case 0: ReadVarint(body, ref position); break;
                case 2: position += (int)ReadVarint(body, ref position); break;
                case 5: position += 4; break;
                case 1: position += 8; break;
            }
            if (field is 2 or 3 or 4 or 7 or 8)
                for (var i = start; i < position; i++) indexes.Add(i);
        }
        return indexes;
    }

    private static ulong ReadVarint(List<byte> body, ref int position)
    {
        ulong value = 0;
        for (var shift = 0; ; shift += 7)
        {
            var b = body[position++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }
    }
}
