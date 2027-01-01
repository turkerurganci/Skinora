using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Skinora.API.Services;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Monitoring;

/// <summary>
/// T225 / T230 (⚠ PARA) — keeps the frozen timeouts equal to what the live
/// sources say (02 §3.3, 05 §4.4): releases what no source keeps any more and
/// freezes what a live source covers. Run by <see cref="PlatformHealthProbeJob"/>
/// on each probe; the admin's maintenance close and the end of an emergency hold
/// ask the same class.
/// </summary>
/// <remarks>
/// <para>
/// <b>Level, not edge.</b> The probe used to release only on the degraded →
/// healthy transition, which lives in memory and is consumed once. A backend
/// restart during the outage, a failed release, or an admin switching the
/// maintenance type left the rows frozen for good: a frozen transaction never
/// times out, so money could stay inside. The rows themselves say what is
/// frozen and why; this compares them with the sources on every probe.
/// </para>
/// <para>
/// <b>Two sources keep a reason alive:</b> an outage the probe sees, and the
/// admin's open maintenance (<c>platform.maintenance.active</c> + <c>type</c>).
/// A component must have answered healthy on THIS probe — not configured, not
/// probed yet and failing below the threshold all keep the rows frozen.
/// <c>MAINTENANCE</c> has no component; the admin setting is its only source.
/// <c>EMERGENCY_HOLD</c> is never read here.
/// </para>
/// <para>
/// <b>Hand-over.</b> A row whose reason ended while another live source covers
/// its state (Steam recovered inside a platform maintenance) is not released:
/// it takes that source's reason and keeps its original remainder.
/// </para>
/// <para>
/// <b>Late arrivals (T230).</b> The bulk freeze runs once, when the source
/// starts. A transaction that enters a covered phase afterwards is frozen by the
/// next probe with what is left then: at most one probe interval is lost, and a
/// row that timed out before the probe stays cancelled. The same step repeats a
/// freeze that failed.
/// </para>
/// <para>
/// <b>Concurrency.</b> Release, hand-over and audit row commit together; the
/// transactions' <c>RowVersion</c> lets one of two overlapping runs win and the
/// other roll back. Any failure is logged and the next probe tries again.
/// </para>
/// </remarks>
public sealed class FrozenTimeoutReconciler : ITimeoutFreezeSourceReader
{
    /// <summary><c>AuditLog.EntityType</c> of a release recorded here (06 §2.19).</summary>
    public const string AuditEntityType = "TimeoutFreeze";

    /// <summary>A value the setting never holds; see <see cref="ReadMaintenanceAfterOpenWritesAsync"/>.</summary>
    private const string ImpossibleValue = "lock-only";

    private static readonly FreezeSource[] Sources =
    [
        new(TimeoutFreezeReason.MAINTENANCE, Network: null, Component: null),
        .. PlatformComponents.All.Select(FreezeSource.ForComponent),
    ];

    private readonly AppDbContext _db;
    private readonly ITimeoutFreezeService _freeze;
    private readonly IAuditLogger _auditLogger;
    private readonly PlatformHealthMonitorState _state;
    private readonly ILogger _logger;
    private readonly RestartRecoveryGate? _recovery;
    private readonly Func<string, bool> _isProbed;

    /// <param name="isProbed">
    /// Whether the health probe will give an answer about the component: it has an
    /// address and the probe runs. Without it no component is waited for.
    /// </param>
    public FrozenTimeoutReconciler(
        AppDbContext db,
        ITimeoutFreezeService freeze,
        IAuditLogger auditLogger,
        PlatformHealthMonitorState state,
        ILogger logger,
        RestartRecoveryGate? recovery = null,
        Func<string, bool>? isProbed = null)
    {
        _recovery = recovery;
        _isProbed = isProbed ?? (_ => false);
        _db = db;
        _freeze = freeze;
        _auditLogger = auditLogger;
        _state = state;
        _logger = logger;
    }

