using Skinora.Shared.Steam;
using Skinora.Shared.Tests.TestSupport;

namespace Skinora.Shared.Tests.Unit.Steam;

/// <summary>
/// T172g — what the trace includes and what it deliberately leaves out (plan §3,
/// owner decision K8). Inclusion errors cost money in opposite directions: a
/// field left out that should be in lets a twin pass for the delivered item; a
/// field put in that changes over time (kill-eater, name tag, item id) breaks
/// the second sighting of a genuinely delivered item.
/// </summary>
public class ItemTraceTests
{
    private static readonly ItemCertificateSticker StickerA =
        new(Slot: 0, StickerId: 4321, WearBits: 0x3f000000, OffsetXBits: 0x3dcccccd, OffsetYBits: null, OffsetZBits: null, Pattern: null);

    private static readonly ItemCertificateSticker StickerB =
        new(Slot: 2, StickerId: 77, WearBits: null, OffsetXBits: null, OffsetYBits: 0xbdcccccd, OffsetZBits: 0x3f800000, Pattern: null);

    private static readonly ItemCertificateSticker Charm =
        new(Slot: 0, StickerId: 12, WearBits: null, OffsetXBits: 0x40000000, OffsetYBits: 0x40400000, OffsetZBits: 0x40800000, Pattern: 9_999);

    private static string Key(ItemCertificateSpec spec) => ItemCertificateBuilder.TraceKeyOf(spec);

    private static readonly ItemCertificateSpec Base = new() { ItemId = 1000 };

    // ================= Excluded fields =================

    [Fact]
    public void ItemId_IsNotPartOfTheTrace()
    {
        // Steam rotates it on every trade (measured 2026-12-08).
        Assert.Equal(Key(Base), Key(Base with { ItemId = 2000 }));
    }

    [Fact]
    public void KillEater_IsNotPartOfTheTrace()
    {
        // Grows in game, and a trade-protected item can still be played (FAQ).
        Assert.Equal(
            Key(Base with { KillEaterScoreType = 0, KillEaterValue = 10 }),
            Key(Base with { KillEaterScoreType = 0, KillEaterValue = 9_999 }));
    }

    [Fact]
    public void InventoryField_IsNotPartOfTheTrace()
    {
        // Differed between two reads of the same item (3221225492 / 3221225475).
        Assert.Equal(Key(Base with { Inventory = 3221225492 }), Key(Base with { Inventory = 3221225475 }));
    }

    [Fact]
    public void CustomName_IsNotPartOfTheTrace()
    {
        // K8: a name tag applied after protection must not break the second sighting.
        Assert.Equal(Key(Base), Key(Base with { CustomName = "My precious" }));
    }

    [Fact]
    public void RarityQualityAndOrigin_AreNotPartOfTheTrace()
    {
        Assert.Equal(Key(Base), Key(Base with { Rarity = 6, Quality = 9, Origin = 23 }));
    }

    // ================= Included fields =================

    [Theory]
    [InlineData("def")]
    [InlineData("paint")]
    [InlineData("wear")]
    [InlineData("seed")]
    public void EachCoreField_ChangesTheTrace(string field)
    {
        var changed = field switch
        {
            "def" => Base with { DefIndex = 31 },
            "paint" => Base with { PaintIndex = 3 },
            "wear" => Base with { PaintWearBits = Base.PaintWearBits + 1 },
            _ => Base with { PaintSeed = 667 },
        };
        Assert.NotEqual(Key(Base), Key(changed));
    }

    [Fact]
    public void Stickers_ArePartOfTheTrace()
    {
        var plain = Key(Base);
        var withSticker = Key(Base with { Stickers = [StickerA] });

        Assert.NotEqual(plain, withSticker);
        Assert.Contains(":st[", withSticker);
    }

    [Fact]
    public void StickerWear_IsComparedAsBits()
    {
        var scraped = StickerA with { WearBits = StickerA.WearBits + 1 };
        Assert.NotEqual(Key(Base with { Stickers = [StickerA] }), Key(Base with { Stickers = [scraped] }));
    }

    [Fact]
    public void StickerOffsets_ArePartOfTheTrace()
    {
        var moved = StickerA with { OffsetXBits = 0x3e000000 };
        Assert.NotEqual(Key(Base with { Stickers = [StickerA] }), Key(Base with { Stickers = [moved] }));
    }

    [Fact]
    public void StickerOrder_DoesNotMatter()
    {
        Assert.Equal(
            Key(Base with { Stickers = [StickerA, StickerB] }),
            Key(Base with { Stickers = [StickerB, StickerA] }));
    }

    [Fact]
    public void Keychains_ArePartOfTheTrace_IncludingThePattern()
    {
        var withCharm = Key(Base with { Keychains = [Charm] });
        var otherPattern = Key(Base with { Keychains = [Charm with { Pattern = 1 }] });

        Assert.NotEqual(Key(Base), withCharm);
        Assert.Contains(":kc[", withCharm);
        Assert.NotEqual(withCharm, otherPattern);
    }

    [Fact]
    public void ASticker_IsNotTheSameAsAKeychain()
    {
        Assert.NotEqual(Key(Base with { Stickers = [Charm] }), Key(Base with { Keychains = [Charm] }));
    }

    [Fact]
    public void Key_HasTheVersionedCanonicalShape()
    {
        Assert.Equal("v1:d30:p2:w3e0e0211:s666", Key(Base));
        Assert.StartsWith(ItemTrace.KeyVersion + ":", Key(Base with { Stickers = [StickerA] }));
    }

    [Fact]
    public void OverlongKey_IsUntraceable_NotTruncated()
    {
        // A truncated key could collide with another item's — refuse instead.
        var many = Enumerable.Range(0, 40)
            .Select(i => StickerA with { Slot = (uint)i, StickerId = (uint)(100_000 + i) })
            .ToList();
        var certificate = ItemCertificateBuilder.Build(Base with { Stickers = many });

        var trace = ItemTrace.FromCertificate(certificate, "1000");

        Assert.Equal(ItemTraceStatus.Untraceable, trace.Status);
        Assert.Equal(ItemTraceFailure.KeyTooLong, trace.Failure);
    }

    [Fact]
    public void MalformedSticker_MakesTheWholeCertificateInvalid()
    {
        var body = ItemCertificateBuilder.BuildProtobuf(Base);
        // Field 12 (sticker) carrying slot as a fixed32 — wrong wire type.
        var sticker = new List<byte>();
        ItemCertificateBuilder.WriteVarint(sticker, (1 << 3) | 5);
        sticker.AddRange([0, 0, 0, 0]);
        ItemCertificateBuilder.WriteVarint(body, (12 << 3) | 2);
        ItemCertificateBuilder.WriteVarint(body, (ulong)sticker.Count);
        body.AddRange(sticker);

        var trace = ItemTrace.FromCertificate(ItemCertificateBuilder.Wrap(body), "1000");

        Assert.Equal(ItemTraceStatus.Invalid, trace.Status);
    }
}
