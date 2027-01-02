using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Prometheus;
using Skinora.API.Monitoring;
using Skinora.API.Services.Reconciliation;
using Skinora.Platform.Application.Wallets;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;

namespace Skinora.API.Tests.Unit.Monitoring;

/// <summary>
/// T229 tur 1 bulgu 2 (⚠ PARA görünürlüğü) — a daily ledger round that never runs
/// (its lock left in a dead session: every turn skipped) reported nothing at all.
/// <c>reconciliation-overdue</c> reads the age of the last success against the schedule.
/// </summary>
[Trait("Category", "Unit")]
[Collection(MoneyGauges.Name)]
public sealed class ReconciliationOverdueTests
{
    private static readonly DateTimeOffset DailyTurn = new(2027, 1, 2, 3, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(DailyTurn);

    [Theory]
    [InlineData(ReconciliationJob.DefaultCron, 24)]
    [InlineData("0 */6 * * *", 6)]
    [InlineData("0 3 * * 1-5", 72)] // Friday to Monday
    [InlineData("0 0 3 * * *", 24)] // with seconds, as Hangfire reads it
    [InlineData("0 0 31 2 *", 24)] // never comes: held to the daily schedule
    public void The_Gap_Is_The_Longest_Time_The_Schedule_Leaves_Between_Two_Rounds(string cron, int hours) =>
        Assert.Equal(TimeSpan.FromHours(hours), ReconciliationJobRegistrar.LongestGap(cron, DailyTurn.UtcDateTime));

    /// <summary>A 0 would read every result restored at start as overdue.</summary>
    [Fact]
    public void Until_The_Schedule_Is_Read_The_Gap_Is_The_Default_Ones() =>
        Assert.Equal(86_400, PrometheusReconciliationRunObserver.CreateScheduleGap(
            Metrics.WithCustomRegistry(Metrics.NewCustomRegistry())).Value);

    /// <summary>T229 tur 2 bulgu 6 — the gap the alarm reads follows the schedule: at start and when an admin changes it.</summary>
    [Fact]
    public async Task The_Registrar_Publishes_The_Gap_Of_The_Schedule_It_Registers()
    {
        using var database = new SqliteConnection("DataSource=:memory:");
        database.Open();
        await using var services = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseSqlite(database))
            .AddSingleton(Mock.Of<IBackgroundJobScheduler>())
            .BuildServiceProvider();
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.EnsureCreated();
            var setting = await db.Set<SystemSetting>().SingleAsync(s => s.Key == ReconciliationJobRegistrar.ScheduleCronKey);
            setting.Value = "0 */6 * * *";
            setting.IsConfigured = true;
            await db.SaveChangesAsync();
        }
        var gap = PrometheusReconciliationRunObserver.ScheduleGap;
        var registrar = new ReconciliationJobRegistrar(
            services.GetRequiredService<IServiceScopeFactory>(), NullLogger<ReconciliationJobRegistrar>.Instance);

        gap.Set(0);
        await registrar.StartAsync(default);
        Assert.Equal(TimeSpan.FromHours(6).TotalSeconds, gap.Value);

