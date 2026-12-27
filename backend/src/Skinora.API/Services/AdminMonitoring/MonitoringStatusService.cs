using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Skinora.API.Monitoring;
using Skinora.Disputes.Domain.Entities;
using Skinora.Fraud.Domain.Entities;
using Skinora.Notifications.Domain.Entities;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using StackExchange.Redis;

namespace Skinora.API.Services.AdminMonitoring;

/// <summary>
/// <c>GET /admin/monitoring/attention</c> and <c>GET /admin/monitoring/system</c>
/// — 07 §9.36 (T172s): the state of the platform right now.
/// </summary>
public interface IMonitoringStatusService
{
    Task<AttentionResponse> AttentionAsync(CancellationToken cancellationToken);

    Task<SystemResponse> SystemAsync(CancellationToken cancellationToken);
}

/// <inheritdoc cref="IMonitoringStatusService"/>
/// <remarks>
/// Reads the database and what the background probes left in memory. It never
/// calls another service: opening the screen must not add load to a component
/// that is already struggling. What is not known is reported as unknown.
/// </remarks>
public sealed class MonitoringStatusService : IMonitoringStatusService
{
    public const string ComponentDatabase = "DATABASE";
    public const string ComponentRedis = "REDIS";
    public const string NoteOutage = "OUTAGE";
    public const string NoteProbeFailed = "PROBE_FAILED";

    public const int RejectionSpikeThreshold = 10;
    private const int MaxSamples = 5;

    public static readonly TimeSpan OverdueAfter = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan RejectionSpikeWindow = TimeSpan.FromHours(1);
    public static readonly TimeSpan NotificationWindow = TimeSpan.FromHours(24);

    /// <summary>
    /// How far back the audit log stands in for a reconciliation result the
    /// restart forgot: one daily round and an hour of slack.
    /// </summary>
    public static readonly TimeSpan ReconciliationFallbackWindow = TimeSpan.FromHours(25);

    private static readonly BlockchainTransactionType[] OutboundTypes =
        [.. OutboundApprovalGate.ApprovalTypes, .. RefundFeeLedger.CollectionTypes];

    private static readonly BlockchainTransactionType[] ApprovalTypes = OutboundApprovalGate.ApprovalTypes;

    private readonly AppDbContext _db;
    private readonly IActiveDisputeReader _disputes;
    private readonly PlatformHealthMonitorState _health;
    private readonly IReconciliationRunHistory _reconciliation;
    private readonly PrometheusDatabaseStorageObserver _storage;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _clock;

    public MonitoringStatusService(
        AppDbContext db,
        IActiveDisputeReader disputes,
        PlatformHealthMonitorState health,
        IReconciliationRunHistory reconciliation,
        PrometheusDatabaseStorageObserver storage,
        IServiceProvider services,
        TimeProvider clock)
    {
        _db = db;
        _disputes = disputes;
        _health = health;
        _reconciliation = reconciliation;
        _storage = storage;
        _services = services;
        _clock = clock;
    }

    // ---------- attention ----------

    /// <summary>One thing needing attention, before it is counted.</summary>
    private sealed class Finding
    {
        public DateTime? At { get; set; }
        public Guid? TransactionId { get; set; }
        public string? Label { get; set; }
    }

