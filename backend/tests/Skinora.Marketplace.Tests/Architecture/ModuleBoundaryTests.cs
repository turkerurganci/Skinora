using System.Xml.Linq;

namespace Skinora.Marketplace.Tests.Architecture;

/// <summary>
/// T182 (05 §12.1) — the marketplace depends on four projects and no module
/// depends on it. Read from the project files: code cannot use a project it
/// does not reference.
/// </summary>
[Trait("Category", "Architecture")]
public class ModuleBoundaryTests
{
    private const string Marketplace = "Skinora.Marketplace";

    [Fact]
    public void Marketplace_References_Only_Its_Four_Projects()
    {
        Assert.Equal(
            ["Skinora.Platform", "Skinora.Shared", "Skinora.Transactions", "Skinora.Users"],
            References()[Marketplace].Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Only_The_Composition_Root_References_The_Marketplace()
    {
        var references = References();
        // Fail on a broken scan instead of passing on an empty list.
        Assert.Contains("Skinora.Transactions", references.Keys);
        Assert.Contains("Skinora.Shared", references.Keys);

        Assert.Equal(["Skinora.API"], references.Where(p => p.Value.Contains(Marketplace)).Select(p => p.Key));
    }

    private static Dictionary<string, List<string>> References() => Directory
        .EnumerateFiles(SourceRoot(), "*.csproj", SearchOption.AllDirectories)
        .ToDictionary(
            f => Path.GetFileNameWithoutExtension(f),
            f => XDocument.Load(f).Descendants("ProjectReference")
                .Select(r => Path.GetFileNameWithoutExtension(r.Attribute("Include")!.Value.Replace('\\', '/')))
                .ToList());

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