    /// <summary>
    /// Releases what no source keeps frozen, then freezes what a live source
    /// covers. Must run with no staged changes on the context: a failed step
    /// clears the change tracker.
    /// </summary>
    /// <param name="healthy">Components that answered healthy on this probe.</param>
    /// <param name="recovered">
    /// Components whose outage ended on this probe. Their count goes into the
    /// caller's <c>PLATFORM_OUTAGE_DETECTED</c> row, so no second audit row is
    /// written for them.
    /// </param>
    /// <param name="degraded">
    /// Components whose outage started on this probe. The caller has just run
    /// their bulk freeze; a failed one is repeated on the next probe.
    /// </param>
    /// <returns>
    /// Released transactions per recovered component; <c>null</c> = the release
    /// failed and will be retried.
    /// </returns>
    public async Task<IReadOnlyDictionary<string, int?>> RunAsync(
        IReadOnlySet<string> healthy, IReadOnlySet<string> recovered, IReadOnlySet<string> degraded)
    {
        var releasedByComponent = recovered.ToDictionary(c => c, _ => (int?)null, StringComparer.Ordinal);
        // T226 (⚠ PARA) — a row released now would get the last outage added on top of
        // its stored remainder. It stays frozen; the probe after the recovery decides.
        if (_recovery?.IsPending == true) return releasedByComponent;
        try
        {
            var (maintenance, frozen) = await ReadMaintenanceAndFrozenAsync();

            var ended = Sources
                .Where(s => IsOutageOver(s, healthy)
                            && (IsRecovered(s, recovered)
                                || frozen.Any(f => f.Reason == s.Reason && s.IsOnNetwork(f.Network))))
                .ToList();

            var releasedTotal = 0;
            foreach (var source in ended)
            {
                var isRecovery = IsRecovered(source, recovered);
                var released = source.Reason == maintenance
                    ? 0
                    : await TryReleaseAsync(source, maintenance, writeAudit: !isRecovery);
                if (isRecovery) releasedByComponent[source.Component!] = released;
                releasedTotal += released ?? 0;
            }

            // An admin may open a maintenance after the setting was read and
            // before the release commits; its bulk freeze then skips the rows as
            // already frozen. Read again after the commit, and waiting for a
            // write still open, the setting shows every such case; a maintenance
            // opened later freezes the released rows itself.
            if (releasedTotal > 0) maintenance = await ReadMaintenanceAfterOpenWritesAsync();

            await FreezeRunningAsync(LiveSources(maintenance, IsInOutage)
                .Where(s => s.Component is null || !degraded.Contains(s.Component))
                .ToList());
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogError(
                ex, "Frozen timeouts could not be compared with their sources — the next probe tries again.");
        }

        return releasedByComponent;
    }

    /// <summary>
    /// T230 (⚠ PARA) — the admin closed the maintenance that froze with
    /// <paramref name="reason"/>. Rows a detected outage still covers stay frozen
    /// (handed to that outage when it has another reason), the rest are released.
    /// T226 — a component whose last probe failed, or that has not been probed since
    /// the start, counts as an outage here (<see cref="MayBeDown"/>). Runs inside the caller's database transaction, after the setting was
    /// written; a failure is the caller's to roll back.
    /// </summary>
    /// <returns>The number of released transactions.</returns>
    public async Task<int> ReleaseClosedMaintenanceAsync(
        TimeoutFreezeReason reason, CancellationToken cancellationToken)
    {
        var releasedTotal = 0;
        foreach (var source in Sources.Where(s => s.Reason == reason && !MayBeDown(s)))
        {
            var (released, handedOver) = await ReleaseAsync(source, Sources.Where(MayBeDown), cancellationToken);
            releasedTotal += released;
            if (handedOver > 0)
            {
                _logger.LogWarning(
                    "Maintenance closed during an outage — {HandedOver} timeout(s) of {Source} stay frozen.",
                    handedOver, source.Key);
            }
        }

        return releasedTotal;
    }

