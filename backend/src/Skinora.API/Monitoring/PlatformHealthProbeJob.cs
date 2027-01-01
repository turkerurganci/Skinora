using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Skinora.Platform.Application.Audit;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Timeouts;

namespace Skinora.API.Monitoring;

/// <summary>
/// Default <see cref="IPlatformHealthProbeJob"/> — probes each sidecar's
/// <c>/health</c> endpoint and, on an outage / recovery transition, writes a
/// <c>PLATFORM_OUTAGE_DETECTED</c> audit row and publishes a
/// <see cref="PlatformOutageAlertEvent"/> so the WP8 admin-broadcast consumer
/// alerts every admin (05 §4.4, 02 §3.3).
/// </summary>
/// <remarks>
/// <para>
/// Alerts <b>and</b> freezes (backlog WP1, owner decision 2026-08-24 —
/// supersedes the WP16 alert-only decision). 02 §3.3 promises that active
/// timeouts stop during a Steam outage or a blockchain degradation and that
/// detection is automatic; leaving the freeze to a human meant users were
/// charged a timeout for the platform's own outage whenever no admin was
/// awake. On the degraded edge the probe now calls
/// <see cref="ITimeoutFreezeService.FreezeManyAsync"/> for the component's
/// reason. Edge-detection lives in <see cref="PlatformHealthMonitorState"/> so a
/// sustained outage alerts (and freezes) once, not every poll, and the
/// <c>HealthProbe:FailureThreshold</c> consecutive-failure debounce already
/// keeps a single flaky probe from tripping it. The admin's manual
/// maintenance freeze (WP7) is unaffected and still available.
/// </para>
/// <para>
/// <b>Release is level-based (T225, ⚠ PARA).</b> Every probe hands the frozen
/// rows to <see cref="FrozenTimeoutReconciler"/>, which releases those whose
/// reason neither an outage nor the admin's open maintenance keeps — so a
/// restart, a failed release or a maintenance type change cannot leave a clock
/// stopped. A failed freeze is repeated while the outage lasts.
/// </para>
/// <para>
/// <b>Per network (T148 — 05 §3.3a "Sağlık ve dondurma", 11 §6.2 FK8-6).</b>
/// Every network's blockchain service is its own component
/// (<see cref="PlatformComponents.BlockchainTron"/>,
/// <see cref="PlatformComponents.BlockchainEthereum"/>). A degraded network
/// freezes the payment timeouts of ITS transactions only, and its recovery
/// resumes only those; the other network keeps running. A network without a
/// configured service is not probed (the client answers <c>null</c>), so its
/// absence is never mistaken for an outage.
/// </para>
/// <para>
/// The job owns its own unit of work (a standalone recurring job, not part of a
/// larger transaction), so it stages the audit + outbox rows and calls
/// <c>SaveChangesAsync</c> itself — mirroring <c>HeartbeatJob</c> / the
/// outbox-producing background jobs.
/// </para>
/// </remarks>
public sealed class PlatformHealthProbeJob : IPlatformHealthProbeJob
{
    private readonly ISidecarHealthClient _healthClient;
    private readonly PlatformHealthMonitorState _state;
    private readonly IOutboxService _outbox;
    private readonly IAuditLogger _auditLogger;
    private readonly ITimeoutFreezeService _freeze;
    private readonly FrozenTimeoutReconciler _reconciler;
    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;
    private readonly HealthProbeOptions _options;
    private readonly ILogger<PlatformHealthProbeJob> _logger;

    public PlatformHealthProbeJob(
        ISidecarHealthClient healthClient,
        PlatformHealthMonitorState state,
        IOutboxService outbox,
        IAuditLogger auditLogger,
        ITimeoutFreezeService freeze,
        AppDbContext db,
        TimeProvider clock,
        IOptions<HealthProbeOptions> options,
        ILogger<PlatformHealthProbeJob> logger)
    {
        _healthClient = healthClient;
        _state = state;
        _outbox = outbox;
        _auditLogger = auditLogger;
        _freeze = freeze;
        _db = db;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
        // Built here on purpose: it shares this run's context and has no other user.
        _reconciler = new FrozenTimeoutReconciler(db, freeze, auditLogger, state, logger);
    }

