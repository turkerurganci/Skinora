using System.Text.Json;
using Skinora.Marketplace.Application.Listings;
using Skinora.Platform.Application.Settings;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Tests.Unit;

/// <summary>T189 — the parameters of MK2 (07 §13.4, §2.6, §2.7) and the settings read for it (06 §9.7).</summary>
public class ProductListQueryTests
{
    private const string Marker = "zqmarker";

    public static TheoryData<ProductListRequest> Refused => new()
    {
        new() { Q = "a" },
        new() { Q = " " + Marker[..1] + " " },
        new() { Q = new string('a', 101) },
        new() { Q = "| |" },
        new() { Q = "a b c d e f g h i j k" },
        new() { Category = "OTHER" },
        new() { Category = "rifle" },
        new() { Category = "0" },
        new() { Category = Marker },
        new() { Weapon = new string('a', 61) },
        new() { Exterior = "FIELD_TESTED," + Marker },
        new() { Exterior = "FIELD_TESTED,,MINIMAL_WEAR" },
        new() { Exterior = "2" },
        new() { WearMin = "-0.1" },
        new() { WearMax = "1.1" },
        new() { WearMin = "0,5" },
        new() { WearMin = "0.5", WearMax = "0.4" },
        new() { PriceMin = Marker },
        new() { PriceMin = "1e9" },
        new() { PriceMax = "99999999999999999999999999" },
        new() { PriceMin = "10", PriceMax = "9.99" },
        new() { MinReputation = "5.1" },
        new() { MaxApprovalMinutes = "0" },
        new() { MaxApprovalMinutes = "1.5" },
        new() { MaxApprovalMinutes = "35791395" },
        new() { StatTrak = "1" },
        new() { Souvenir = "yes" },
        new() { Network = "tron" },
        new() { Network = "1" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void An_Unusable_Filter_Is_Refused_Without_Repeating_It(ProductListRequest request)
    {
        Assert.False(ProductListQuery.TryParse(request, out _, out var error));
        Assert.NotEmpty(error);
        Assert.DoesNotContain(Marker, error);
    }

    [Fact]
    public void Blank_Parameters_Are_Not_Filters()
    {
        Assert.True(ProductListQuery.TryParse(
            new() { Q = " ", Category = "", Exterior = "", PriceMin = " ", Network = "", StatTrak = "" }, out var query, out _));
        Assert.Equal(Text(new()), JsonSerializer.Serialize(query));
    }

    /// <summary>The parsed filter is the cache key (05 §12.11 "süzgecin düzenlenmiş hâli").</summary>
    [Fact]
    public void Equal_Requests_Give_Equal_Filters_And_Different_Ones_Do_Not()
    {
        Assert.Equal(
            Text(new() { Q = "ak  |  redline ", Exterior = "MINIMAL_WEAR,FIELD_TESTED", Page = "x", SortBy = "nothing" }),
            Text(new() { Q = "ak redline", Exterior = "FIELD_TESTED,MINIMAL_WEAR,FIELD_TESTED" }));

        var requests = new ProductListRequest[]
        {
            new(), new() { Q = "ak" }, new() { Weapon = "ak" }, new() { Category = "RIFLE" }, new() { Exterior = "WELL_WORN" },
            new() { WearMin = "0.1" }, new() { WearMax = "0.1" }, new() { PriceMin = "5" }, new() { PriceMax = "5" },
            new() { MinReputation = "5" }, new() { MaxApprovalMinutes = "5" }, new() { StatTrak = "true" },
            new() { Souvenir = "true" }, new() { Network = "TRON" }, new() { Network = "ETHEREUM" },
            new() { SortBy = "price", SortOrder = "desc" }, new() { SortBy = "publishedAt" }, new() { Page = "2" }, new() { PageSize = "2" },
        };
        Assert.Equal(requests.Length, requests.Select(Text).Distinct().Count());
    }

    [Theory]
    [InlineData(null, null, 1, 20)]
    [InlineData("3", "50", 3, 50)]
    [InlineData("0", "0", 1, 1)]
    [InlineData("-5", "101", 1, 100)]
    [InlineData("99999999999", "99999999999", 1_000_000, 100)]
    [InlineData("99999999999999999999999", "abc", 1, 20)]
    public void The_Page_Is_Kept_Inside_Its_Limits(string? page, string? pageSize, int expectedPage, int expectedSize)
    {
        var paging = MarketPaging.Parse(page, pageSize);
        Assert.Equal((expectedPage, expectedSize), (paging.Page, paging.PageSize));
        Assert.InRange(paging.Offset, 0, int.MaxValue);
    }

    [Fact]
    public void Settings_Read_Inside_Their_Own_Limits()
    {
        static int Int(string key, params (string Key, string? Value)[] stored) =>
            MarketplaceSettings.ReadInt(stored.ToDictionary(s => s.Key, s => s.Value), key);

        const string timeout = "marketplace.approval_timeout_minutes";
        Assert.Equal(45, Int(timeout, (timeout, "45")));
        foreach (var bad in new[] { null, "", "4", "1441", "45.5", "abc", "99999999999999999999999999999999" })
            Assert.Equal(30, Int(timeout, (timeout, bad)));
        Assert.Equal(30, Int(timeout));

        // The notice must come before the end of the listing.
        const string life = "marketplace.listing_lifetime_days", notice = "marketplace.listing_expiry_notice_days";
        Assert.Equal(1, Int(notice, (life, "2")));
        Assert.Equal(3, Int(notice, (life, "9999")));
    }

    [Theory]
    [InlineData("true", "5", true)]
    [InlineData("true", "0", false)]
    [InlineData("true", "-1", false)]
    [InlineData("true", null, false)]
    [InlineData("false", "5", false)]
    [InlineData("on", "5", false)]
    [InlineData(null, "5", false)]
    public void Tron_Is_Open_Only_With_An_Order_Cap(string? enabled, string? cap, bool expected) =>
        Assert.Equal(expected, MarketplaceSettings.ReadTronOpen(new Dictionary<string, string?>
        {
            [MarketplaceSettings.TronEnabledKey] = enabled,
            [MarketplaceSettings.TronOrderCapKey] = cap,
        }));

    [Fact]
    public void Networks_In_The_Filter_Are_The_Systems_Networks()
    {
        foreach (var network in Enum.GetValues<BlockchainNetwork>())
        {
            Assert.True(ProductListQuery.TryParse(new() { Network = network.ToString() }, out var query, out _));
            Assert.Equal(network, query.Network);
        }
    }

    private static string Text(ProductListRequest request)
    {
        Assert.True(ProductListQuery.TryParse(request, out var query, out var error), error);
        return JsonSerializer.Serialize(query);
    }
}
