using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Skinora.API.Services.Telemetry;
using Skinora.Disputes.Domain.Entities;
using Skinora.Fraud.Domain.Entities;
using Skinora.Notifications.Domain.Entities;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Services.AdminMonitoring;

/// <param name="Types">Empty = all types.</param>
public sealed record ActivityQuery(
    MonitoringPeriod Period,
    IReadOnlyCollection<ActivityType> Types,
    string? SteamId,
    Guid? TransactionId,
    ActivityCursor? Cursor,
    int PageSize);

/// <summary><c>GET /admin/monitoring/activity</c> — 07 §9.36 (T172s).</summary>
public interface IMonitoringActivityService
{
    Task<ActivityResponse> ListAsync(ActivityQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// What an account itself did on the platform between two moments, oldest
    /// first — the system side of a visit's timeline. Keeps the oldest
    /// <see cref="MonitoringActivityService.MaxOwnEvents"/>.
    /// </summary>
    Task<IReadOnlyList<ActivityItemDto>> ListOwnAsync(
        Guid userId, DateTime from, DateTime to, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IMonitoringActivityService"/>
/// <remarks>
/// The feed joins eleven tables without storing anything of its own. Each source
/// is asked only for its newest keys past the cursor (one page plus one), the
/// keys are merged, and only the rows of the page are read in full — the cost
/// does not grow with the size of the tables.
/// </remarks>
public sealed partial class MonitoringActivityService : IMonitoringActivityService
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;
    public const int MaxOwnEvents = 500;
    private const int ErrorMaxLength = 200;

    /// <summary>What an account can do itself; the rest of the feed happens to it.</summary>
    private static readonly ActivityType[] OwnTypes =
    [
        ActivityType.LOGIN,
        ActivityType.USER_REGISTERED,
        ActivityType.TRANSACTION_STATUS,
        ActivityType.DISPUTE_OPENED,
    ];

    /// <summary>Events that are not about a transaction; a transaction filter leaves them out.</summary>
    private static readonly ActivityType[] WithoutTransaction =
    [
        ActivityType.LOGIN,
        ActivityType.LOGIN_REJECTED,
        ActivityType.USER_REGISTERED,
        ActivityType.VISIT_STARTED,
    ];

    private readonly AppDbContext _db;

    public MonitoringActivityService(AppDbContext db)
    {
        _db = db;
    }

    // ---------- keys ----------

    private sealed class NumericKey
    {
        public DateTime At { get; set; }
        public long Id { get; set; }
    }

    private sealed class GuidKey
    {
        public DateTime At { get; set; }
        public Guid Id { get; set; }
    }

    private sealed record EventKey(DateTime At, ActivityType Type, long Number, Guid Guid)
    {
        public string Id => ActivityCursor.HasNumericId(Type)
            ? Number.ToString(CultureInfo.InvariantCulture)
            : Guid.ToString("D");
    }

    /// <param name="SteamId">The searched identity; also matches refused logins that have no account.</param>
    /// <param name="UserId">The account behind it; null when there is none.</param>
    /// <param name="OwnOnly">Only what the account did itself, not what it is a party to.</param>
    private sealed record Filter(
        DateTime From, DateTime To, string? SteamId, Guid? UserId, bool OwnOnly, Guid? TransactionId);

    public async Task<ActivityResponse> ListAsync(ActivityQuery query, CancellationToken cancellationToken)
    {
        Guid? userId = null;
        if (query.SteamId is not null)
        {
            userId = await MonitoringLookups.FindUserIdAsync(_db, query.SteamId, cancellationToken);
        }
        var filter = new Filter(
            query.Period.From, query.Period.To, query.SteamId, userId, OwnOnly: false, query.TransactionId);

        var keys = new List<EventKey>();
        foreach (var type in Enum.GetValues<ActivityType>())
        {
            if (query.Types.Count > 0 && !query.Types.Contains(type)) continue;
            if (query.TransactionId is not null && WithoutTransaction.Contains(type)) continue;
            // An identity without an account can only have refused logins.
            if (query.SteamId is not null && userId is null && type != ActivityType.LOGIN_REJECTED) continue;
            keys.AddRange(await KeysAsync(type, filter, query.Cursor, query.PageSize + 1, cancellationToken));
        }

        // Stable sort: inside one type and instant the database's own id order
        // stays (SQL Server orders GUIDs differently from .NET).
        var page = keys
            .OrderByDescending(k => k.At)
            .ThenBy(k => k.Type)
            .Take(query.PageSize + 1)
            .ToList();
        var hasMore = page.Count > query.PageSize;
        if (hasMore) page.RemoveAt(page.Count - 1);

        var last = page.LastOrDefault();
        return new ActivityResponse(
            await HydrateAsync(page, cancellationToken),
            hasMore && last is not null ? new ActivityCursor(last.At, last.Type, last.Id).Encode() : null);
    }

    public async Task<IReadOnlyList<ActivityItemDto>> ListOwnAsync(
        Guid userId, DateTime from, DateTime to, CancellationToken cancellationToken)
    {
        var filter = new Filter(from, to, null, userId, OwnOnly: true, null);
        var keys = new List<EventKey>();
        foreach (var type in OwnTypes)
        {
            keys.AddRange(await KeysAsync(type, filter, null, MaxOwnEvents, cancellationToken, oldestFirst: true));
        }
        return await HydrateAsync(
            keys.OrderBy(k => k.At).ThenBy(k => k.Type).Take(MaxOwnEvents).ToList(), cancellationToken);
    }

    private async Task<IReadOnlyList<EventKey>> KeysAsync(
        ActivityType type, Filter f, ActivityCursor? cursor, int take, CancellationToken ct, bool oldestFirst = false)
    {
        if (ActivityCursor.HasNumericId(type))
        {
            var source = NumericSource(type, f).Where(k => k.At >= f.From && k.At < f.To);
            if (cursor is not null)
            {
                var at = cursor.At;
                if (type == cursor.Type)
                {
                    var id = long.Parse(cursor.Id, CultureInfo.InvariantCulture);
                    source = source.Where(k => k.At < at || (k.At == at && k.Id < id));
                }
                else
                {
                    source = type > cursor.Type ? source.Where(k => k.At <= at) : source.Where(k => k.At < at);
                }
            }
            var ordered = oldestFirst
                ? source.OrderBy(k => k.At).ThenBy(k => k.Id)
                : source.OrderByDescending(k => k.At).ThenByDescending(k => k.Id);
            var rows = await ordered.Take(take).ToListAsync(ct);
            return rows.Select(k => new EventKey(k.At, type, k.Id, Guid.Empty)).ToList();
        }
        else
        {
            var source = GuidSource(type, f).Where(k => k.At >= f.From && k.At < f.To);
            if (cursor is not null)
            {
                var at = cursor.At;
                if (type == cursor.Type)
                {
                    var id = Guid.ParseExact(cursor.Id, "D");
                    source = source.Where(k => k.At < at || (k.At == at && k.Id.CompareTo(id) < 0));
                }
                else
                {
                    source = type > cursor.Type ? source.Where(k => k.At <= at) : source.Where(k => k.At < at);
                }
            }
            var ordered = oldestFirst
                ? source.OrderBy(k => k.At).ThenBy(k => k.Id)
                : source.OrderByDescending(k => k.At).ThenByDescending(k => k.Id);
            var rows = await ordered.Take(take).ToListAsync(ct);
            return rows.Select(k => new EventKey(k.At, type, 0, k.Id)).ToList();
        }
    }

    private IQueryable<NumericKey> NumericSource(ActivityType type, Filter f)
    {
        var user = f.UserId;
        switch (type)
        {
            case ActivityType.LOGIN:
                {
                    var rows = _db.Set<UserLoginLog>().AsNoTracking().IgnoreQueryFilters();
                    if (user is not null) rows = rows.Where(l => l.UserId == user);
                    return rows.Select(l => new NumericKey { At = l.CreatedAt, Id = l.Id });
                }
            case ActivityType.LOGIN_REJECTED:
                {
                    var rows = _db.Set<LoginRejection>().AsNoTracking();
                    if (f.SteamId is not null)
                    {
                        var steamId = f.SteamId;
                        rows = user is null
                            ? rows.Where(r => r.SteamId == steamId)
                            : rows.Where(r => r.SteamId == steamId || r.UserId == user);
                    }
                    return rows.Select(r => new NumericKey { At = r.CreatedAt, Id = r.Id });
                }
            case ActivityType.TRANSACTION_STATUS:
                {
                    var rows = _db.Set<TransactionHistory>().AsNoTracking().IgnoreQueryFilters();
                    if (f.TransactionId is { } transactionId) rows = rows.Where(h => h.TransactionId == transactionId);
                    if (user is not null)
                    {
                        rows = f.OwnOnly
                            ? rows.Where(h => h.ActorType == ActorType.USER && h.ActorId == user)
                            : rows.Where(h => h.Transaction.SellerId == user || h.Transaction.BuyerId == user);
                    }
                    return rows.Select(h => new NumericKey { At = h.CreatedAt, Id = h.Id });
                }
            case ActivityType.ADMIN_ACTION:
                {
                    var rows = _db.Set<AuditLog>().AsNoTracking().Where(a => a.ActorType == ActorType.ADMIN);
                    if (f.TransactionId is { } transactionId)
                    {
                        var entityId = transactionId.ToString();
                        rows = rows.Where(a => a.EntityType == nameof(Transaction) && a.EntityId == entityId);
                    }
                    if (user is not null) rows = rows.Where(a => a.UserId == user || a.ActorId == user);
                    return rows.Select(a => new NumericKey { At = a.CreatedAt, Id = a.Id });
                }
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

    private IQueryable<GuidKey> GuidSource(ActivityType type, Filter f)
    {
        var user = f.UserId;
        switch (type)
        {
            case ActivityType.USER_REGISTERED:
                {
                    var rows = _db.Set<User>().AsNoTracking().IgnoreQueryFilters()
                        .Where(u => u.Id != SeedConstants.SystemUserId);
                    if (user is not null) rows = rows.Where(u => u.Id == user);
                    return rows.Select(u => new GuidKey { At = u.CreatedAt, Id = u.Id });
                }
            case ActivityType.PAYMENT_MOVEMENT:
                {
                    var rows = _db.Set<BlockchainTransaction>().AsNoTracking().IgnoreQueryFilters();
                    if (f.TransactionId is { } transactionId) rows = rows.Where(b => b.TransactionId == transactionId);
                    if (user is not null)
                        rows = rows.Where(b => b.Transaction.SellerId == user || b.Transaction.BuyerId == user);
                    return rows.Select(b => new GuidKey { At = b.CreatedAt, Id = b.Id });
                }
            case ActivityType.DISPUTE_OPENED:
                return Disputes(f).Select(d => new GuidKey { At = d.CreatedAt, Id = d.Id });
            case ActivityType.DISPUTE_RESOLVED:
                return Disputes(f).Where(d => d.ResolvedAt != null)
                    .Select(d => new GuidKey { At = d.ResolvedAt!.Value, Id = d.Id });
            case ActivityType.FLAG_CREATED:
                return Flags(f).Select(x => new GuidKey { At = x.CreatedAt, Id = x.Id });
            case ActivityType.FLAG_REVIEWED:
                return Flags(f).Where(x => x.ReviewedAt != null)
                    .Select(x => new GuidKey { At = x.ReviewedAt!.Value, Id = x.Id });
            case ActivityType.NOTIFICATION_FAILED:
                {
                    // FAILED is final, so the last update is the moment it was given up.
                    var rows = _db.Set<NotificationDelivery>().AsNoTracking()
                        .Where(d => d.Status == DeliveryStatus.FAILED);
                    if (user is not null || f.TransactionId is not null)
                    {
                        var notifications = _db.Set<Notification>().AsNoTracking().IgnoreQueryFilters();
                        if (user is not null) notifications = notifications.Where(n => n.UserId == user);
                        if (f.TransactionId is { } transactionId)
                            notifications = notifications.Where(n => n.TransactionId == transactionId);
                        rows = rows.Where(d => notifications.Any(n => n.Id == d.NotificationId));
                    }
                    return rows.Select(d => new GuidKey { At = d.UpdatedAt, Id = d.Id });
                }
            case ActivityType.VISIT_STARTED:
                {
                    var rows = _db.Set<Visit>().AsNoTracking();
                    if (user is not null) rows = rows.Where(v => v.UserId == user);
                    return rows.Select(v => new GuidKey { At = v.StartedAt, Id = v.Id });
                }
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

    private IQueryable<Dispute> Disputes(Filter f)
    {
        var rows = _db.Set<Dispute>().AsNoTracking();
        if (f.TransactionId is { } transactionId) rows = rows.Where(d => d.TransactionId == transactionId);
        if (f.UserId is { } user)
        {
            rows = f.OwnOnly
                ? rows.Where(d => d.OpenedByUserId == user)
                : rows.Where(d => d.OpenedByUserId == user
                    || _db.Set<Transaction>().IgnoreQueryFilters()
                        .Any(t => t.Id == d.TransactionId && (t.SellerId == user || t.BuyerId == user)));
        }
        return rows;
    }

    private IQueryable<FraudFlag> Flags(Filter f)
    {
        var rows = _db.Set<FraudFlag>().AsNoTracking();
        if (f.TransactionId is { } transactionId) rows = rows.Where(x => x.TransactionId == transactionId);
        if (f.UserId is { } user) rows = rows.Where(x => x.UserId == user);
        return rows;
    }

    // ---------- rows ----------

    /// <summary>An event before the names behind its ids are filled in.</summary>
    private sealed record Draft(
        ActivitySeverity Severity,
        Guid? UserId,
        ActorType? ActorType,
        Guid? TransactionId,
        Dictionary<string, string?> Data);

    private async Task<IReadOnlyList<ActivityItemDto>> HydrateAsync(
        IReadOnlyList<EventKey> page, CancellationToken cancellationToken)
    {
        var drafts = new Dictionary<EventKey, Draft>();
        foreach (var group in page.GroupBy(k => k.Type))
        {
            var numbers = group.Select(k => k.Number).ToList();
            var guids = group.Select(k => k.Guid).ToList();
            var byId = await DraftsAsync(group.Key, numbers, guids, cancellationToken);
            foreach (var key in group)
            {
                // Missing only when the row was purged between the two reads.
                if (byId.TryGetValue(key.Id, out var draft)) drafts[key] = draft;
            }
        }

        var users = await MonitoringLookups.UsersAsync(_db, drafts.Values.Select(d => d.UserId), cancellationToken);
        var items = await MonitoringLookups.ItemNamesAsync(
            _db, drafts.Values.Select(d => d.TransactionId), cancellationToken);

        return page.Where(drafts.ContainsKey).Select(key =>
        {
            var draft = drafts[key];
            return new ActivityItemDto(
                $"{key.Type}-{key.Id}", key.At, key.Type, draft.Severity,
                users.Find(draft.UserId), draft.ActorType,
                draft.TransactionId, items.Find(draft.TransactionId), draft.Data);
        }).ToList();
    }

    private async Task<Dictionary<string, Draft>> DraftsAsync(
        ActivityType type, List<long> numbers, List<Guid> guids, CancellationToken ct)
    {
        static string Number(long id) => id.ToString(CultureInfo.InvariantCulture);
        static string Id(Guid id) => id.ToString("D");

        switch (type)
        {
            case ActivityType.LOGIN:
                return (await _db.Set<UserLoginLog>().AsNoTracking().IgnoreQueryFilters()
                        .Where(l => numbers.Contains(l.Id)).ToListAsync(ct))
                    .ToDictionary(l => Number(l.Id), l => new Draft(
                        ActivitySeverity.INFO, l.UserId, ActorType.USER, null, new()
                        {
                            ["ipAddress"] = l.IpAddress,
                            ["countryCode"] = l.CountryCode,
                            ["device"] = UserAgentDescriber.Describe(l.UserAgent),
                            ["isVpn"] = l.HasVpnSignal ? "true" : "false",
                        }));

            case ActivityType.LOGIN_REJECTED:
                return (await _db.Set<LoginRejection>().AsNoTracking()
                        .Where(r => numbers.Contains(r.Id)).ToListAsync(ct))
                    .ToDictionary(r => Number(r.Id), r => new Draft(
                        r.Reason == LoginRejectionReason.SANCTIONS_MATCH
                            ? ActivitySeverity.CRITICAL
                            : ActivitySeverity.WARNING,
                        r.UserId, null, null, new()
                        {
                            ["reason"] = r.Reason.ToString(),
                            ["ipAddress"] = r.IpAddress,
                            ["countryCode"] = r.CountryCode,
                            ["detail"] = r.Detail,
                        }));

            case ActivityType.USER_REGISTERED:
                return guids.ToDictionary(Id, id => new Draft(
                    ActivitySeverity.INFO, id, ActorType.USER, null, new()));

            case ActivityType.TRANSACTION_STATUS:
                return (await _db.Set<TransactionHistory>().AsNoTracking().IgnoreQueryFilters()
                        .Where(h => numbers.Contains(h.Id))
                        .Select(h => new
                        {
                            h.Id,
                            h.TransactionId,
                            h.PreviousStatus,
                            h.NewStatus,
                            h.Trigger,
                            h.ActorType,
                            h.ActorId,
                            h.Transaction.Price,
                        })
                        .ToListAsync(ct))
                    .ToDictionary(h => Number(h.Id), h => new Draft(
                        SeverityOf(h.NewStatus),
                        h.ActorType == ActorType.SYSTEM ? null : h.ActorId,
                        h.ActorType, h.TransactionId, new()
                        {
                            ["previousStatus"] = h.PreviousStatus?.ToString(),
                            ["newStatus"] = h.NewStatus.ToString(),
                            ["trigger"] = h.Trigger,
                            ["price"] = MonitoringFormat.Money(h.Price),
                        }));

            case ActivityType.PAYMENT_MOVEMENT:
                return (await _db.Set<BlockchainTransaction>().AsNoTracking().IgnoreQueryFilters()
                        .Where(b => guids.Contains(b.Id))
                        .Select(b => new
                        {
                            b.Id,
                            b.TransactionId,
                            b.Type,
                            b.Status,
                            b.Network,
                            b.Token,
                            b.Amount,
                            b.TxHash,
                            b.ErrorMessage,
                            b.Transaction.SellerId,
                            b.Transaction.BuyerId,
                        })
                        .ToListAsync(ct))
                    .ToDictionary(b => Id(b.Id), b => new Draft(
                        // T172t — a payout closed for a refund is not a failed transfer.
                        b.ErrorMessage?.StartsWith(PayoutRefundExclusivity.SupersededPayoutCode, StringComparison.Ordinal) == true
                            ? ActivitySeverity.WARNING
                            : SeverityOf(b.Type, b.Status),
                        b.Type switch
                        {
                            BlockchainTransactionType.SELLER_PAYOUT => b.SellerId,
                            BlockchainTransactionType.SWEEP or BlockchainTransactionType.REFUND_FEE_SWEEP => null,
                            _ => b.BuyerId,
                        },
                        null, b.TransactionId, new()
                        {
                            ["movementType"] = b.Type.ToString(),
                            ["status"] = b.Status.ToString(),
                            ["network"] = b.Network.ToString(),
                            ["token"] = b.Token.ToString(),
                            ["amount"] = MonitoringFormat.Money(b.Amount),
                            ["txHash"] = b.TxHash,
                        }));

            case ActivityType.DISPUTE_OPENED:
            case ActivityType.DISPUTE_RESOLVED:
                return (await _db.Set<Dispute>().AsNoTracking()
                        .Where(d => guids.Contains(d.Id)).ToListAsync(ct))
                    .ToDictionary(d => Id(d.Id), d => new Draft(
                        type == ActivityType.DISPUTE_OPENED ? ActivitySeverity.WARNING : ActivitySeverity.SUCCESS,
                        d.OpenedByUserId,
                        type == ActivityType.DISPUTE_OPENED ? ActorType.USER
                            : d.AdminId is null ? ActorType.SYSTEM : ActorType.ADMIN,
                        d.TransactionId, new()
                        {
                            ["disputeType"] = d.Type.ToString(),
                            ["status"] = d.Status.ToString(),
                        }));

            case ActivityType.FLAG_CREATED:
            case ActivityType.FLAG_REVIEWED:
                return (await _db.Set<FraudFlag>().AsNoTracking()
                        .Where(x => guids.Contains(x.Id)).ToListAsync(ct))
                    .ToDictionary(x => Id(x.Id), x => new Draft(
                        type == ActivityType.FLAG_REVIEWED ? ActivitySeverity.INFO
                            : x.Type is FraudFlagType.SANCTIONS_MATCH or FraudFlagType.DELIVERY_REVERSED
                                ? ActivitySeverity.CRITICAL
                                : ActivitySeverity.WARNING,
                        x.UserId,
                        type == ActivityType.FLAG_REVIEWED ? ActorType.ADMIN : ActorType.SYSTEM,
                        x.TransactionId, new()
                        {
                            ["flagType"] = x.Type.ToString(),
                            ["status"] = x.Status.ToString(),
                            ["scope"] = x.Scope.ToString(),
                        }));

            case ActivityType.ADMIN_ACTION:
                return (await _db.Set<AuditLog>().AsNoTracking()
                        .Where(a => numbers.Contains(a.Id))
                        // The old and new values stay in the audit log screen, behind its own permission.
                        .Select(a => new { a.Id, a.ActorId, a.Action, a.EntityType, a.EntityId })
                        .ToListAsync(ct))
                    .ToDictionary(a => Number(a.Id), a => new Draft(
                        ActivitySeverity.INFO, a.ActorId, ActorType.ADMIN,
                        a.EntityType == nameof(Transaction) && Guid.TryParse(a.EntityId, out var transactionId)
                            ? transactionId
                            : null,
                        new()
                        {
                            ["action"] = a.Action.ToString(),
                            ["category"] = AuditLogCategoryMap.CategoryFor(a.Action),
                        }));

            case ActivityType.NOTIFICATION_FAILED:
                return (await (
                        from d in _db.Set<NotificationDelivery>().AsNoTracking()
                        join n in _db.Set<Notification>().IgnoreQueryFilters() on d.NotificationId equals n.Id
                        where guids.Contains(d.Id)
                        select new { d.Id, d.Channel, d.LastError, d.TargetExternalId, n.UserId, n.TransactionId })
                    .ToListAsync(ct))
                    .ToDictionary(d => Id(d.Id), d => new Draft(
                        ActivitySeverity.WARNING, d.UserId, ActorType.SYSTEM, d.TransactionId, new()
                        {
                            ["channel"] = d.Channel.ToString(),
                            ["error"] = WithoutTarget(d.LastError, d.TargetExternalId),
                        }));

            case ActivityType.VISIT_STARTED:
                return (await _db.Set<Visit>().AsNoTracking()
                        .Where(v => guids.Contains(v.Id)).ToListAsync(ct))
                    .ToDictionary(v => Id(v.Id), v => new Draft(
                        ActivitySeverity.INFO, v.UserId, v.UserId is null ? null : ActorType.USER, null, new()
                        {
                            ["entryRouteKey"] = v.EntryRouteKey,
                            ["referrerHost"] = v.ReferrerHost,
                            ["device"] = v.Device,
                            ["countryCode"] = v.CountryCode,
                            ["visitId"] = Id(v.Id),
                        }));

            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

    private static ActivitySeverity SeverityOf(TransactionStatus status) =>
        status == TransactionStatus.COMPLETED ? ActivitySeverity.SUCCESS
        : status == TransactionStatus.FLAGGED || TransactionStatusSets.Cancelled.Contains(status)
            ? ActivitySeverity.WARNING
        : ActivitySeverity.INFO;

    private static ActivitySeverity SeverityOf(BlockchainTransactionType type, BlockchainTransactionStatus status) =>
        status == BlockchainTransactionStatus.FAILED ? ActivitySeverity.CRITICAL
        : type is BlockchainTransactionType.WRONG_TOKEN_INCOMING or BlockchainTransactionType.SPAM_TOKEN_INCOMING
            ? ActivitySeverity.WARNING
        : status == BlockchainTransactionStatus.CONFIRMED ? ActivitySeverity.SUCCESS
        : ActivitySeverity.INFO;

    /// <summary>
    /// A provider's error text without the address it was sent to: providers
    /// quote the recipient back, and contact data does not belong in the feed.
    /// </summary>
    public static string? WithoutTarget(string? error, string target)
    {
        if (string.IsNullOrWhiteSpace(error)) return null;
        var text = target.Length == 0 ? error : error.Replace(target, "***", StringComparison.OrdinalIgnoreCase);
        text = EmailPattern().Replace(text, "***");
        return text.Length <= ErrorMaxLength ? text : text[..ErrorMaxLength];
    }

    [GeneratedRegex(@"[^\s@<>""'(),;:]+@[^\s@<>""'(),;:]+", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();
}