    public async Task<AttentionResponse> AttentionAsync(CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var items = new List<AttentionItemDto>();

        void Add(string key, AttentionSeverity severity, IReadOnlyCollection<AttentionSampleDto> all)
        {
            if (all.Count == 0) return;
            items.Add(new AttentionItemDto(
                key, severity, all.Count, all.Min(s => s.At), all.OrderBy(s => s.At).Take(MaxSamples).ToList()));
        }

        Add("COMPONENT_OUTAGE", AttentionSeverity.CRITICAL, Outages());
        Add("RECONCILIATION_MISMATCH", AttentionSeverity.CRITICAL, await MismatchesAsync(now, ct));

        // With automatic sending on nothing waits for an approval; such a row is just queued.
        if (!await OutboundApprovalGate.IsAutoSendEnabledAsync(_db, ct))
        {
            await AddQueryAsync(items, "PAYOUT_AWAITING_APPROVAL", AttentionSeverity.WARNING,
                AwaitingApproval(await BlockedRowIdsAsync(ct)).Select(b => new Finding
                {
                    At = b.CreatedAt,
                    TransactionId = b.TransactionId,
                    Label = b.Transaction.ItemName,
                }), ct);
        }

        // A failed row stays FAILED for ever, so one whose replacement went
        // through (same purpose, recipient and amount) no longer counts.
        // Nor does a payout closed for a refund (T172t): it never was a transfer.
        var ledger = Ledger();
        await AddQueryAsync(items, "OUTBOUND_FAILED", AttentionSeverity.CRITICAL,
            ledger.Where(PayoutRefundExclusivity.IsNotSupersededPayout)
                .Where(b => OutboundTypes.Contains(b.Type)
                    && b.Status == BlockchainTransactionStatus.FAILED
                    && !ledger.Any(r => r.TransactionId == b.TransactionId
                        && r.Type == b.Type
                        && r.ToAddress == b.ToAddress
                        && r.Amount == b.Amount
                        && r.Status == BlockchainTransactionStatus.CONFIRMED
                        && r.CreatedAt > b.CreatedAt))
                .Select(b => new Finding
                {
                    At = b.CreatedAt,
                    TransactionId = b.TransactionId,
                    Label = b.Transaction.ItemName,
                }), ct);

        var transactions = _db.Set<Transaction>().AsNoTracking();
        await AddQueryAsync(items, "SETTLEMENT_AWAITING_ADMIN", AttentionSeverity.WARNING,
            transactions.Where(SettlementClearanceRule.AwaitsAdminExpression).Select(t => new Finding
            {
                At = t.SettlementEscalatedAt,
                TransactionId = t.Id,
                Label = t.ItemName,
            }), ct);

        await AddQueryAsync(items, "DISPUTE_ESCALATED", AttentionSeverity.WARNING,
            from d in _db.Set<Dispute>().AsNoTracking()
            join t in _db.Set<Transaction>().IgnoreQueryFilters() on d.TransactionId equals t.Id
            where d.Status == DisputeStatus.ESCALATED && !d.IsDeleted
            select new Finding { At = d.CreatedAt, TransactionId = d.TransactionId, Label = t.ItemName }, ct);

        await AddQueryAsync(items, "FLAG_PENDING", AttentionSeverity.WARNING,
            from f in _db.Set<FraudFlag>().AsNoTracking()
            join u in _db.Set<User>().IgnoreQueryFilters() on f.UserId equals u.Id
            where f.Status == ReviewStatus.PENDING && !f.IsDeleted
            select new Finding { At = f.CreatedAt, TransactionId = f.TransactionId, Label = u.SteamDisplayName }, ct);

        var overdueBefore = now - OverdueAfter;
        await AddQueryAsync(items, "TRANSACTION_OVERDUE", AttentionSeverity.WARNING,
            transactions
                .Where(t => t.TimeoutFrozenAt == null && !t.IsOnHold)
                .Select(t => new Finding
                {
                    At = t.Status == TransactionStatus.CREATED ? t.AcceptDeadline
                        : t.Status == TransactionStatus.ACCEPTED ? t.SellerConfirmDeadline
                        : t.Status == TransactionStatus.SELLER_CONFIRMED ? t.PaymentDeadline
                        : t.Status == TransactionStatus.PAYMENT_RECEIVED ? t.DeliveryDeadline
                        : null,
                    TransactionId = t.Id,
                    Label = t.ItemName,
                })
                .Where(f => f.At < overdueBefore), ct);

        await AddQueryAsync(items, "TRANSACTION_ON_HOLD", AttentionSeverity.WARNING,
            transactions.Where(t => t.IsOnHold).Select(t => new Finding
            {
                At = t.EmergencyHoldAt,
                TransactionId = t.Id,
                Label = t.ItemName,
            }), ct);

        var notificationsSince = now - NotificationWindow;
        await AddQueryAsync(items, "NOTIFICATION_FAILED", AttentionSeverity.WARNING,
            from d in _db.Set<NotificationDelivery>().AsNoTracking()
            join n in _db.Set<Notification>().IgnoreQueryFilters() on d.NotificationId equals n.Id
            where d.Status == DeliveryStatus.FAILED && d.UpdatedAt >= notificationsSince
            select new Finding
            {
                At = d.UpdatedAt,
                TransactionId = n.TransactionId,
                Label = d.Channel == NotificationChannel.EMAIL ? nameof(NotificationChannel.EMAIL)
                    : d.Channel == NotificationChannel.TELEGRAM ? nameof(NotificationChannel.TELEGRAM)
                    : nameof(NotificationChannel.DISCORD),
            }, ct);

        var spikeSince = now - RejectionSpikeWindow;
        await AddQueryAsync(items, "LOGIN_REJECTION_SPIKE", AttentionSeverity.WARNING,
            _db.Set<LoginRejection>().AsNoTracking()
                .Where(r => r.CreatedAt >= spikeSince)
                .GroupBy(r => r.IpAddress)
                .Where(g => g.Count() >= RejectionSpikeThreshold)
                .Select(g => new Finding { At = g.Min(r => r.CreatedAt), TransactionId = null, Label = g.Key }), ct);

        return new AttentionResponse(now, items);
    }

