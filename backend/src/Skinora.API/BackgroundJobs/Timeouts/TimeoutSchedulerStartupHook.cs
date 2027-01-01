using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prometheus;
using Skinora.Platform.Application.Heartbeat;
using Skinora.Shared.BackgroundJobs;
using Skinora.Transactions.Application.Timeouts;

namespace Skinora.API.BackgroundJobs.Timeouts;

/// <summary>
/// Primes the T47 timeout scheduling chains at application startup
/// (05 §4.4 + 09 §13.4):
/// (1) runs <see cref="IRestartRecoveryService"/>,
/// (2) primes the heartbeat self-rescheduling chain,
/// (3) primes the deadline-scanner self-rescheduling chain.
/// Mirrors <c>OutboxStartupHook</c> so failures during scheduler bring-up are
/// logged but do not block the API host from starting.
/// </summary>
/// <remarks>
/// T226 (⚠ PARA) — a recovery pass that fails is repeated until it succeeds. The
/// host starts meanwhile and every job runs, but the <see cref="RestartRecoveryGate"/>
/// keeps deadlines from expiring and the heartbeat from moving. The
/// <c>restart-recovery-pending</c> alarm reads <see cref="Pending"/>.
/// </remarks>
public sealed class TimeoutSchedulerStartupHook : BackgroundService
{
    public static readonly Gauge Pending = Metrics.CreateGauge(
        "skinora_backend_restart_recovery_pending",
        "1 while the restart-recovery pass (deadlines += downtime) has not succeeded, 0 otherwise");

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly RestartRecoveryGate _gate;
    private readonly TimeSpan _retryDelay;
    private readonly ILogger<TimeoutSchedulerStartupHook> _logger;

    public TimeoutSchedulerStartupHook(
        IServiceScopeFactory scopeFactory,
        RestartRecoveryGate gate,
        IOptions<TimeoutSchedulingOptions> options,
        ILogger<TimeoutSchedulerStartupHook> logger)
    {
        _scopeFactory = scopeFactory;
        _gate = gate;
        _retryDelay = TimeSpan.FromSeconds(options.Value.RecoveryRetrySeconds);
        _logger = logger;
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // Step 1 — restart recovery (outage-window deadline extension).
        SetPending(true);
        await TryRecoverAsync(cancellationToken);

        try
        {
            using var scope = _scopeFactory.CreateScope();

            // Step 2 — heartbeat self-rescheduling chain.
            var scheduler = scope.ServiceProvider.GetRequiredService<IBackgroundJobScheduler>();
            var heartbeatJobId = scheduler.Enqueue<IHeartbeatJob>(j => j.TickAsync());
            _logger.LogInformation("Heartbeat chain primed (Hangfire job {JobId}).", heartbeatJobId);

            // Step 3 — deadline scanner self-rescheduling chain.
            var scannerJobId = scheduler.Enqueue<IDeadlineScannerJob>(j => j.ScanAndRescheduleAsync());
            _logger.LogInformation("Deadline scanner chain primed (Hangfire job {JobId}).", scannerJobId);
        }
        catch (Exception ex)
        {
            // Do not block startup — the job chain keeper primes the two chains later (T223).
            _logger.LogError(ex, "Timeout scheduler startup priming failed.");
        }

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (_gate.IsPending)
        {
            await Task.Delay(_retryDelay, stoppingToken);
            await TryRecoverAsync(stoppingToken);
        }
    }

    private async Task TryRecoverAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var recovery = scope.ServiceProvider.GetRequiredService<IRestartRecoveryService>();
            var result = await recovery.RunAsync(cancellationToken);
            SetPending(false);
            if (result.ExtensionApplied)
            {
                _logger.LogInformation(
                    "Restart recovery applied: outage={OutageSeconds}s, extended={Extended}, paymentRescheduled={Resched}.",
                    (long)result.OutageWindow.TotalSeconds,
                    result.ExtendedTransactionCount,
                    result.RescheduledPaymentJobCount);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Restart recovery failed; no deadline expires until it succeeds. Next attempt in {RetryDelay}.",
                _retryDelay);
        }
    }

    private void SetPending(bool pending)
    {
        _gate.IsPending = pending;
        Pending.Set(pending ? 1 : 0);
    }
}