    public async Task ProbeAsync()
    {
        var transitions = new List<(string Component, HealthTransition Transition)>();
        var affected = new Dictionary<string, int?>(StringComparer.Ordinal);
        var probed = new List<(string Component, bool Healthy)>();

        foreach (var component in PlatformComponents.All)
        {
            var healthy = await _healthClient.IsHealthyAsync(component, CancellationToken.None);
            if (healthy is null) continue; // not configured → not monitored

            var transition = _state.Record(
                component, healthy.Value, _options.FailureThreshold, _clock.GetUtcNow().UtcDateTime);
            probed.Add((component, healthy.Value));
            if (transition != HealthTransition.None) transitions.Add((component, transition));

            if (transition == HealthTransition.Degraded)
            {
                affected[component] = await TryFreezeAsync(component);
            }
            else if (_state.IsFreezePending(component))
            {
                // T225 — the freeze of this outage failed earlier.
                await TryFreezeAsync(component);
            }
        }

        // WP1 (T50) / T225 — every freeze and release runs BEFORE the first alert
        // row is staged. They own their SaveChanges on this same scoped
        // AppDbContext; running them first keeps those commits out of the alert
        // unit of work, so the revert path below still governs exactly the rows
        // it staged. Both directions are idempotent — freeze skips rows already
        // frozen and release matches on the reason — so a revert + re-detect on
        // the next tick cannot double-apply.
        var released = await _reconciler.RunAsync(
            healthy: probed.Where(p => p.Healthy).Select(p => p.Component).ToHashSet(StringComparer.Ordinal),
            recovered: transitions.Where(t => t.Transition == HealthTransition.Recovered)
                .Select(t => t.Component).ToHashSet(StringComparer.Ordinal));
        foreach (var (component, count) in released) affected[component] = count;

        foreach (var (component, transition) in transitions)
        {
            var status = transition == HealthTransition.Degraded ? "DEGRADED" : "RECOVERED";
            var consecutiveFailures = _state.ConsecutiveFailures(component);
            var now = _clock.GetUtcNow().UtcDateTime;
            var timeoutsAffected = affected[component];

            // Audit row (SECURITY_EVENT) — durable record of the transition,
            // pairs 1:1 with the admin notification raised by the event below.
            await _auditLogger.LogAsync(
                new AuditLogEntry(
                    UserId: null,
                    ActorId: SeedConstants.SystemUserId,
                    ActorType: ActorType.SYSTEM,
                    Action: AuditAction.PLATFORM_OUTAGE_DETECTED,
                    EntityType: "PlatformHealth",
                    EntityId: component,
                    OldValue: null,
                    NewValue: JsonSerializer.Serialize(new
                    {
                        component,
                        status,
                        consecutiveFailures,
                        // WP1 (T50) — how many transactions the automatic
                        // freeze/release touched. null = the bulk call failed;
                        // the alert still stands and the next probe tries the
                        // call again (T225).
                        timeoutsAffected,
                    }),
                    IpAddress: null),
                CancellationToken.None);

            // Admin alert (WP8 admin-broadcast pattern) via the outbox.
            await _outbox.PublishAsync(
                new PlatformOutageAlertEvent(
                    EventId: Guid.NewGuid(),
                    Component: component,
                    Status: status,
                    ConsecutiveFailures: consecutiveFailures,
                    OccurredAt: now),
                CancellationToken.None);

            _logger.LogWarning(
                "Platform health transition — component={Component} status={Status} "
                + "consecutiveFailures={Failures} timeoutsAffected={Affected}.",
                component, status, consecutiveFailures, timeoutsAffected);
        }

        try
        {
            if (transitions.Count > 0)
            {
                await _db.SaveChangesAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            // The durable alert write failed (deadlock / connection drop / timeout)
            // → EF discarded the staged audit + outbox rows, but the in-memory
            // edge was already consumed. Roll the singleton back so the next probe
            // re-detects the same transition; otherwise the alert is lost for the
            // whole outage (the state would report "already alerted" forever).
            // Swallowed — the recurring job re-runs every ProbeCron tick.
            foreach (var (component, transition) in transitions)
                _state.Revert(component, transition);

            _logger.LogError(
                ex,
                "Platform health probe could not persist {Count} outage transition(s) — "
                + "reverted in-memory state for re-detection on the next run.",
                transitions.Count);
        }
        finally
        {
            // T170 — published after a possible revert, so the outage gauge
            // follows the state the freeze and the network gate read.
            foreach (var (component, healthy) in probed)
            {
                PlatformHealthMetrics.Publish(component, healthy, _state.IsInOutage(component));
            }
        }
    }

    /// <summary>
    /// WP1 (T50) — applies the bulk timeout freeze 02 §3.3 requires for the
    /// component's outage. Returns the number of transactions touched, or
    /// <c>null</c> when the bulk call failed.
    /// </summary>
    /// <remarks>
    /// A failure is logged and swallowed on purpose: the alert must still reach
    /// the admins. T225 — it is also remembered, and the freeze is repeated on
    /// every probe of this outage until it succeeds.
    /// </remarks>
    private async Task<int?> TryFreezeAsync(string component)
    {
        try
        {
            // T148 — a network outage freezes only that network's transactions.
            var frozen = PlatformComponents.TryGetNetwork(component, out var network)
                ? await _freeze.FreezeManyAsync(
                    TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION, network, CancellationToken.None)
                : await _freeze.FreezeManyAsync(TimeoutFreezeReason.STEAM_OUTAGE, CancellationToken.None);
            _state.SetFreezePending(component, pending: false);
            return frozen;
        }
        catch (Exception ex)
        {
            _state.SetFreezePending(component, pending: true);
            // What the failed attempt left on the tracker must not reach the
            // alert's SaveChanges.
            _db.ChangeTracker.Clear();
            _logger.LogError(
                ex,
                "Automatic timeout freeze failed for component={Component} — the outage alert still fires "
                + "and the next probe tries the freeze again.",
                component);
            return null;
        }
    }
}