    /// <inheritdoc/>
    public async Task<TimeoutFreezeReason?> FindLiveReasonAsync(
        Transaction transaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var maintenance = await ReadMaintenanceReasonAsync(cancellationToken);
        return LiveSources(maintenance, MayBeDown)
            .FirstOrDefault(s => s.Freezes(transaction.Status, transaction.Network))?.Reason;
    }

    private bool IsInOutage(FreezeSource source) =>
        source.Component is not null && _state.IsInOutage(source.Component);

    /// <summary>
    /// T226 — a detected outage, a last probe that failed, or a first probe that is
    /// still to come. For the admin's steps (maintenance close, end of a hold), which
    /// ask between two probes: after a backend restart in the middle of an outage the
    /// threshold is not reached yet, and a clock started there would run until it is.
    /// The next probe decides. A component nobody will probe is not waited for.
    /// The probe itself freezes running clocks only at the threshold.
    /// </summary>
    private bool MayBeDown(FreezeSource source) =>
        source.Component is { } component
        && (_state.IsInOutage(component)
            || !(_state.LastProbeHealthy(component) ?? !_isProbed(component)));

    /// <summary>What keeps clocks stopped now: the admin's maintenance and every component that is down.</summary>
    private static List<FreezeSource> LiveSources(TimeoutFreezeReason? maintenance, Func<FreezeSource, bool> isDown)
    {
        var live = Sources.Where(isDown).ToList();
        if (maintenance is { } reason) live.Insert(0, new FreezeSource(reason, Network: null, Component: null));
        return live;
    }

    /// <summary>
    /// T230 — freezes the running rows a live source covers. Costs one query per
    /// probe while a source is live and writes only when there is such a row.
    /// </summary>
    private async Task FreezeRunningAsync(List<FreezeSource> live)
    {
        if (live.Count == 0) return;

        var statuses = live.SelectMany(s => TimeoutFreezeReasonScopes.For(s.Reason)).Distinct().ToList();
        var running = await _db.Set<Transaction>()
            .AsNoTracking()
            .Where(t => !t.IsDeleted
                        && !t.IsOnHold
                        && t.TimeoutFrozenAt == null
                        && statuses.Contains(t.Status))
            .Select(t => new { t.Status, t.Network })
            .Distinct()
            .ToListAsync();

        foreach (var source in live)
        {
            if (running.RemoveAll(r => source.Freezes(r.Status, r.Network)) == 0) continue;
            try
            {
                var frozen = source.Network is { } network
                    ? await _freeze.FreezeManyAsync(source.Reason, network, CancellationToken.None)
                    : await _freeze.FreezeManyAsync(source.Reason, CancellationToken.None);
                _logger.LogInformation(
                    "Froze {Count} timeout(s) that were running while {Source} is live.", frozen, source.Key);
            }
            catch (Exception ex)
            {
                _db.ChangeTracker.Clear();
                _logger.LogError(
                    ex, "Freezing the running timeouts of {Source} failed — the next probe tries again.", source.Key);
            }
        }
    }

    private bool IsOutageOver(FreezeSource source, IReadOnlySet<string> healthy) =>
        source.Component is null
        || (healthy.Contains(source.Component) && !IsInOutage(source));

    private static bool IsRecovered(FreezeSource source, IReadOnlySet<string> recovered) =>
        source.Component is not null && recovered.Contains(source.Component);