    private static async Task AddQueryAsync(
        List<AttentionItemDto> items, string key, AttentionSeverity severity,
        IQueryable<Finding> findings, CancellationToken ct)
    {
        var count = await findings.CountAsync(ct);
        if (count == 0) return;
        var oldest = await findings.OrderBy(f => f.At).Take(MaxSamples).ToListAsync(ct);
        items.Add(new AttentionItemDto(
            key, severity, count, oldest.FirstOrDefault()?.At,
            oldest.Select(f => new AttentionSampleDto(f.TransactionId, f.Label ?? string.Empty, f.At)).ToList()));
    }

    private IReadOnlyCollection<AttentionSampleDto> Outages()
    {
        var outages = PlatformComponents.All
            .Select(component => (component, snapshot: _health.Snapshot(component)))
            .Where(x => x.snapshot is { InOutage: true })
            .Select(x => new AttentionSampleDto(null, x.component, x.snapshot!.FailingSince))
            .ToList();
        if (RedisConnected() == false) outages.Add(new AttentionSampleDto(null, ComponentRedis, null));
        return outages;
    }

    private async Task<IReadOnlyCollection<AttentionSampleDto>> MismatchesAsync(DateTime now, CancellationToken ct)
    {
        var networks = Enum.GetValues<BlockchainNetwork>();
        var runs = networks.Select(n => (network: n, run: _reconciliation.LastRun(n))).ToList();
        if (runs.Any(r => r.run?.MismatchCount is not null))
        {
            return runs
                .Where(r => r.run?.MismatchCount > 0)
                .Select(r => new AttentionSampleDto(null, r.network.ToString(), r.run!.At))
                .ToList();
        }

        // Nothing compared since the restart: the audit rows of the last daily
        // round still say what was wrong.
        var since = now - ReconciliationFallbackWindow;
        var rows = await _db.Set<AuditLog>().AsNoTracking()
            .Where(a => a.Action == AuditAction.RECONCILIATION_MISMATCH && a.CreatedAt >= since)
            .GroupBy(a => new { a.EntityType, a.EntityId })
            .Select(g => new { g.Key.EntityId, At = g.Min(a => a.CreatedAt) })
            .OrderBy(x => x.At)
            .Take(1000)
            .ToListAsync(ct);
        return rows.Select(r => new AttentionSampleDto(null, r.EntityId, r.At)).ToList();
    }

    // ---------- system ----------

    public async Task<SystemResponse> SystemAsync(CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var outbound = await OutboundAsync(ct);
        var notifications = await NotificationsAsync(now, ct);
        var heartbeat = await _db.Set<SystemHeartbeat>().AsNoTracking()
            .Where(h => h.Id == SeedConstants.SystemHeartbeatId)
            .Select(h => new HeartbeatStatusDto(h.LastHeartbeat))
            .FirstOrDefaultAsync(ct);

        return new SystemResponse(
            now,
            Components(now),
            outbound,
            notifications,
            Enum.GetValues<BlockchainNetwork>().Select(network =>
            {
                var run = _reconciliation.LastRun(network);
                return new ReconciliationStatusDto(network, run?.At, run?.Succeeded, run?.MismatchCount);
            }).ToList(),
            _storage.Latest is { } storage
                ? new DatabaseStatusDto(storage.UsedBytes, storage.LimitBytes, storage.LastFullBackupAt)
                : null,
            heartbeat);
    }

    private IReadOnlyList<SystemComponentDto> Components(DateTime now)
    {
        var redis = RedisConnected();
        var components = new List<SystemComponentDto>
        {
            // This answer was read from it a moment ago.
            new(ComponentDatabase, ComponentStatus.UP, now, null),
            new(ComponentRedis,
                redis switch { true => ComponentStatus.UP, false => ComponentStatus.DOWN, _ => ComponentStatus.UNKNOWN },
                redis is null ? null : now, null),
        };
        foreach (var component in PlatformComponents.All)
        {
            var snapshot = _health.Snapshot(component);
            components.Add(snapshot is null
                ? new SystemComponentDto(component, ComponentStatus.UNKNOWN, null, null)
                : new SystemComponentDto(
                    component,
                    snapshot.LastHealthy ? ComponentStatus.UP : ComponentStatus.DOWN,
                    snapshot.LastCheckedAt,
                    snapshot.InOutage ? NoteOutage : snapshot.LastHealthy ? null : NoteProbeFailed));
        }
        return components;
    }

