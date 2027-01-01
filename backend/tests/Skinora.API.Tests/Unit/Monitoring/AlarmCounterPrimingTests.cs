using System.Text.RegularExpressions;
using Skinora.API.Monitoring;

namespace Skinora.API.Tests.Unit.Monitoring;

/// <summary>
/// T226 (<c>LabelledCounterMissesFirstEvent</c>) — <c>increase()</c> sees only the
/// change between two samples, so a labelled counter born at 1 hides the first
/// event after a start. The chain services keep their own list
/// (<c>alertRuleWiring.test.ts</c>); this one is the backend's.
/// </summary>
[Trait("Category", "Unit")]
public sealed partial class AlarmCounterPrimingTests
{
    /// <summary>Backend counters an <c>increase()</c> rule reads, each published at 0 at start.</summary>
    private static readonly string[] PublishedAtZero =
    [
        // GasFeeFallbackSeriesPrimer; every label combination: PrometheusGasFeeFallbackObserverTests.
        PrometheusGasFeeFallbackObserver.FallbackCharged.Name,
    ];

    /// <summary>Services whose own test suite holds the same list.</summary>
    private static readonly string[] GuardedElsewhere = ["skinora_ethereum_", "skinora_blockchain_"];

    [Fact]
    public void EveryCounterAnIncreaseRuleReads_IsPublishedAtZero()
    {
        var read = IncreaseOf().Matches(File.ReadAllText(RulesFile()))
            .Select(match => match.Groups[1].Value)
            .Distinct()
            .Where(name => !GuardedElsewhere.Any(name.StartsWith))
            .ToList();

        Assert.NotEmpty(read);
        Assert.True(
            read.All(PublishedAtZero.Contains),
            "An increase() rule reads a counter that is not listed here. Publish its series at 0 at start, "
            + $"then add it: {string.Join(", ", read.Except(PublishedAtZero))}");
    }

    [GeneratedRegex(@"increase\((skinora_[a-z0-9_]+)")]
    private static partial Regex IncreaseOf();

    private static string RulesFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "infra", "grafana", "provisioning", "alerting", "rules.yml");
            if (File.Exists(path)) return path;
        }

        throw new InvalidOperationException("rules.yml not found above the test directory.");
    }
}
