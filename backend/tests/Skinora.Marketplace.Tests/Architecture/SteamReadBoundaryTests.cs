using System.Text.RegularExpressions;

namespace Skinora.Marketplace.Tests.Architecture;

/// <summary>
/// T186 (05 §12.9, O1) — P2P neither makes the marketplace's Steam reads nor
/// looks at what they leave behind. Read from the sources.
/// </summary>
[Trait("Category", "Architecture")]
public class SteamReadBoundaryTests
{
    [Fact]
    public void Only_The_Marketplace_Uses_The_Reserved_Reads() =>
        AssertNamedOnlyIn(@"\bIReservedSteamReads\b",
        [
            "Modules/Skinora.Marketplace/Application/SteamReads/MarketplaceSteamReads.cs",
            "Modules/Skinora.Marketplace/SteamReadsRegistration.cs",
            "Modules/Skinora.Steam/Application/Inventory/HttpReservedSteamReads.cs",
            "Modules/Skinora.Transactions/Application/Steam/IReservedSteamReads.cs",
            "Skinora.API/Configuration/SteamModule.cs",
        ]);

    [Fact]
    public void Only_The_Read_Memory_Knows_Its_Redis_Keys() =>
        AssertNamedOnlyIn("steam-reads:|trade-samples:|trade-result:|seller-inventory:",
            ["Modules/Skinora.Marketplace/Infrastructure/SteamReads/RedisMarketplaceReadMemory.cs"]);

    private static void AssertNamedOnlyIn(string pattern, string[] expected)
    {
        var root = SourceRoot();
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(f => !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal))
            .Where(f => Regex.IsMatch(File.ReadAllText(Path.Combine(root, f)), pattern));

        Assert.Equal(expected.Order(StringComparer.Ordinal), files.Order(StringComparer.Ordinal));
    }

    private static string SourceRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Skinora.sln")))
                return Path.Combine(dir.FullName, "src");
        }
        throw new InvalidOperationException("Skinora.sln not found above the test output.");
    }
}
