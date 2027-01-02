using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Time.Testing;
using Prometheus;
using Skinora.API.Monitoring;

namespace Skinora.API.Tests.Unit.Monitoring;

/// <summary>
/// T180 (08 §11.8) — how long the ledger reconciliation round has been running,
/// and the <c>reconciliation-run-too-long</c> warning that reads it: over one
/// hour, whether the round is still running or already ended.
/// </summary>
[Trait("Category", "Unit")]
[Collection(MoneyGauges.Name)]
public sealed class ReconciliationRunDurationTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 28, 3, 0, 0, TimeSpan.Zero));

    private static double Started => PrometheusReconciliationRunObserver.RunStarted.Value;

    private static double LastDuration => PrometheusReconciliationRunObserver.LastRunDuration.Value;

    /// <summary>
    /// The rule's expression, computed by hand over the published gauges; null = no series, the
    /// alarm keeps its state. <paramref name="last"/> null: no round has ended since the start.
    /// </summary>
    private double? RuleValue(double? last)
    {
        double? running = Started > 0 ? _clock.GetUtcNow().ToUnixTimeSeconds() - Started : null;
        return running > last ? running : last ?? (running > 3600 ? running : null);
    }

    private double? RuleValue() => RuleValue(LastDuration);

    [Fact]
    public void The_Warning_Is_Quiet_At_One_Hour_And_Fires_Past_It_While_Running_And_After_The_End()
    {
        var threshold = Threshold();
        Assert.Equal(3600, threshold);
        var observer = new PrometheusReconciliationRunObserver(_clock);

        var run = observer.BeginRun();
        Assert.Equal(_clock.GetUtcNow().ToUnixTimeSeconds(), Started);
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.False(RuleValue() > threshold);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(RuleValue() > threshold); // still running

        run.Dispose();
        Assert.Equal(0, Started);
        Assert.Equal(3601, LastDuration);
        Assert.True(RuleValue() > threshold); // ended: stays until a shorter round

        using (observer.BeginRun())
        {
            _clock.Advance(TimeSpan.FromMinutes(6));
        }
        Assert.Equal(360, LastDuration);
        Assert.False(RuleValue() > threshold);
    }

    /// <summary>
    /// T229 tur 2 bulgu 1 (⚠ PARA) — the first round after a restart hangs: no round has ended, so
    /// there is no duration series at all, and the rule compared with it. It fired only when the
    /// next round ended, never while this one hung.
    /// </summary>
    [Fact]
    public void A_First_Round_After_A_Restart_That_Hangs_Fires_After_One_Hour()
    {
        var threshold = Threshold();
        using var run = new PrometheusReconciliationRunObserver(_clock).BeginRun();
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Null(RuleValue(last: null)); // not a healthy value either: an open alarm stays open

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(RuleValue(last: null) > threshold);
        _clock.Advance(TimeSpan.FromHours(20));
        Assert.True(RuleValue(last: null) > threshold);
    }

    [Fact]
    public void Two_Overlapping_Rounds_Show_The_Older_One_And_Ending_Twice_Counts_Once()
    {
        // Nothing stops an admin cron or a Hangfire retry from overlapping rounds.
        var observer = new PrometheusReconciliationRunObserver(_clock);
        var firstStart = _clock.GetUtcNow().ToUnixTimeSeconds();
        var first = observer.BeginRun();
        _clock.Advance(TimeSpan.FromMinutes(10));
        var secondStart = _clock.GetUtcNow().ToUnixTimeSeconds();
        var second = observer.BeginRun();
        Assert.Equal(firstStart, Started);

        first.Dispose();
        first.Dispose();
        Assert.Equal(secondStart, Started);
        second.Dispose();
        Assert.Equal(0, Started);
    }

    [Fact]
    public void The_Rule_Reads_Both_Published_Gauges()
    {
        var started = PrometheusReconciliationRunObserver.RunStarted.Name;
        var duration = PrometheusReconciliationRunObserver.LastRunDuration.Name;
        var running = $"max(time() - ({started} > 0))";
        Assert.Contains(
            $"expr: ({running} > max({duration})) or max({duration}) or ({running} > {Threshold()})\n",
            RuleBlock());
        Assert.Matches(@"severity: warning\s+category: money", RuleBlock());
    }

    /// <summary>T229 — a restart forgets the last round: no series (the alarm keeps its state), not "0 seconds" (resolved).</summary>
    [Fact]
    public async Task No_Duration_Is_Published_Before_A_Round_Ended()
    {
        var registry = Metrics.NewCustomRegistry();
        var gauge = PrometheusReconciliationRunObserver.CreateLastRunDuration(Metrics.WithCustomRegistry(registry));
        Assert.DoesNotContain($"\n{gauge.Name} ", await ExportAsync(registry));

        gauge.Set(60);
        Assert.Contains($"\n{gauge.Name} 60", await ExportAsync(registry));
    }

    private static async Task<string> ExportAsync(CollectorRegistry registry)
    {
        using var stream = new MemoryStream();
        await registry.CollectAndExportAsTextAsync(stream);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static double Threshold() =>
        double.Parse(
            Regex.Match(RuleBlock(), @"type: gt\s+params: \[([0-9.]+)\]").Groups[1].Value,
            CultureInfo.InvariantCulture);

    private static string RuleBlock()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
        {
            dir = dir.Parent;
        }
        if (dir is null) throw new InvalidOperationException("Repository root (docker-compose.yml) not found.");

        var text = File.ReadAllText(Path.Combine(
            dir.FullName, "infra", "grafana", "provisioning", "alerting", "rules.yml")).ReplaceLineEndings("\n");
        var start = text.IndexOf("- uid: reconciliation-run-too-long\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "rules.yml has no reconciliation-run-too-long rule");
        var next = text.IndexOf("\n      - uid: ", start, StringComparison.Ordinal);
        return next < 0 ? text[start..] : text[start..next];
    }
}
