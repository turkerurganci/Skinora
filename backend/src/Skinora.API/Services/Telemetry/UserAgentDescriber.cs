using System.Text.RegularExpressions;
using Skinora.Shared.Enums;

namespace Skinora.API.Services.Telemetry;

/// <summary>
/// Small user-agent reader for the monitoring screens (T172s): a label a person
/// can read, the device class and whether the caller is a robot. Deliberately
/// coarse — it names the common browsers and says nothing about the rest.
/// </summary>
public static partial class UserAgentDescriber
{
    // Order matters: Edge, Opera, Samsung Internet and Yandex also say "Chrome",
    // and Chrome also says "Safari".
    private static readonly (string Token, string Name)[] Browsers =
    [
        ("Edg/", "Edge"), ("EdgA/", "Edge"), ("EdgiOS/", "Edge"),
        ("OPR/", "Opera"), ("OPiOS/", "Opera"),
        ("SamsungBrowser/", "Samsung Internet"),
        ("YaBrowser/", "Yandex"),
        ("FxiOS/", "Firefox"), ("Firefox/", "Firefox"),
        ("CriOS/", "Chrome"), ("Chrome/", "Chrome"),
        ("Safari/", "Safari"),
    ];

    // iPhone/iPad say "like Mac OS X" and Android says "Linux".
    private static readonly (string Token, string Name)[] Systems =
    [
        ("iPhone", "iOS"), ("iPad", "iPadOS"), ("iPod", "iOS"),
        ("Android", "Android"),
        ("Windows", "Windows"),
        ("CrOS", "ChromeOS"),
        ("Mac OS X", "macOS"), ("Macintosh", "macOS"),
        ("Linux", "Linux"),
    ];

    /// <summary><c>Chrome · Windows</c>, or null when neither part is recognised.</summary>
    public static string? Describe(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return null;

        var browser = Find(Browsers, userAgent);
        var system = Find(Systems, userAgent);
        return (browser, system) switch
        {
            (null, null) => null,
            (null, _) => system,
            (_, null) => browser,
            _ => $"{browser} · {system}",
        };
    }

    public static VisitDeviceType DeviceTypeOf(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return VisitDeviceType.DESKTOP;
        if (userAgent.Contains("iPad", StringComparison.Ordinal)
            || userAgent.Contains("Tablet", StringComparison.OrdinalIgnoreCase))
        {
            return VisitDeviceType.TABLET;
        }
        if (userAgent.Contains("Mobi", StringComparison.Ordinal)
            || userAgent.Contains("iPhone", StringComparison.Ordinal))
        {
            return VisitDeviceType.MOBILE;
        }
        // An Android device that does not call itself mobile is a tablet.
        return userAgent.Contains("Android", StringComparison.Ordinal)
            ? VisitDeviceType.TABLET
            : VisitDeviceType.DESKTOP;
    }

    /// <summary>Crawlers, previews, monitors and scripts. A missing user agent counts as one.</summary>
    public static bool IsBot(string? userAgent) =>
        string.IsNullOrWhiteSpace(userAgent) || BotPattern().IsMatch(userAgent);

    private static string? Find((string Token, string Name)[] table, string userAgent)
    {
        foreach (var (token, name) in table)
        {
            if (userAgent.Contains(token, StringComparison.Ordinal)) return name;
        }
        return null;
    }

    // "Cubot" is a phone brand, not a robot.
    [GeneratedRegex(
        @"(?<!cu)bot|crawl|spider|slurp|headless|lighthouse|facebookexternalhit|preview|monitor|uptime|curl/|wget/|python|httpclient|axios/|node-fetch|go-http|okhttp|java/|phantomjs|puppeteer|playwright",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BotPattern();
}
