using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Skinora.API.Services;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Monitoring;

/// <summary>
/// T225 (⚠ PARA) — releases every timeout whose freeze reason no source keeps
/// any more (02 §3.3, 05 §4.4). Run by <see cref="PlatformHealthProbeJob"/> on
/// each probe.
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
/// <b>Concurrency.</b> Release, hand-over and audit row commit together; the
/// transactions' <c>RowVersion</c> lets one of two overlapping runs win and the
/// other roll back. Any failure is logged and the next probe tries again.
/// </para>
/// </remarks>
internal sealed class FrozenTimeoutReconciler
{
    /// <summary><c>AuditLog.EntityType</c> of a release recorded here (06 §2.19).</summary>
    public const string AuditEntityType = "TimeoutFreeze";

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

    public FrozenTimeoutReconciler(
        AppDbContext db,
        ITimeoutFreezeService freeze,
        IAuditLogger auditLogger,
        PlatformHealthMonitorState state,
        ILogger logger)
    {
        _db = db;
        _freeze = freeze;
        _auditLogger = auditLogger;
        _state = state;
        _logger = logger;
    }

    /// <summary>
    /// Releases what no source keeps frozen. Must run with no staged changes on
    /// the context: a failed release clears the change tracker.
    /// </summary>
    /// <param name="healthy">Components that answered healthy on this probe.</param>
    /// <param name="recovered">
    /// Components whose outage ended on this probe. Their count goes into the
    /// caller's <c>PLATFORM_OUTAGE_DETECTED</c> row, so no second audit row is
    /// written for them.
    /// </param>
    /// <returns>
    /// Released transactions per recovered component; <c>null</c> = the release
    /// failed and will be retried.
    /// </returns>
    public async Task<IReadOnlyDictionary<string, int?>> RunAsync(
        IReadOnlySet<string> healthy, IReadOnlySet<string> recovered)
    {
        var releasedByComponent = recovered.ToDictionary(c => c, _ => (int?)null, StringComparer.Ordinal);
        try
        {
            // The only query of a probe that finds nothing frozen.
            var frozen = await _db.Set<Transaction>()
                .AsNoTracking()
                .Where(t => !t.IsDeleted
                            && t.TimeoutFrozenAt != null
                            && t.TimeoutFreezeReason != TimeoutFreezeReason.EMERGENCY_HOLD)
                .Select(t => new { t.TimeoutFreezeReason, t.Network })
                .Distinct()
                .ToListAsync();

            var ended = Sources
                .Where(s => IsOutageOver(s, healthy)
                            && (IsRecovered(s, recovered)
                                || frozen.Any(f => s.Covers(f.TimeoutFreezeReason, f.Network))))
                .ToList();
            if (ended.Count == 0) return releasedByComponent;

            var maintenance = await ReadMaintenanceReasonAsync();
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

            if (releasedTotal > 0) await RefreezeIfMaintenanceOpenedAsync(maintenance);
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogError(
                ex, "Frozen timeouts could not be compared with their sources — the next probe tries again.");
        }

        return releasedByComponent;
    }

    private bool IsOutageOver(FreezeSource source, IReadOnlySet<string> healthy) =>
        source.Component is null
        || (healthy.Contains(source.Component) && !_state.IsInOutage(source.Component));

    private static bool IsRecovered(FreezeSource source, IReadOnlySet<string> recovered) =>
        source.Component is not null && recovered.Contains(source.Component);

    private async Task<int?> TryReleaseAsync(
        FreezeSource source, TimeoutFreezeReason? maintenance, bool writeAudit)
    {
        try
        {
            await using var dbTx = await _db.Database.BeginTransactionAsync();

            var handedOver = await HandOverAsync(source, maintenance);
            var released = source.Network is { } network
                ? await _freeze.ResumeManyAsync(source.Reason, network, CancellationToken.None)
                : await _freeze.ResumeManyAsync(source.Reason, CancellationToken.None);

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

    /// <summary>
    /// Gives the rows another live source covers that source's reason. Stamp
    /// and remainder stay, so nothing is lost or added on the way.
    /// </summary>
    private async Task<int> HandOverAsync(FreezeSource ended, TimeoutFreezeReason? maintenance)
    {
        var live = Sources
            .Where(s => s.Component is not null && _state.IsInOutage(s.Component))
            .ToList();
        if (maintenance is { } reason) live.Insert(0, new FreezeSource(reason, Network: null, Component: null));

        var handedOver = 0;
        foreach (var source in live)
        {
            var statuses = TimeoutFreezeReasonScopes.For(source.Reason);
            var rows = await source.OnNetwork(ended.OnNetwork(_db.Set<Transaction>()))
                .Where(t => !t.IsDeleted
                            && t.TimeoutFrozenAt != null
                            && t.TimeoutFreezeReason == ended.Reason
                            && statuses.Contains(t.Status))
                .ToListAsync();
            if (rows.Count == 0) continue;

            foreach (var row in rows) row.TimeoutFreezeReason = source.Reason;
            await _db.SaveChangesAsync();
            handedOver += rows.Count;
        }

        return handedOver;
    }

    /// <summary>
    /// An admin may open a maintenance after the setting was read and before the
    /// release commits; its bulk freeze then skips the rows as already frozen.
    /// Read after the commit, the setting shows every such case — and a
    /// maintenance opened later freezes the released rows itself.
    /// </summary>
    private async Task RefreezeIfMaintenanceOpenedAsync(TimeoutFreezeReason? before)
    {
        var now = await ReadMaintenanceReasonAsync();
        if (now is { } opened && opened != before)
            await _freeze.FreezeManyAsync(opened, CancellationToken.None);
    }

    /// <summary>The reason the admin's open maintenance freezes with; <c>null</c> = none.</summary>
    private async Task<TimeoutFreezeReason?> ReadMaintenanceReasonAsync()
    {
        // Read from the table, not from the 30-second public cache.
        var values = await _db.Set<SystemSetting>()
            .AsNoTracking()
            .Where(s => s.Key == AdminMaintenanceService.KeyActive || s.Key == AdminMaintenanceService.KeyType)
            .ToDictionaryAsync(s => s.Key, s => s.Value);

        return values.TryGetValue(AdminMaintenanceService.KeyActive, out var raw)
            && bool.TryParse(raw, out var active) && active
            && values.TryGetValue(AdminMaintenanceService.KeyType, out var type) && type is not null
                ? AdminMaintenanceService.FreezeReasonFor(type)
                : null;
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
        public bool Covers(TimeoutFreezeReason? reason, BlockchainNetwork? network) =>
            reason == Reason && (Network is null || (network ?? BlockchainNetwork.TRON) == Network);

        public IQueryable<Transaction> OnNetwork(IQueryable<Transaction> query)
        {
            if (Network is not { } scoped) return query;
            var includeUnset = scoped == BlockchainNetwork.TRON;
            return query.Where(t => t.Network == scoped || (includeUnset && t.Network == null));
        }
    }
}
