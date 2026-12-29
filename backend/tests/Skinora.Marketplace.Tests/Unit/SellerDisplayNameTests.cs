using Skinora.Marketplace.Application.Listings;

namespace Skinora.Marketplace.Tests.Unit;

/// <summary>T189 (⚠ GÜVENLİK, 07 §13.2) — what is left of a Steam name before the approval.</summary>
public class SellerDisplayNameTests
{
    [Theory]
    // The table of 07 §13.2.
    [InlineData("ste\u200Bam", "steam")]
    [InlineData("https://x.y/z", null)]
    [InlineData("Ali skinsite.com", "Ali")]
    [InlineData("7656 1198 0123 45678", null)]
    [InlineData("Ali 123456789", "Ali")]
    [InlineData("sksite.comite.com", null)]
    [InlineData("Mr.Bean", null)]
    [InlineData("@ali", "ali")]
    // Ordinary names stay.
    [InlineData("Ali", "Ali")]
    [InlineData("Çağrı Öztürk", "Çağrı Öztürk")]
    [InlineData("  Ali   Veli  ", "Ali Veli")]
    [InlineData("★ Ali ★", "★ Ali ★")]
    [InlineData("Ali • Veli", "Ali • Veli")]
    [InlineData("Player1234", "Player1234")]
    [InlineData("Super-Mario", "Super-Mario")]
    [InlineData("Дмитрий", "Дмитрий")]
    [InlineData("小明", "小明")]
    // Links and domains, however the dot is written.
    [InlineData("Ali HTTPS://Skin.Site/ab?c=d", "Ali")]
    [InlineData("Ali www.site", "Ali")]
    [InlineData("Ali steam://openurl/x", "Ali")]
    [InlineData("Ali skinsite . com", "Ali")]
    [InlineData("Ali skinsite(dot)com", "Ali")]
    [InlineData("Ali skinsite [ DOT ] com", "Ali")]
    [InlineData("Ali skinsite (nokta) com", "Ali")]
    [InlineData("Ali skinsite。com", "Ali")]
    [InlineData("Ali skinsite．com", "Ali")]
    [InlineData("Ali skinsite•com", "Ali")]
    [InlineData("Ali ski\u200Bnsite.c\u2060om", "Ali")]
    [InlineData("Ali s\u0336k\u0336i\u0336n\u0336.\u0336c\u0336o\u0336m\u0336", "Ali")]
    [InlineData("Ali shop.xn--p1ai/u/7", "Ali")]
    [InlineData("Ali пример.рф", "Ali")]
    [InlineData("steamcommunity.com/id/ali", null)]
    [InlineData("a.b.c.site.com/x Veli", "Veli")]
    // Steam ids.
    [InlineData("76561198012345678", null)]
    [InlineData("Ali76561198012345678", "Ali")]
    [InlineData("Ali 7-6-5-6-1-1-9-8-0-1-2-3-4-5-6-7-8", "Ali")]
    [InlineData("Ali 7656119.8012345.678", "Ali")]
    [InlineData("Ali ７６５６１１９８０１２３４５６７８", "Ali")]
    [InlineData("Ali ❼❻❺❻❶❶❾❽⓿❶❷❸❹❺❻❼❽", "Ali")]
    [InlineData("Ali 7\uFE0F\u20E36\uFE0F\u20E35\uFE0F\u20E36 1198 0123 45678", "Ali")]
    [InlineData("Ali STEAM_0:1:26039975", "Ali")]
    [InlineData("Ali steam_1 : 0 : 2603 9975", "Ali")]
    [InlineData("Ali [U:1:52079951]", "Ali")]
    [InlineData("Ali U:1:520 799 51", "Ali")]
    [InlineData("Ali profiles/x", "Ali")]
    [InlineData("Ali id/ali123", "Ali")]
    [InlineData("Ali id / ali123", "Ali")]
    // Numbers and friend codes.
    [InlineData("Ali 1234567", "Ali 1234567")]
    [InlineData("Ali SUCVS-FADA", "Ali")]
    [InlineData("Ali ABCDE-1234", "Ali")]
    [InlineData("Ali codeabcde–12f4", "Ali code")]
    // A new number or link made by taking a code out of the middle.
    [InlineData("Ali 76561ABCDE-1234567", "Ali")]
    [InlineData("Ali skin.12345-6789com", "Ali")]
    // Any mark between the digits of a SteamID (validation B1).
    [InlineData("7656:1198:0123:45678", null)]
    [InlineData("7656~1198~0123~45678", null)]
    [InlineData("7656+1198+0123+45678", null)]
    [InlineData("7656★1198★0123★45678", null)]
    [InlineData(@"7656\1198\0123\45678", null)]
    [InlineData("Ali 7656 😀 1198 = 0123 ʼ 45678", "Ali")]
    [InlineData("Ali 7656\u200B1198\u20600123\u316445678", "Ali")]
    [InlineData("Ali 7656ll98O12о45678", "Ali")]
    // Look-alike letters, colons and slashes.
    [InlineData("STE\u0410M_0:1:1234567", null)]
    [InlineData("Ali ЅТЕАМ_0:1:1234567", "Ali")]
    [InlineData("Ali sᴛᴇᴀᴍ_0:1:1234567", "Ali")]
    [InlineData("Ali STÉAM_O:l:1234567", "Ali")]
    [InlineData("Ali STEAM_0꞉1ː1234567", "Ali")]
    [InlineData("Ali STEAM_0★1★1234567", "Ali")]
    [InlineData("U\u22361\u22361234567", null)]
    [InlineData("Ali [U::1::1234567]", "Ali")]
    [InlineData("Ali рrоfilеs/x", "Ali")]
    [InlineData("Ali іd∕ali", "Ali")]
    [InlineData("Ali ıd/ali", "Ali")]
    [InlineData("Ali httрs:∕∕x", "Ali")]
    [InlineData("Ali ԝwԝ.site", "Ali")]
    [InlineData("Ali skinsite.сом", "Ali")]
    // Dots: repeated, replaced, spelled out.
    [InlineData("skinsite..com", null)]
    [InlineData("skinsite,com", null)]
    [InlineData("skinsite dot com", null)]
    [InlineData("skinsite‧com", null)]
    [InlineData("skinsite・com", null)]
    [InlineData("skinsite●com", null)]
    [InlineData("Ali skinsite . . com", "Ali")]
    [InlineData("Ali skinsite…com", "Ali")]
    [InlineData("Ali skinsite●.com", "Ali")]
    [InlineData("Ali.skinsite(●)com", null)]
    [InlineData("skinsite-dot-com", null)]
    [InlineData("skinsite dоt com", null)]
    [InlineData("skinsite nokta com", null)]
    // Free names stay: a handle, and digits that identify nobody.
    [InlineData("@ali_veli", "ali_veli")]
    [InlineData("Ali 1998", "Ali 1998")]
    [InlineData("xX_2024_Xx", "xX_2024_Xx")]
    [InlineData("3.5 kg", "3.5 kg")]
    [InlineData("Ali 12:30", "Ali 12:30")]
    [InlineData("1+1=2", "1+1=2")]
    [InlineData("Ali, Veli", "Ali, Veli")]
    [InlineData("Steam 2024", "Steam 2024")]
    [InlineData("Dotty Noktali", "Dotty Noktali")]
    [InlineData("Ελένη Ñandú", "Ελένη Ñandú")]
    // Nothing left.
    [InlineData("a", null)]
    [InlineData("!!!", null)]
    [InlineData("\u200B\u2800\u3164", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_What_Does_Not_Identify_The_Account_Is_Left(string? steamName, string? expected) =>
        Assert.Equal(expected, SellerDisplayName.Filter(steamName));

    /// <summary>Removing one piece must never build another out of its neighbours.</summary>
    [Theory]
    [InlineData("765611www.x980123456781")]
    [InlineData("7656119https://x 8012345678")]
    [InlineData("skABCDE-1234in.cABCDE-1234om")]
    [InlineData("STEAM_0:1www.a:123456")]
    [InlineData("76561ABCDE-12341980ABCDE-123412345678")]
    public void The_Result_Is_Clean_By_Its_Own_Rule(string steamName)
    {
        var name = SellerDisplayName.Filter(steamName);
        Assert.Equal(name, SellerDisplayName.Filter(name));
        Assert.DoesNotMatch(@"\d{8}|\.\w\w", name ?? string.Empty);
    }

    [Fact]
    public void A_Long_Or_Hostile_Name_Is_Cut_And_Costs_Little()
    {
        Assert.Equal(new string('a', 32), SellerDisplayName.Filter(new string('a', 500)));
        // An emoji is two characters; half of one is not left behind.
        Assert.Equal(new string('a', 31), SellerDisplayName.Filter(new string('a', 31) + "😀"));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var part in new[] { "a.", "a ", ". ", "1-", "\uFDFA", "id/", "a:", "((dot", "\uD800",
            "7:", "7★", "steam_0:", "u::", ",", "..", "a dot ", "h:/", "765611", "www.", "12345-", "\u0410●" })
            SellerDisplayName.Filter(string.Concat(Enumerable.Repeat(part, 5000)));
        Assert.InRange(watch.ElapsedMilliseconds, 0, 2000);

        // "-dot-" can be read as a dot or as part of a word; a backtracking engine
        // tries every combination, times out and loses the name.
        Assert.Equal("1-dot-1-dot-1-dot-1-dot-1-dot-1", SellerDisplayName.Filter(string.Concat(Enumerable.Repeat("1-dot-", 40))));
    }

    [Theory]
    [InlineData("Ali", "A")]
    [InlineData("★ veli", "V")]
    [InlineData("42 zeki", "Z")]
    [InlineData("1234", "1")]
    [InlineData(null, null)]
    public void The_Initial_Is_The_First_Letter(string? name, string? expected) =>
        Assert.Equal(expected, SellerDisplayName.Initial(name));
}