    private async Task<int?> TryReleaseAsync(
        FreezeSource source, TimeoutFreezeReason? maintenance, bool writeAudit)
    {
        try
        {
            await using var dbTx = await _db.Database.BeginTransactionAsync();

            var (released, handedOver) = await ReleaseAsync(
                source, LiveSources(maintenance, IsInOutage), CancellationToken.None);

            if (released > 0 && writeAudit)
            {
                await _auditLogger.LogAsync(
                    new AuditLogEntry(
                        UserId: null,
                        ActorId: SeedConstants.SystemUserId,
                        ActorType: ActorType.SYSTEM,
                        Action: AuditAction.TIMEOUT_AUTO_EXTENDED,
                        EntityType: AuditEntityType,
                        EntityId: source.Key,
                        OldValue: null,
                        NewValue: JsonSerializer.Serialize(new
                        {
                            reason = source.Reason.ToString(),
                            network = source.Network?.ToString(),
                            releasedCount = released,
                            handedOverCount = handedOver,
                        }),
                        IpAddress: null),
                    CancellationToken.None);
                await _db.SaveChangesAsync();
            }

            await dbTx.CommitAsync();

            if (released > 0 || handedOver > 0)
            {
                _logger.LogWarning(
                    "Frozen timeouts of {Source} have no source left — released={Released} handedOver={HandedOver}.",
                    source.Key, released, handedOver);
            }

            return released;
        }
        catch (Exception ex)
        {
            // Rolled back; what the failed attempt left on the tracker must not
            // reach the caller's own SaveChanges.
            _db.ChangeTracker.Clear();
            _logger.LogError(
                ex, "Release of the timeouts frozen by {Source} failed — the next probe tries again.", source.Key);
            return null;
        }
    }

    /// <summary>Hands over what another live source covers and releases the rest; the caller owns the transaction.</summary>
    private async Task<(int Released, int HandedOver)> ReleaseAsync(
        FreezeSource source, IEnumerable<FreezeSource> live, CancellationToken cancellationToken)
    {
        var handedOver = await HandOverAsync(source, live, cancellationToken);
        var released = source.Network is { } network
            ? await _freeze.ResumeManyAsync(source.Reason, network, cancellationToken)
            : await _freeze.ResumeManyAsync(source.Reason, cancellationToken);
        return (released, handedOver);
    }

    /// <summary>
    /// Gives the rows another live source covers that source's reason. Stamp
    /// and remainder stay, so nothing is lost or added on the way.
    /// </summary>
    private async Task<int> HandOverAsync(
        FreezeSource ended, IEnumerable<FreezeSource> live, CancellationToken cancellationToken)
    {
        var handedOver = 0;
        foreach (var source in live)
        {
            var statuses = TimeoutFreezeReasonScopes.For(source.Reason);
            var rows = await source.OnNetwork(ended.OnNetwork(_db.Set<Transaction>()))
                .Where(t => !t.IsDeleted
                            && t.TimeoutFrozenAt != null
                            && t.TimeoutFreezeReason == ended.Reason
                            && statuses.Contains(t.Status))
                .ToListAsync(cancellationToken);
            if (rows.Count == 0) continue;

            foreach (var row in rows) row.TimeoutFreezeReason = source.Reason;
            await _db.SaveChangesAsync(cancellationToken);
            handedOver += rows.Count;
        }

        return handedOver;
    }

    /// <summary>
    /// The maintenance and the distinct reasons of the frozen rows, in one
    /// command: it is the whole cost of a probe that finds no live source and
    /// nothing frozen.
    /// </summary>
    private async Task<(TimeoutFreezeReason? Maintenance, List<FrozenGroup> Frozen)> ReadMaintenanceAndFrozenAsync()
    {
        var frozenRows = _db.Set<Transaction>()
            .Where(t => !t.IsDeleted
                        && t.TimeoutFrozenAt != null
                        && t.TimeoutFreezeReason != TimeoutFreezeReason.EMERGENCY_HOLD)
            .Select(t => new FrozenGroup { Reason = t.TimeoutFreezeReason, Network = t.Network })
            .Distinct();

        var rows = await MaintenanceSettings()
            .Select(s => new { s.Key, s.Value, Frozen = frozenRows.ToList() })
            .ToListAsync();

        // Both settings are seeded; without them nothing would carry the frozen rows.
        return rows.Count == 0
            ? (null, await frozenRows.ToListAsync())
            : (MaintenanceReason(rows.ToDictionary(r => r.Key, r => r.Value)), rows[0].Frozen);
    }

