using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Skinora.Marketplace.Application.Listings;

/// <summary>
/// T189 (⚠ GÜVENLİK, 07 §13.2) — the seller name the buyer sees before the
/// approval: links and anything that identifies the Steam account are removed.
/// The raw name goes into no answer, log or table.
/// </summary>
public static class SellerDisplayName
{
    public const int MaxLength = 32;

    /// <summary>Steam allows 32 characters; these only bound the work.</summary>
    private const int MaxInputLength = 128;
    private const int MaxNormalizedLength = 256;

    /// <summary>Returns null when fewer than two letters or digits are left.</summary>
    public static string? Filter(string? steamName)
    {
        if (string.IsNullOrWhiteSpace(steamName))
            return null;

        try
        {
            return FilterNormalized(Normalize(steamName));
        }
        catch (RegexMatchTimeoutException)
        {
            // One seller's name must not fail the whole list.
            return null;
        }
    }

    private static string? FilterNormalized(string name)
    {
        // Removing or cutting a piece can make a new one out of what is left
        // ("sksite.comite.com"), so repeat until nothing changes. Every round
        // that changes the text shortens it, so this ends.
        string before;
        do
        {
            before = name;
            foreach (var pattern in Patterns)
                name = Remove(name, pattern);
            name = Cut(Trim(Whitespace.Replace(name, " ")), MaxLength);
        }
        while (name != before);

        return name.EnumerateRunes().Count(Rune.IsLetterOrDigit) < 2 ? null : name;
    }

    /// <summary>First letter of a filtered name in upper case; its first digit when it has no letter.</summary>
    public static string? Initial(string? filteredName)
    {
        if (filteredName is null)
            return null;
        var runes = filteredName.EnumerateRunes().Where(Rune.IsLetterOrDigit).ToList();
        var first = runes.Where(Rune.IsLetter).Append(runes[0]).First();
        return Rune.ToUpperInvariant(first).ToString();
    }

    /// <summary>
    /// Step 1: NFKC, without invisible, control and direction characters.
    /// Digits of every script become 0–9 and marks drawn over a character
    /// (strike-through, key cap) are dropped, or they would hide a number from
    /// the patterns while a person still reads it.
    /// </summary>
    private static string Normalize(string value)
    {
        // Runes first: an unpaired surrogate (read as U+FFFD) would make Normalize throw.
        var valid = string.Concat(Cut(value, MaxInputLength).EnumerateRunes());
        var result = new StringBuilder(valid.Length);
        foreach (var rune in valid.Normalize(NormalizationForm.FormKC).EnumerateRunes())
        {
            var text = rune.ToString();
            var digit = CharUnicodeInfo.GetDigitValue(text, 0);
            if (digit >= 0)
                result.Append((char)('0' + digit));
            else if (Rune.IsWhiteSpace(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.Control)
                result.Append(' ');
            else if (!IsInvisible(rune) && !IsOverlay(rune.Value))
                result.Append(text);
        }
        return Cut(result.ToString(), MaxNormalizedLength);
    }

    private static bool IsInvisible(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
        // Blank, though Unicode counts them as letters, marks or symbols: Hangul
        // fillers, Khmer inherent vowels, the empty Braille cell, U+FFFD, and the
        // Mongolian and general variation selectors.
        || rune.Value is 0x115F or 0x1160 or 0x17B4 or 0x17B5 or 0x2800 or 0xFFFD
            or (>= 0x180B and <= 0x180F) or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF);

    /// <summary>Combining marks for any script; NFKC has already joined those that belong to a letter.</summary>
    private static bool IsOverlay(int codePoint) => codePoint
        is (>= 0x0300 and <= 0x036F) or (>= 0x1AB0 and <= 0x1AFF)
        or (>= 0x1DC0 and <= 0x1DFF) or (>= 0x20D0 and <= 0x20FF);

    private static string Cut(string value, int length) =>
        value.Length <= length ? value
        : Trim(char.IsHighSurrogate(value[length - 1]) ? value[..(length - 1)] : value[..length]);

    /// <summary>Step 6: without punctuation and spaces at both ends.</summary>
    private static string Trim(string value)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && IsEdge(value[start])) start++;
        while (end > start && IsEdge(value[end - 1])) end--;
        return value[start..end];