        registrar.Reconfigure("0 */12 * * *");
        Assert.Equal(TimeSpan.FromHours(12).TotalSeconds, gap.Value);
    }

    [Fact]
    public void A_Late_But_Running_Schedule_Is_Quiet_And_A_Missed_Turn_Fires()
    {
        PrometheusReconciliationRunObserver.ScheduleGap.Set(
            ReconciliationJobRegistrar.LongestGap(ReconciliationJob.DefaultCron, DailyTurn.UtcDateTime).TotalSeconds);
        var observer = new PrometheusReconciliationRunObserver(_clock);
        observer.Report(BlockchainNetwork.TRON, succeeded: true);

        // The next day's round waits eleven minutes for a service and then takes its longest hour.
        _clock.Advance(new TimeSpan(1, 1, 11, 0));
        Assert.False(Fires(BlockchainNetwork.TRON));

        _clock.Advance(TimeSpan.FromMinutes(49));
        Assert.False(Fires(BlockchainNetwork.TRON));
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(Fires(BlockchainNetwork.TRON)); // 26 hours: no round came

        observer.Report(BlockchainNetwork.TRON, succeeded: false);
        Assert.True(Fires(BlockchainNetwork.TRON)); // a failed round checked nothing
        observer.Report(BlockchainNetwork.TRON, succeeded: true);
        Assert.False(Fires(BlockchainNetwork.TRON));
    }

    /// <summary>No success yet and a network that is closed have no series; the rule's own value is a quiet 0.</summary>
    [Fact]
    public void A_New_Installation_And_A_Closed_Network_Publish_No_Last_Success()
    {
        var store = new StoredResults(new Dictionary<string, string>
        {
            ["ETHEREUM:ranAt"] = "2026-11-01T03:00:00.0000000Z",
            ["ETHEREUM:succeeded"] = "True",
            ["ETHEREUM:successAt"] = "2026-11-01T03:00:00.0000000Z",
        });
        var series = PrometheusReconciliationRunObserver.LastSuccess;
        foreach (var labels in series.GetAllLabelValues().ToList()) series.RemoveLabelled(labels);

        new PrometheusReconciliationRunObserver(_clock, new StoredResults([])).RestoreLastResult(Open);
        Assert.Empty(series.GetAllLabelValues());
        new PrometheusReconciliationRunObserver(_clock, store).RestoreLastResult(
            network => network == BlockchainNetwork.ETHEREUM ? null : Open(network));
        Assert.Empty(series.GetAllLabelValues());

        new PrometheusReconciliationRunObserver(_clock, store).RestoreLastResult(Open);
        Assert.Equal(["ETHEREUM"], Assert.Single(series.GetAllLabelValues()));
        series.RemoveLabelled("ETHEREUM");

        static PlatformWalletAddresses? Open(BlockchainNetwork network) => new(network, "hot", "cold");
    }

    [Fact]
    public void The_Rule_Compares_The_Published_Age_With_The_Published_Gap()
    {
        Assert.Contains(
            $"expr: (time() - max by (network) (last_over_time({PrometheusReconciliationRunObserver.LastSuccess.Name}[10m]))"
            + $" - on() group_left() max(last_over_time({PrometheusReconciliationRunObserver.ScheduleGap.Name}[10m]))) or vector(0)",
            RuleBlock());
        Assert.Equal(7200, Threshold());
        // Tur 2 bulgu 5: a backend that was closed through the turn runs the round as it opens.
        Assert.Contains("\n        for: 15m\n", RuleBlock());
        Assert.Matches(@"severity: warning\s+category: money", RuleBlock());
        Assert.Contains("DEPLOY_RUNBOOK §R.3", RuleBlock());
    }

    /// <summary>The rule's expression, computed by hand over the two published gauges.</summary>
    private bool Fires(BlockchainNetwork network) =>
        _clock.GetUtcNow().ToUnixTimeSeconds()
            - PrometheusReconciliationRunObserver.LastSuccess.WithLabels(network.ToString()).Value
            - PrometheusReconciliationRunObserver.ScheduleGap.Value > Threshold();

    private static double Threshold() =>
        double.Parse(Regex.Match(RuleBlock(), @"type: gt\s+params: \[([0-9.]+)\]").Groups[1].Value, CultureInfo.InvariantCulture);

    private static string RuleBlock()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml"))) dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("Repository root (docker-compose.yml) not found.");

        var text = File.ReadAllText(Path.Combine(
            dir.FullName, "infra", "grafana", "provisioning", "alerting", "rules.yml")).ReplaceLineEndings("\n");
        var start = text.IndexOf("- uid: reconciliation-overdue\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "rules.yml has no reconciliation-overdue rule");
        var next = text.IndexOf("\n      - uid: ", start, StringComparison.Ordinal);
        return next < 0 ? text[start..] : text[start..next];
    }

    private sealed class StoredResults(Dictionary<string, string> fields) : ILastResultStore
    {
        public void Save(string check, IReadOnlyDictionary<string, string> saved) { }

        public IReadOnlyDictionary<string, string> Load(string check) => fields;
    }
}
