using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.PostCancel;

/// <summary>
/// Startup hook that re-registers every active post-cancel monitor with the
/// blockchain sidecar (T75 — 08 §3.4). Source of truth is
/// <c>PaymentAddress.MonitoringStatus IN (POST_CANCEL_24H, POST_CANCEL_7D,
/// POST_CANCEL_30D)</c>; sidecar memory is replayed from there.
/// </summary>
/// <remarks>
/// <para>
/// Runs once on host start, before the first tick of the recurring jobs. The hook
/// tolerates sidecar unavailability — each address failure logs at Warning and
/// continues; <see cref="EnsurePostCancelMonitorJob"/> repeats the registration
/// every minute (T178) and also closes the windows that ended while nobody was
/// watching, which this hook leaves alone.
/// </para>
/// <para>
/// <c>cancelledAt</c> is reconstructed from the row
/// (<see cref="PostCancelWindow"/>) so the sidecar's window math matches the
/// original anchor (<c>CancelledAt</c>), even when this runs days later.
/// <c>initialState</c> is the persisted status — the sidecar honours it verbatim
/// instead of recomputing.
/// </para>
/// </remarks>
public sealed class PostCancelMonitorRecoveryHook : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PostCancelMonitorRecoveryHook> _logger;
    private readonly TimeProvider? _clock;

    /// <param name="scopeFactory">Scope factory.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="clock">Given by the host; without it no window is taken as ended.</param>
    public PostCancelMonitorRecoveryHook(
        IServiceScopeFactory scopeFactory,
        ILogger<PostCancelMonitorRecoveryHook> logger,
        TimeProvider? clock = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _clock = clock;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RecoverAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // Same posture as RefreshTokenCleanupJobRegistrar: never block
            // host start. The per-minute job registers the addresses instead.
            _logger.LogError(ex,
                "PostCancelMonitorRecoveryHook failed to replay sidecar registrations.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    internal async Task RecoverAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var services = scope.ServiceProvider.GetRequiredService<IBlockchainServiceRegistry>();
        var contracts = scope.ServiceProvider.GetRequiredService<IStablecoinContractRegistry>();

        var addresses = await db.Set<PaymentAddress>()
            .AsNoTracking()
            .Where(p => !p.IsDeleted && PostCancelWindow.States.Contains(p.MonitoringStatus))
            .ToListAsync(cancellationToken);

        if (addresses.Count == 0)
        {
            _logger.LogInformation(
                "PostCancelMonitorRecoveryHook: nothing to recover (no active post-cancel monitors).");
            return;
        }

        var now = _clock?.GetUtcNow().UtcDateTime;
        int recovered = 0, skipped = 0, failed = 0;
        foreach (var address in addresses)
        {
            if (PostCancelWindow.CancelledAt(address) is not { } cancelledAt)
            {
                _logger.LogWarning(
                    "PostCancelMonitorRecoveryHook: PaymentAddress {Id} has POST_CANCEL_* state without MonitoringExpiresAt — skipping.",
                    address.Id);
                skipped++;
                continue;
            }

            if (now >= PostCancelWindow.EndsAt(address))
            {
                skipped++;
                continue;
            }

            // T148 — replay on the address's own network's service, with that
            // network's token contract (05 §3.3a).
            var contract = contracts.ResolveContractAddress(address.Network, address.ExpectedToken);
            var status = await services.Sidecar(address.Network).StartPostCancelMonitoringAsync(
                PostCancelWindow.StartRequest(address, cancelledAt, contract), cancellationToken);

            switch (status)
            {
                case BlockchainSidecarStatus.Success:
                    recovered++;
                    break;
                case BlockchainSidecarStatus.InvalidRequest:
                    _logger.LogWarning(
                        "PostCancelMonitorRecoveryHook: sidecar rejected PaymentAddress {Id} as InvalidRequest — skipping.",
                        address.Id);
                    failed++;
                    break;
                default:
                    _logger.LogWarning(
                        "PostCancelMonitorRecoveryHook: sidecar unavailable for PaymentAddress {Id} (status={Status}) — EnsurePostCancelMonitorJob retries within a minute.",
                        address.Id, status);
                    failed++;
                    break;
            }
        }

        _logger.LogInformation(
            "PostCancelMonitorRecoveryHook complete: total={Total} recovered={Recovered} skipped={Skipped} failed={Failed}",
            addresses.Count, recovered, skipped, failed);
    }
}
