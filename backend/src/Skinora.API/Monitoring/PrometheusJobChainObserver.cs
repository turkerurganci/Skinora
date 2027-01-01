using Prometheus;
using Skinora.API.BackgroundJobs.Chains;

namespace Skinora.API.Monitoring;

/// <summary>
/// T223 (⚠ PARA) — the series behind <c>job-chain-stopped</c>,
/// <c>outbox-not-draining</c>, <c>job-scheduler-stalled</c> and (T226)
/// <c>recurring-job-closed</c>. The alarms go
/// Prometheus → Grafana → Telegram / e-mail; none of it passes through the outbox
/// or a Hangfire job, the two things they report on.
/// <para>
/// Times are published, not ages: if the keeper that writes them stops, the last
/// value keeps ageing and the alarm still fires. A backend that stops takes the
/// series with it; <c>backend-down</c> reports that.
/// </para>
/// </summary>
public sealed class PrometheusJobChainObserver : IJobChainObserver
{
    public static readonly Gauge LastRun = Metrics.CreateGauge(
        "skinora_backend_job_chain_last_run_timestamp_seconds",
        "Unix time a self-rescheduling job (label chain) last ran; process start until its first run",
        new GaugeConfiguration { LabelNames = ["chain"], SuppressInitialValue = true });

    public static readonly Counter Revived = Metrics.CreateCounter(
        "skinora_backend_job_chain_revived_total",
        "Times a stopped self-rescheduling job was given a new link",
        new CounterConfiguration { LabelNames = ["chain"] });

    public static readonly Counter Rescued = Metrics.CreateCounter(
        "skinora_backend_delayed_job_rescued_total",
        "Delayed Hangfire jobs queued by the keeper (reason=overdue: left unqueued; reason=failed: given up before their first run)",
        new CounterConfiguration { LabelNames = ["reason"] });

    public static readonly Gauge SchedulerStalled = Metrics.CreateGauge(
        "skinora_backend_job_scheduler_stalled",
        "1 while Hangfire's scheduler (label scheduler: delayed, recurring) leaves due jobs unqueued, 0 otherwise",
        new GaugeConfiguration { LabelNames = ["scheduler"], SuppressInitialValue = true });

    public static readonly Counter RecurringRescued = Metrics.CreateCounter(
        "skinora_backend_recurring_job_rescued_total",
        "Recurring Hangfire jobs queued by the keeper (reason=late: left unqueued; reason=closed: switched off after repeated errors)",
        new CounterConfiguration { LabelNames = ["reason"] });

    // A time, not a counter: it needs no series per job beforehand, and a job
    // that stays closed keeps the alarm up (see PrometheusAdminMoneyAlarmObserver).
    public static readonly Gauge RecurringClosed = Metrics.CreateGauge(
        "skinora_backend_recurring_job_closed_last_seconds",
        "Unix time the keeper last found this recurring job switched off by Hangfire",
        new GaugeConfiguration { LabelNames = ["recurring_job"] });

    public static readonly Gauge OldestPending = Metrics.CreateGauge(
        "skinora_backend_outbox_oldest_pending_timestamp_seconds",
        "Unix time the oldest PENDING outbox row was written; 0 = none waiting",
        new GaugeConfiguration { SuppressInitialValue = true });

    private readonly TimeProvider _clock;

    public PrometheusJobChainObserver(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        // Counters start at 0, so the first event is an increase Prometheus sees.
        foreach (var chain in JobChain.All) Revived.WithLabels(chain.Name);
        Rescued.WithLabels("overdue");
        Rescued.WithLabels("failed");
        RecurringRescued.WithLabels("late");
        RecurringRescued.WithLabels("closed");
    }

    public void ChainLastRun(string chain, DateTime at) => LastRun.WithLabels(chain).Set(Unix(at));

    public void ChainRevived(string chain) => Revived.WithLabels(chain).Inc();

    public void DelayedJobs(DelayedJobRescueResult result)
    {
        Rescued.WithLabels("overdue").Inc(result.Overdue);
        Rescued.WithLabels("failed").Inc(result.Failed);
        SchedulerStalled.WithLabels("delayed").Set(result.Overdue > 0 ? 1 : 0);
    }

    public void RecurringScheduler(bool stalled) =>
        SchedulerStalled.WithLabels("recurring").Set(stalled ? 1 : 0);

    public void RecurringJobs(RecurringJobRescueResult result)
    {
        RecurringRescued.WithLabels("late").Inc(result.Queued);
        RecurringRescued.WithLabels("closed").Inc(result.Reopened);
        foreach (var job in result.Closed) RecurringClosed.WithLabels(job).Set(Unix(_clock.GetUtcNow().UtcDateTime));
    }

    public void OutboxOldestPending(DateTime? writtenAt) => OldestPending.Set(writtenAt is { } at ? Unix(at) : 0);

    private static double Unix(DateTime at) =>
        new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToUnixTimeSeconds();
}
