using System.Globalization;
using System.Text.RegularExpressions;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T190 (⚠ PARA) — a price as it is written in a request (07 §13.5): digits, and at
/// most two decimals after a point. Nothing is rounded, trimmed or guessed.
/// </summary>
/// <remarks>
/// Stricter than P2P's parser on purpose: that one takes <c>1,000</c> as a
/// thousand, so a seller who writes a decimal comma would get a price a hundred
/// times too high.
/// </remarks>
public static partial class MarketPrice
{
    public static bool TryParse(string? text, out decimal price)
    {
        price = 0m;
        return text is not null && Written().IsMatch(text)
            && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out price);
    }

    public static string Format(decimal price) => price.ToString("0.00", CultureInfo.InvariantCulture);

    // Bounded length; [0-9] because \d also takes other alphabets' digits.
    [GeneratedRegex(@"\A(0|[1-9][0-9]{0,11})(\.[0-9]{1,2})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Written();
}
