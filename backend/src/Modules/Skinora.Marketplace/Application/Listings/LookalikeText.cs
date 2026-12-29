using System.Text;

namespace Skinora.Marketplace.Application.Listings;

/// <summary>
/// T189 (⚠ GÜVENLİK, 07 §13.2) — a copy of a name in which characters that only
/// look like the ones the patterns search for are replaced by those. It is
/// searched, never shown, and has the same length as the name, so what is found
/// in it is cut from the name at the same place.
/// </summary>
internal static class LookalikeText
{
    /// <summary>Stands for every mark that is read as a dot but also used between words ("Ali • Veli").</summary>
    public const char RaisedDot = '\u00B7';

    private static readonly Dictionary<char, char> Lookalikes = Build(
        // Cyrillic, Greek, Armenian, Cherokee, Latin small capitals and barred letters.
        ('a', "\u0410\u0430\u0391\u03B1\u0251\u1D00\u13AA"),
        ('b', "\u0412\u0432\u0392\u03B2\u0299"),
        ('c', "\u0421\u0441\u1D04\u13DF"),
        ('d', "\u0500\u0501\u0110\u0111\u1D05"),
        ('e', "\u0415\u0435\u0404\u0454\u0395\u03B5\u1D07\u13AC"),
        ('f', "\uA730"),
        ('g', "\u0261\u0262\u050C\u050D"),
        ('h', "\u041D\u043D\u04BA\u04BB\u0397\u0570\u029C"),
        ('i', "\u0406\u0456\u0399\u03B9\u0131\u0269\u026A"),
        ('j', "\u0408\u0458"),
        ('k', "\u041A\u043A\u039A\u03BA\u1D0B"),
        ('l', "\u04C0\u04CF\u0141\u0142\u01C0\u029F"),
        ('m', "\u041C\u043C\u039C\u1D0D\u13B7"),
        ('n', "\u039D\u03B7\u0578\u0274"),
        ('o', "\u041E\u043E\u039F\u03BF\u03C3\u0555\u0585\u00D8\u00F8\u1D0F"),
        ('p', "\u0420\u0440\u03A1\u03C1\u1D18"),
        ('q', "\u051A\u051B"),
        ('r', "\u0433\u0280"),
        ('s', "\u0405\u0455\u054F\uA731\u13DA"),
        ('t', "\u0422\u0442\u03A4\u03C4\u1D1B\u13A2"),
        ('u', "\u03C5\u054D\u057D\u1D1C"),
        ('v', "\u0474\u0475\u03BD\u1D20"),
        ('w', "\u051C\u051D\u0460\u0461\u03C9\u1D21"),
        ('x', "\u0425\u0445\u03A7\u03C7"),
        ('y', "\u0423\u0443\u04AE\u04AF\u03A5\u028F"),
        ('z', "\u0396\u1D22"),
        // Ratio, modifier colons, Armenian, Hebrew, Syriac, Ethiopic, Runic, Lisu.
        (':', "\u2236\u02D0\u02F8\uA789\u0589\u05C3\u0703\u0704\u1361\u16EC\u205A\u2982\uA4FD"),
        // Division, fraction and box-drawing slashes, backslash.
        ('/', "\\\u2044\u2215\u2571\u27CB\u29F8\u3033"),
        ('.', "\u3002\u06D4\u0702"),
        // Commas; bullets, circles and other raised or centred dots.
        (RaisedDot, ",\u201A\u060C\u3001\u2022\u2027\u2219\u22C5\u2218\u25CB\u25CF\u25D8\u25E6\u25C9"
            + "\u26AA\u26AB\u2981\u2B24\u2B1D\u2E30\u2E31\u2E33\u16EB\u30FB\uA78F"));

    public static string Fold(string value) =>
        string.Create(value.Length, value, static (result, source) =>
        {
            for (var i = 0; i < result.Length; i++)
                result[i] = Fold(source[i]);
        });

    private static char Fold(char c)
    {
        if (Lookalikes.TryGetValue(c, out var plain))
            return plain;
        if (char.IsAscii(c) || !char.IsLetter(c))
            return c;
        // Without its accent: "É" is read as "E".
        var bare = c.ToString().Normalize(NormalizationForm.FormD)[0];
        return Lookalikes.GetValueOrDefault(bare, bare);
    }

    private static Dictionary<char, char> Build(params (char Plain, string Lookalikes)[] groups) =>
        groups.SelectMany(g => g.Lookalikes.Select(c => (c, g.Plain))).ToDictionary(p => p.c, p => p.Plain);
}
