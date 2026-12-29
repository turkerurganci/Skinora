using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.PaymentMonitoring;
using Skinora.Transactions.Application.Settlement;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.PostCancel;

/// <summary>
/// T178 — every minute, registers every cancelled deposit address that is still
/// inside its 30-day window with its network's service again: the post-cancel
/// twin of <see cref="EnsurePaymentMonitorJob"/>, at the same period.
/// </summary>
/// <remarks>
/// <para>
/// <b>Before.</b> A network service keeps its registrations in memory. The active
/// window was re-armed every minute, the post-cancel one only when the backend
/// started (<see cref="PostCancelMonitorRecoveryHook"/>): a service that
/// restarted alone stopped watching every cancelled address, and a late payment
/// went unseen until the nightly reconciliation or the next backend start.
/// </para>
/// <para>
/// <b>Cost.</b> For an address that is already registered this is two local HTTP
/// calls and no request to the chain provider: <c>post-cancel-start</c> is
/// idempotent per address in both services and keeps the cursor and the set of
/// reported transfers. Provider requests are only spent when the registration
/// really was lost (05 §3.3a, DEPLOY_RUNBOOK §J.3).
/// </para>
/// <para>
/// <b>Stop, then start.</b> The same pair as
/// <see cref="PostCancelMonitorStartDispatcher"/>, for the same reason: an address
/// must not stay in both registries, and this job can run between a cancel's
/// commit and the delivery of its event.
/// </para>
/// <para>
/// <b>End of the window.</b> The service ends it itself and reports
/// <c>STOPPED</c>. If it was down at that moment nobody reports; such an address
/// is not registered again but closed here, <see cref="CloseGrace"/> after the
/// end, so that it does not stay in the balance reconciliation forever. As in
/// <see cref="EnsurePaymentMonitorJob"/> the row is stamped only after the
/// service acknowledged the stop.
/// </para>
/// </remarks>
public sealed class EnsurePostCancelMonitorJob
{
    public const string RecurringJobId = "ensure-post-cancel-monitor";

    /// <summary>Name of the lock that keeps two runs apart, across instances.</summary>
    public const string ConcurrencyLockResource = "skinora:ensure-post-cancel-monitor";

    /// <summary>The re-arm period of the active window: a lost registration is back within a minute.</summary>
    public const string Cron = EnsurePaymentMonitorJob.Cron;

    /// <summary>How long after the window's end the service's own <c>STOPPED</c> report is waited for.</summary>
    public static readonly TimeSpan CloseGrace = TimeSpan.FromMinutes(10);

    private readonly AppDbContext _db;
    private readonly IBlockchainServiceRegistry _services;
    private readonly IStablecoinContractRegistry _contracts;
    private readonly TimeProvider _clock;
    private readonly ILogger<EnsurePostCancelMonitorJob> _logger;

    public EnsurePostCancelMonitorJob(
        AppDbContext db,
        IBlockchainServiceRegistry services,
        IStablecoinContractRegistry contracts,
        TimeProvider clock,
        ILogger<EnsurePostCancelMonitorJob> logger)
    {
        _db = db;
        _services = services;
        _contracts = contracts;
        _clock = clock;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var networks = _services.ConfiguredNetworks;
        // Newest cancel first: that is where a late payment is most likely.
        var addresses = await _db.Set<PaymentAddress>()
            .AsNoTracking()
            .Where(p => !p.IsDeleted
                && PostCancelWindow.States.Contains(p.MonitoringStatus)
                && networks.Contains(p.Network))
            .OrderByDescending(p => p.CreatedAt)
            .ThenBy(p => p.Id)
            .ToListAsync(cancellationToken);
        if (addresses.Count == 0) return;

        var now = _clock.GetUtcNow().UtcDateTime;
        int armed = 0, closed = 0, failed = 0;
        // A service that does not answer costs one timeout per run, not one per address.
        var breaker = new NetworkRunBreaker();
        foreach (var address in addresses)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (breaker.IsTripped(address.Network)) continue;

            if (PostCancelWindow.CancelledAt(address) is not { } cancelledAt
                || PostCancelWindow.EndsAt(address) is not { } endsAt)
            {
                failed++;
                _logger.LogWarning(
                    "EnsurePostCancelMonitorJob: PaymentAddress {Id} is {State} without MonitoringExpiresAt — not watched.",
                    address.Id, address.MonitoringStatus);
                continue;
            }

            BlockchainSidecarStatus status;
            if (now < endsAt)
            {
                status = await ArmAsync(address, cancelledAt, cancellationToken);
                if (status == BlockchainSidecarStatus.Success) armed++;
            }
            else if (now >= endsAt + CloseGrace)
            {
                status = await _services.Sidecar(address.Network)
                    .StopPostCancelMonitoringAsync(address.Address, cancellationToken);
                if (status == BlockchainSidecarStatus.Success
                    && await StampStoppedAsync(address, cancellationToken)) closed++;
            }
            else
            {
                continue;
            }

            if (status == BlockchainSidecarStatus.Success) continue;
            failed++;
            if (status == BlockchainSidecarStatus.Unavailable) breaker.Trip(address.Network);
            _logger.LogWarning(
                "EnsurePostCancelMonitorJob: PaymentAddress {Id} on {Network} could not be registered or closed (status={Status}) — retrying next run.",
                address.Id, address.Network, status);
        }

        _logger.Log(
            closed > 0 || failed > 0 ? LogLevel.Information : LogLevel.Debug,
            "EnsurePostCancelMonitorJob complete: addresses={Total} armed={Armed} closed={Closed} failed={Failed}",
            addresses.Count, armed, closed, failed);
    }

    private async Task<BlockchainSidecarStatus> ArmAsync(
        PaymentAddress address, DateTime cancelledAt, CancellationToken cancellationToken)
    {
        var sidecar = _services.Sidecar(address.Network);
        var stopped = await sidecar.StopMonitoringAsync(address.Address, cancellationToken);
        if (stopped == BlockchainSidecarStatus.Unavailable) return stopped;

        var contract = _contracts.ResolveContractAddress(address.Network, address.ExpectedToken);
        return await sidecar.StartPostCancelMonitoringAsync(
            PostCancelWindow.StartRequest(address, cancelledAt, contract), cancellationToken);
    }

    /// <summary>False when the row moved on since it was read (the service's own report arrived).</summary>
    private async Task<bool> StampStoppedAsync(PaymentAddress snapshot, CancellationToken cancellationToken)
    {
        var row = await _db.Set<PaymentAddress>()
            .FirstOrDefaultAsync(
                p => p.Id == snapshot.Id && p.MonitoringStatus == snapshot.MonitoringStatus, cancellationToken);
        if (row is null) return false;

        row.MonitoringStatus = MonitoringStatus.STOPPED;
        row.MonitoringExpiresAt = null;
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.ChangeTracker.Clear();
            return false;
        }

        _logger.LogInformation(
            "EnsurePostCancelMonitorJob: post-cancel window of PaymentAddress {Id} is over — stamped STOPPED.",
            row.Id);
        return true;
    }

    // A run that finds the previous one still going ends at once; the next tick
    // is the retry.
    [SkipWhenRunning(ConcurrencyLockResource)]
    [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
    public void Execute() => ExecuteAsync().GetAwaiter().GetResult();
}
