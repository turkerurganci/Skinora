using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Skinora.API.Services.Telemetry;

namespace Skinora.API.Tests.Unit.Monitoring;

/// <summary>
/// T172s — the server's allow-lists against the front end's. A key only one side
/// knows is lost silently: the endpoint answers 204 either way.
/// </summary>
[Trait("Category", "Unit")]
public partial class TelemetryCatalogParityTests
{
    private const string TelemetryFolder = "frontend/src/lib/telemetry";

    [Fact]
    public void RouteKeys_AreExactlyThePagesOfTheSite()
    {
        var root = Path.Combine(RepositoryRoot(), "frontend", "src", "app", "[locale]");
        var pages = Directory.EnumerateFiles(root, "page.tsx", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, Path.GetDirectoryName(file)!).Replace('\\', '/'))
            .Select(path => path.Split('/').Where(part => part != "." && !part.StartsWith('(')))
            .Select(parts => "/" + string.Join('/', parts))
            // The administrator's own screens and the developer pages are not measured.
            .Where(route => !AdminOrDev().IsMatch(route));

        Assert.Equal(pages.Order(StringComparer.Ordinal), TelemetryCatalog.RouteKeys.Order(StringComparer.Ordinal));
    }

    [FactWhenFrontEndIsPresent]
    public void RouteKeys_EqualTheFrontEndList() =>
        Assert.Equal(
            KeysOf("routeKeys.ts", "PAGE_VIEW_ROUTE_KEYS"),
            TelemetryCatalog.RouteKeys.Order(StringComparer.Ordinal));

    [FactWhenFrontEndIsPresent]
    public void ActionKeys_EqualTheFrontEndList() =>
        Assert.Equal(
            KeysOf("actionKeys.ts", "ACTION_KEYS"),
            TelemetryCatalog.ActionKeys.Order(StringComparer.Ordinal));

    private static IEnumerable<string> KeysOf(string file, string constant)
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), TelemetryFolder, file));
        var start = source.IndexOf($"export const {constant} = [", StringComparison.Ordinal);
        Assert.True(start >= 0, $"{constant} not found in {file}");
        var list = source[start..source.IndexOf("] as const", start, StringComparison.Ordinal)];
        return QuotedKey().Matches(list).Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal);
    }

    private static string RepositoryRoot([CallerFilePath] string thisFile = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(thisFile)!);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "frontend")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [GeneratedRegex("^/(admin|dev)(/|$)")]
    private static partial Regex AdminOrDev();

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex QuotedKey();

    /// <summary>Shown as skipped, not passed, while the front end half of T172s is not on this branch.</summary>
    private sealed class FactWhenFrontEndIsPresentAttribute : FactAttribute
    {
        public FactWhenFrontEndIsPresentAttribute()
        {
            if (!Directory.Exists(Path.Combine(RepositoryRoot(), TelemetryFolder)))
                Skip = $"{TelemetryFolder} is not on this branch yet.";
        }
    }
}