    /// <summary>The reason the admin's open maintenance freezes with; <c>null</c> = none.</summary>
    private async Task<TimeoutFreezeReason?> ReadMaintenanceReasonAsync(CancellationToken cancellationToken) =>
        MaintenanceReason(await MaintenanceSettings()
            .ToDictionaryAsync(s => s.Key, s => s.Value, cancellationToken));

    /// <summary>
    /// T230 — <see cref="ReadMaintenanceReasonAsync"/> that first waits for an
    /// admin who has written the setting and not committed yet. With
    /// <c>READ_COMMITTED_SNAPSHOT</c> on (EF turns it on in a database it
    /// creates) a plain read does not wait and returns the old value. An UPDATE
    /// locks the rows it examines under either setting; this one matches nothing,
    /// so the rows and their <c>RowVersion</c> do not change. Both settings are
    /// examined: a change of type leaves <c>active</c> unwritten.
    /// </summary>
    private async Task<TimeoutFreezeReason?> ReadMaintenanceAfterOpenWritesAsync()
    {
        await _db.Set<SystemSetting>()
            .Where(s => (s.Key == AdminMaintenanceService.KeyActive || s.Key == AdminMaintenanceService.KeyType)
                        && s.Value == ImpossibleValue)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.UpdatedAt, s => s.UpdatedAt));
        return await ReadMaintenanceReasonAsync(CancellationToken.None);
    }

    // Read from the table, not from the 30-second public cache.
    private IQueryable<SystemSetting> MaintenanceSettings() =>
        _db.Set<SystemSetting>()
            .AsNoTracking()
            .Where(s => s.Key == AdminMaintenanceService.KeyActive || s.Key == AdminMaintenanceService.KeyType);

    private static TimeoutFreezeReason? MaintenanceReason(Dictionary<string, string?> settings) =>
        settings.TryGetValue(AdminMaintenanceService.KeyActive, out var raw)
        && bool.TryParse(raw, out var active) && active
        && settings.TryGetValue(AdminMaintenanceService.KeyType, out var type) && type is not null
            ? AdminMaintenanceService.FreezeReasonFor(type)
            : null;

    /// <summary>One freeze reason on one network (<c>null</c> before the acceptance).</summary>
    private sealed record FrozenGroup
    {
        public TimeoutFreezeReason? Reason { get; init; }
        public BlockchainNetwork? Network { get; init; }
    }

    /// <summary>What one source freezes: a reason, on one network or on all.</summary>
    private sealed record FreezeSource(TimeoutFreezeReason Reason, BlockchainNetwork? Network, string? Component)
    {
        public string Key => Network is { } network ? $"{Reason}:{network}" : Reason.ToString();

        public static FreezeSource ForComponent(string component) =>
            PlatformComponents.TryGetNetwork(component, out var network)
                ? new(TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION, network, component)
                : new(TimeoutFreezeReason.STEAM_OUTAGE, Network: null, component);

        // A row without a network is TRON (06 §1.4), as in TimeoutFreezeService.
        public bool IsOnNetwork(BlockchainNetwork? network) =>
            Network is null || (network ?? BlockchainNetwork.TRON) == Network;

        /// <summary>Whether this source stops the clock of a row in that state and network.</summary>
        public bool Freezes(TransactionStatus status, BlockchainNetwork? network) =>
            IsOnNetwork(network) && TimeoutFreezeReasonScopes.For(Reason).Contains(status);

        public IQueryable<Transaction> OnNetwork(IQueryable<Transaction> query)
        {
            if (Network is not { } scoped) return query;
            var includeUnset = scoped == BlockchainNetwork.TRON;
            return query.Where(t => t.Network == scoped || (includeUnset && t.Network == null));
        }
    }
}
