using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using Skinora.Marketplace.Application.Pricing;
using Skinora.Marketplace.Application.Selling;
using Skinora.Shared.Enums;
using Skinora.Shared.Steam;
using Skinora.Shared.Tests.TestSupport;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Marketplace.Tests.Unit;

/// <summary>T190 — the parts of publishing that need no database.</summary>
[Trait("Category", "Unit")]
public class SellingRulesTests
{
    // ---------------- price (07 §13.5) ----------------

    [Theory]
    [InlineData("50", 50)]
    [InlineData("50.0", 50)]
    [InlineData("50.05", 50.05)]
    [InlineData("0.99", 0.99)]
    [InlineData("0", 0)] // a number; the limits refuse it
    [InlineData("999999999999.99", 999999999999.99)]
    public void A_Price_Is_Read_As_Written_In_Every_Culture(string text, double expected)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (var culture in new[] { "en-US", "tr-TR", "de-DE", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Assert.True(MarketPrice.TryParse(text, out var price));
                Assert.Equal((decimal)expected, price);
                Assert.Equal("1234.50", MarketPrice.Format(1234.5m));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    // ---------------- item ----------------

    private static InventoryItemSnapshot Item(
        string name = "AK-47 | Redline (Field-Tested)", string assetId = "27348562891", string classId = "2",
        string? certificate = "", bool tradeable = true, string? type = "Classified Rifle") =>
        new(assetId, classId, null, name, name, null, null, type, null, tradeable)
        {
            AssetProperties = certificate is null
                ? []
                :
                [
                    new InventoryAssetProperty(
                        ItemCertificateDecoder.CertificatePropertyId, "Item Certificate", null, null,
                        certificate.Length > 0 ? certificate : ItemCertificateBuilder.ForAsset(assetId)),
                ],
        };

    [Fact]
    public void What_Cannot_Be_Proven_Or_Stored_Cannot_Be_Sold()
    {
        Assert.Equal(ItemProblem.None, SellableItem.Of(Item()).Problem);
        Assert.Equal(ItemProblem.TradeLocked, SellableItem.Of(Item(tradeable: false)).Problem);
        InventoryItemSnapshot[] untraceable =
        [
            Item(certificate: null),
            Item(certificate: "C0DE"),
            // Another item's certificate.
            Item(certificate: ItemCertificateBuilder.ForAsset("1")),
            // The listing's columns would cut or refuse these.
            Item(name: ""),
            Item(name: new string('x', 201)),
            Item(classId: ""),
            Item(classId: new string('1', 21)),
            // No wear between 0 and 1.
            Item(certificate: ItemCertificateBuilder.ForAsset("27348562891", 1, BitConverter.SingleToUInt32Bits(1.5f))),
            Item(certificate: ItemCertificateBuilder.ForAsset("27348562891", 1, BitConverter.SingleToUInt32Bits(float.NaN))),
        ];
        for (var i = 0; i < untraceable.Length; i++)
        {
            var item = SellableItem.Of(untraceable[i]);
            Assert.True(item is { Problem: ItemProblem.NotTraceable, Listed: null }, $"item {i}: {item.Problem}");
        }
    }

    [Fact]
    public void The_Look_Comes_From_The_Certificate()
    {
        var item = SellableItem.Of(Item(certificate: ItemCertificateBuilder.ForAsset(
            "27348562891", 412, BitConverter.SingleToUInt32Bits(0.2214f)))).Listed!;

        Assert.Equal((412, 0.2214m), (item.PaintSeed, Math.Round(item.Wear, 6)));
        Assert.True(item.Wear.Scale <= 9);
    }

    // ---------------- product (06 §2.43, §2.44, §3.31) ----------------

    [Theory]
    [InlineData("AK-47 | Redline (Field-Tested)", "Classified Rifle",
        "ak-47-redline-field-tested", MarketplaceProductCategory.RIFLE, "AK-47", MarketplaceItemExterior.FIELD_TESTED, false, false, "Classified")]
    [InlineData("StatTrak™ AWP | Asiimov (Battle-Scarred)", "StatTrak™ Covert Sniper Rifle",
        "stattrak-awp-asiimov-battle-scarred", MarketplaceProductCategory.SNIPER_RIFLE, "AWP", MarketplaceItemExterior.BATTLE_SCARRED, true, false, "Covert")]
    [InlineData("Souvenir M4A1-S | Knight (Factory New)", "Souvenir Classified Rifle",
        "souvenir-m4a1-s-knight-factory-new", MarketplaceProductCategory.RIFLE, "M4A1-S", MarketplaceItemExterior.FACTORY_NEW, false, true, "Classified")]
    [InlineData("★ Karambit", "★ Covert Knife",
        "karambit", MarketplaceProductCategory.KNIFE, "Karambit", null, false, false, "Covert")]
    [InlineData("★ Sport Gloves | Vice (Minimal Wear)", "★ Extraordinary Gloves",
        "sport-gloves-vice-minimal-wear", MarketplaceProductCategory.GLOVES, "Sport Gloves", MarketplaceItemExterior.MINIMAL_WEAR, false, false, "Extraordinary")]
    [InlineData("MAC-10 | Case Hardened (Well-Worn)", "Mil-Spec Grade SMG",
        "mac-10-case-hardened-well-worn", MarketplaceProductCategory.SMG, "MAC-10", MarketplaceItemExterior.WELL_WORN, false, false, "Mil-Spec Grade")]
    [InlineData("M4A4 | 龍王 (Dragon King) (Field-Tested)", "Classified Rifle",
        "m4a4-龍王-dragon-king-field-tested", MarketplaceProductCategory.RIFLE, "M4A4", MarketplaceItemExterior.FIELD_TESTED, false, false, "Classified")]
    [InlineData("Negev | Prototype (Field-Tested)", null,
        "negev-prototype-field-tested", MarketplaceProductCategory.OTHER, "Negev", MarketplaceItemExterior.FIELD_TESTED, false, false, null)]
    public void A_Product_Is_Read_From_Its_Steam_Name(
        string name, string? type, string slug, MarketplaceProductCategory category, string weapon,
        MarketplaceItemExterior? exterior, bool statTrak, bool souvenir, string? rarity)
    {
        var product = ProductNames.Describe(Item(name, type: type));

        // The address is ASCII; other letters leave a dash.
        Assert.Equal(slug.Replace("龍王-", string.Empty, StringComparison.Ordinal), product.Slug);
        Assert.Equal(
            (name, category, weapon, exterior, statTrak, souvenir, rarity),
            (product.MarketHashName, product.Category, product.Weapon, product.Exterior, product.IsStatTrak,
                product.IsSouvenir, product.Rarity));
    }

    [Fact]
    public void Any_Name_Gets_An_Address()
    {
        Assert.Equal("item", ProductNames.Slug("龍王"));
        Assert.Equal("item", ProductNames.Slug("★"));
        Assert.Equal(200, ProductNames.Slug(new string('x', 500)).Length);
        var suffixed = ProductNames.SlugWithSuffix("item", "龍王");
        Assert.Matches("^item-[0-9a-f]{8}$", suffixed);
        Assert.Equal(suffixed, ProductNames.SlugWithSuffix("item", "龍王"));
        Assert.NotEqual(suffixed, ProductNames.SlugWithSuffix("item", "王龍"));
    }

    // ---------------- the shared price queue ----------------

    /// <summary>Ten sellers with a hundred items each fill the list exactly; none is left out.</summary>
    [Fact]
    public void Big_Inventories_Leave_Room_For_The_Other_Sellers()
    {
        var clock = new FakeTimeProvider();
        var share = new PriceRequestShare(clock);
        var viewed = new ViewedProducts(clock);

        for (var seller = 0; seller < 10; seller++)
        {
            var sellerId = Guid.NewGuid();
            var products = Enumerable.Range(0, 100).ToDictionary(i => $"{seller}-{i}", _ => Guid.NewGuid());
            // Looks at the page three times: that is no more room.
            for (var look = 0; look < 3; look++)
            {
                var taken = share.Take(sellerId, products.Keys.Skip(look * 30).ToList());
                Assert.True(taken.Count <= 20);
                viewed.Add(taken.Select(name => products[name]).ToList());
            }
            Assert.Equal((seller + 1) * 20, viewed.Current().Count);
        }
        Assert.Equal(ViewedProducts.Capacity, viewed.Current().Count);
    }

    [Fact]
    public void A_Place_Is_Kept_While_It_Is_Looked_At_And_Free_After_Five_Minutes()
    {
        var clock = new FakeTimeProvider();
        var share = new PriceRequestShare(clock);
        var sellerId = Guid.NewGuid();
        var first = Enumerable.Range(0, 20).Select(i => $"a{i}").ToList();
        Assert.Equal(20, share.Take(sellerId, first).Count);
        Assert.Empty(share.Take(sellerId, ["b"]));

        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(["a0"], share.Take(sellerId, ["b", "a0"]));
        clock.Advance(TimeSpan.FromMinutes(2));

        // a0 was looked at two minutes ago, the other nineteen are over.
        Assert.Equal(19, share.Take(sellerId, first.Select(n => "c" + n).ToList()).Count);
    }
}