        static bool IsEdge(char c) => char.IsWhiteSpace(c) || char.IsPunctuation(c);
    }

    /// <summary>Searches the look-alike copy and cuts what is found from the name itself.</summary>
    private static string Remove(string name, Regex pattern)
    {
        var matches = pattern.Matches(LookalikeText.Fold(name));
        if (matches.Count == 0)
            return name;
        var rest = new StringBuilder(name.Length);
        var from = 0;
        foreach (Match match in matches)
        {
            rest.Append(name, from, match.Index - from);
            from = match.Index + match.Length;
        }
        return rest.Append(name, from, name.Length - from).ToString();
    }

    // --- Patterns ---
    // They run on LookalikeText.Fold: every slash is "/", every colon ":", and a
    // letter that only looks like a Latin one is that Latin letter.

    /// <summary>Neither a letter nor a digit. Modifier letters (Lm) are drawn as marks, so they count as marks.</summary>
    private const string Separator = @"[^\p{Lu}\p{Ll}\p{Lt}\p{Lo}\p{Nd}]";

    /// <summary>
    /// A dot, also as written to get past a filter; several in a row are one. A
    /// comma or a raised dot counts only without spaces around it, or "Ali • Veli"
    /// would be a link.
    /// </summary>
    private const string Dot =
        @"(?:[\s\u00B7]*\.[\s.\u00B7]*|\u00B7+|\s*[(\[{<]\s*[.\u00B7][\s.\u00B7]*[)\]}>]\s*|"
        + Separator + "+(?:dot|nokta)" + Separator + "+)";

    private const string Dash = @"[\-\u2010-\u2015\u2212]";

    /// <summary>What may stand between the digits of one number.</summary>
    private const string Gap = Separator + "*";

    private const string Digits = @"\d(?:" + Gap + @"\d)*";

    /// <summary>A digit, or a letter read as 0 or 1. Only where the rest of the form leaves no doubt.</summary>
    private const string DigitLike = @"[\doil]";

    private static readonly Regex[] Patterns =
    [
        // Step 2: a link with a scheme or "www.".
        Pattern(@"(?:[a-z][a-z0-9+.\-]*\s*:\s*/\s*/|www" + Dot + @")\S*"),

        // Step 3: a letter or digit, a dot, an ending of at least two letters, and the path after it.
        Pattern(@"[\p{L}\p{Nd}][\p{L}\p{Nd}_\-]*(?:" + Dot + @"[\p{L}\p{Nd}_\-]+)*" + Dot
            + @"(?:xn--[a-z0-9\-]+|\p{L}{2,})(?:\s*[/:?#]\S*)?"),

        // Step 4: SteamID forms and profile paths.
        Pattern(@"(?:profiles|id)\s*/\s*\S*"),
        Pattern("steam" + Gap + DigitLike + Separator + "+" + DigitLike + Separator + "+" + Digits),
        Pattern(@"[\[(]?\s*[a-z]\s*:[\s:]*[\dil]\s*:[\s:]*" + Digits + @"\s*[\])]?"),
        Pattern(string.Join(Gap, "7", "6", "5", "6", "[1il]", "[1il]", "9") + "(?:" + Gap + DigitLike + "){10}"),

        // Step 5: a long number, and a CS2 friend code. Glued to other text the
        // code counts only when its second half has a digit ("Super-Mario" stays).
        Pattern(@"\d{8,}"),
        Pattern("[a-z0-9]{5}" + Dash
            + @"(?:\d[a-z0-9]{3}|[a-z0-9]\d[a-z0-9]{2}|[a-z0-9]{2}\d[a-z0-9]|[a-z0-9]{3}\d)"),
        // Looks around itself, which the linear engine cannot do; its length is
        // fixed, so there is nothing to backtrack over.
        Pattern(@"(?<![\p{L}\p{Nd}])[a-z0-9]{5}" + Dash + @"[a-z0-9]{4}(?![\p{L}\p{Nd}])", RegexOptions.None),
    ];

    private static readonly Regex Whitespace = Pattern(@"\s+");

    // NonBacktracking: the time grows with the length of the name, whatever is in
    // it. The timeout is a backstop.
    private static Regex Pattern(string pattern, RegexOptions engine = RegexOptions.NonBacktracking) => new(
        pattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | engine,
        TimeSpan.FromSeconds(1));
}
