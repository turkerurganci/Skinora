using System.Text.RegularExpressions;
using Skinora.API.BackgroundJobs.Chains;

namespace Skinora.API.Tests.Unit.BackgroundJobs;

/// <summary>T223 — which jobs are chains, and which of their links may run.</summary>
[Trait("Category", "Unit")]
public sealed class JobChainCatalogTests
{
    [Theory]
    [InlineData("20", 6, true)] // the next one
    [InlineData("20", 9, true)]
    [InlineData("20", 5, false)] // the same number, offered by a second chain
    [InlineData("20", 4, false)]
    [InlineData("20", 0, false)] // created before links were numbered
    [InlineData("10", 5, true)] // the same link again: Hangfire repeats a run whose process died
    public void OnlyANewerLink_OrTheSameOneAgain_MayRun(string jobId, long generation, bool expected) =>
        Assert.Equal(expected, new JobChainState(5, "10", null, null).Admits(jobId, generation));

    [Fact]
    public void WithNothingRemembered_AnyLinkMayRun() => Assert.True(JobChainState.Empty.Admits("1", 0));

    /// <summary>
    /// A job that schedules its own interface and is not in the catalog would be
    /// neither kept single nor restarted — the defect of this task again.
    /// </summary>
    [Fact]
    public void EveryJobThatSchedulesItself_IsInTheCatalog()
    {
        var found = Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Select(File.ReadAllText)
            .SelectMany(text => Regex.Matches(text, @"\.Schedule<(\w+)>")
                .Select(m => m.Groups[1].Value)
                .Where(type => Regex.IsMatch(text, $@"class\s+(\w+\s*:[^{{]*\b{type}\b|{type}\b)")))
            .ToHashSet();

        Assert.Equal(JobChain.All.Select(c => c.JobType.Name).ToHashSet(), found);
    }

    private static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Skinora.sln"))) dir = dir.Parent;
        return Path.Combine(
            dir?.FullName ?? throw new InvalidOperationException("Skinora.sln not found."), "src");
    }
}
