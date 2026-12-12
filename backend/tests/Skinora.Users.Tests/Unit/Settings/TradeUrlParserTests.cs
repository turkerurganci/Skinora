using Skinora.Users.Application.Settings;

namespace Skinora.Users.Tests.Unit.Settings;

/// <summary>
/// T172i S3-1 — the trade URL parser (07 §5.16a) admits ASCII digits only in
/// <c>partner</c> and ASCII letters/digits in <c>token</c>. <c>char.IsDigit</c>
/// accepted every Unicode decimal digit; a full-width or Arabic-Indic partner
/// then reached the SteamID32 ownership comparison as a look-alike.
/// </summary>
[Trait("Category", "Unit")]
public class TradeUrlParserTests
{
    private readonly TradeUrlParser _sut = new();

    [Fact]
    public void Ascii_Partner_And_Token_Parse_And_Normalize()
    {
        var result = _sut.Parse("https://steamcommunity.com/tradeoffer/new/?partner=37734172&token=AbC-d_9");

        Assert.NotNull(result);
        Assert.Equal("37734172", result.Partner);
        Assert.Equal("AbC-d_9", result.Token);
        Assert.Equal("https://steamcommunity.com/tradeoffer/new/?partner=37734172&token=AbC-d_9", result.Normalized);
    }

    [Theory]
    [InlineData("３７７３４１７２")]      // full-width U+FF10–FF19
    [InlineData("٣٧٧٣٤١٧٢")]              // Arabic-Indic U+0660–0669
    [InlineData("3773417２")]             // one full-width digit among ASCII ones
    public void Partner_In_Non_Ascii_Digits_Is_Rejected(string partner)
    {
        Assert.Null(_sut.Parse($"https://steamcommunity.com/tradeoffer/new/?partner={partner}&token=AbCd1234"));
    }

    [Fact]
    public void Percent_Encoded_Full_Width_Partner_Is_Rejected()
    {
        // The query string is URL-decoded before the check: %EF%BC%93 = '３'.
        Assert.Null(_sut.Parse(
            "https://steamcommunity.com/tradeoffer/new/?partner=%EF%BC%93%EF%BC%97%EF%BC%97%EF%BC%93&token=AbCd1234"));
    }

    [Theory]
    [InlineData("ＡｂＣｄ１２")]           // full-width letters and digits
    [InlineData("AbCdé123")]              // Latin-1 letter
    [InlineData("AbCd١٢")]                // Arabic-Indic digits
    public void Token_With_Non_Ascii_Letters_Or_Digits_Is_Rejected(string token)
    {
        Assert.Null(_sut.Parse($"https://steamcommunity.com/tradeoffer/new/?partner=37734172&token={token}"));
    }
}