    /// <summary>
    /// The state the client library keeps on its own; nothing is sent. Null
    /// when there is no Redis in this deployment.
    /// </summary>
    private bool? RedisConnected()
    {
        try
        {
            return _services.GetService<IConnectionMultiplexer>()?.IsConnected;
        }
        catch (Exception)
        {
            // The first resolution connects; failing to is the answer.
            return false;
        }
    }

    private async Task<IReadOnlyList<OutboundStatusDto>> OutboundAsync(CancellationToken ct)
    {
        var autoSend = await OutboundApprovalGate.IsAutoSendEnabledAsync(_db, ct);
        var pending = await Ledger()
            .Where(b => OutboundTypes.Contains(b.Type) && b.Status == BlockchainTransactionStatus.PENDING)
            .GroupBy(b => b.Network)
            .Select(g => new { g.Key, Count = g.Count(), Oldest = g.Min(b => b.CreatedAt) })
            .ToListAsync(ct);
        var failed = await Ledger()
            .Where(b => OutboundTypes.Contains(b.Type) && b.Status == BlockchainTransactionStatus.FAILED)
            .Where(PayoutRefundExclusivity.IsNotSupersededPayout)
            .GroupBy(b => b.Network)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var awaiting = autoSend
            ? []
            : await AwaitingApproval(await BlockedRowIdsAsync(ct))
                .GroupBy(b => b.Network)
                .Select(g => new NetworkCount { Network = g.Key, Count = g.Count() })
                .ToListAsync(ct);

        return Enum.GetValues<BlockchainNetwork>().Select(network =>
        {
            var queue = pending.FirstOrDefault(p => p.Key == network);
            return new OutboundStatusDto(
                network,
                queue?.Count ?? 0,
                awaiting.FirstOrDefault(a => a.Network == network)?.Count ?? 0,
                failed.FirstOrDefault(f => f.Key == network)?.Count ?? 0,
                queue?.Oldest);
        }).ToList();
    }

    private sealed class NetworkCount
    {
        public BlockchainNetwork Network { get; set; }
        public int Count { get; set; }
    }

    private async Task<IReadOnlyList<NotificationChannelStatusDto>> NotificationsAsync(DateTime now, CancellationToken ct)
    {
        var since = now - NotificationWindow;
        var deliveries = _db.Set<NotificationDelivery>().AsNoTracking();

        async Task<Dictionary<NotificationChannel, int>> CountAsync(Expression<Func<NotificationDelivery, bool>> filter) =>
            (await deliveries.Where(filter)
                .GroupBy(d => d.Channel)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync(ct)).ToDictionary(x => x.Key, x => x.Count);

        var sent = await CountAsync(d => d.Status == DeliveryStatus.SENT && d.SentAt >= since);
        var failed = await CountAsync(d => d.Status == DeliveryStatus.FAILED && d.UpdatedAt >= since);
        // Whatever its age: an old one still waiting is the more important one.
        var pending = await CountAsync(d => d.Status == DeliveryStatus.PENDING || d.Status == DeliveryStatus.DEFERRED);

        return Enum.GetValues<NotificationChannel>()
            .Select(c => new NotificationChannelStatusDto(
                c, sent.GetValueOrDefault(c), failed.GetValueOrDefault(c), pending.GetValueOrDefault(c)))
            .ToList();
    }

    // ---------- shared ----------

    private IQueryable<BlockchainTransaction> Ledger() =>
        _db.Set<BlockchainTransaction>().AsNoTracking().IgnoreQueryFilters();

    /// <summary>T172t — a blocked row cannot be approved, so it asks nothing of the admin.</summary>
    private async Task<List<Guid>> BlockedRowIdsAsync(CancellationToken ct) =>
        (await PayoutRefundExclusivity.ReadBlockedRowsAsync(_db, _disputes, ct)).Select(b => b.Id).ToList();

    /// <summary>The approval queue screen's rows (AD40), without the blocked ones.</summary>
    private IQueryable<BlockchainTransaction> AwaitingApproval(List<Guid> blockedIds) =>
        Ledger().Where(b => b.Status == BlockchainTransactionStatus.PENDING
            && b.TxHash == null
            && b.ApprovedAt == null
            && ApprovalTypes.Contains(b.Type)
            && !blockedIds.Contains(b.Id));
}
