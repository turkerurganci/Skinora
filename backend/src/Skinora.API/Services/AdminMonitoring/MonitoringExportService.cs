using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Services.AdminMonitoring;

public enum MonitoringDataset
{
    ACTIVITY,
    LOGINS,
    TRANSACTIONS,
    VISITS,
}

/// <param name="Truncated">More rows exist than <see cref="MonitoringExportService.MaxRows"/>; the newest were kept.</param>
public sealed record MonitoringExport(byte[] Content, int RowCount, bool Truncated);

/// <summary><c>GET /admin/monitoring/export</c> — 07 §9.36 (T172s).</summary>
public interface IMonitoringExportService
{
    Task<MonitoringExport> ExportAsync(
        MonitoringDataset dataset, MonitoringPeriod period, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IMonitoringExportService"/>
public sealed class MonitoringExportService : IMonitoringExportService
{
    public const int MaxRows = 10_000;
    private const int ActivityBatch = 1000;

    private readonly AppDbContext _db;
    private readonly IMonitoringActivityService _activity;
    private readonly IMonitoringLoginsService _logins;

    public MonitoringExportService(
        AppDbContext db, IMonitoringActivityService activity, IMonitoringLoginsService logins)
    {
        _db = db;
        _activity = activity;
        _logins = logins;
    }

    public Task<MonitoringExport> ExportAsync(
        MonitoringDataset dataset, MonitoringPeriod period, CancellationToken cancellationToken) => dataset switch
        {
            MonitoringDataset.ACTIVITY => ActivityAsync(period, cancellationToken),
            MonitoringDataset.LOGINS => LoginsAsync(period, cancellationToken),
            MonitoringDataset.TRANSACTIONS => TransactionsAsync(period, cancellationToken),
            MonitoringDataset.VISITS => VisitsAsync(period, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(dataset), dataset, null),
        };

    private async Task<MonitoringExport> ActivityAsync(MonitoringPeriod period, CancellationToken ct)
    {
        var rows = new List<ActivityItemDto>();
        ActivityCursor? cursor = null;
        var truncated = false;
        while (true)
        {
            var page = await _activity.ListAsync(
                new ActivityQuery(period, [], null, null, cursor, Math.Min(ActivityBatch, MaxRows - rows.Count)), ct);
            rows.AddRange(page.Items);
            if (page.NextCursor is null) break;
            if (rows.Count >= MaxRows)
            {
                truncated = true;
                break;
            }
            cursor = ActivityCursor.TryDecode(page.NextCursor);
        }

        var csv = new CsvBuilder().Row(
            "occurredAt", "type", "severity", "steamId", "displayName", "actorType",
            "transactionId", "itemName", "details");
        foreach (var r in rows)
        {
            csv.Row(
                CsvBuilder.Time(r.OccurredAt), r.Type.ToString(), r.Severity.ToString(),
                r.User?.SteamId, r.User?.DisplayName, r.ActorType?.ToString(),
                r.TransactionId?.ToString(), r.TransactionItemName,
                string.Join("; ", r.Data.Where(d => d.Value is not null).Select(d => $"{d.Key}={d.Value}")));
        }
        return new MonitoringExport(csv.ToBytes(), rows.Count, truncated);
    }

    private async Task<MonitoringExport> LoginsAsync(MonitoringPeriod period, CancellationToken ct)
    {
        var (rows, truncated) = Cut(await _logins.NewestAsync(period, MaxRows + 1, ct));
        var csv = new CsvBuilder().Row(
            "occurredAt", "outcome", "reason", "detail", "steamId", "displayName", "ipAddress",
            "countryCode", "device", "userAgent", "isVpn");
        foreach (var r in rows)
        {
            csv.Row(
                CsvBuilder.Time(r.OccurredAt), r.Outcome.ToString(), r.Reason?.ToString(), r.Detail,
                r.SteamId, r.User?.DisplayName, r.IpAddress, r.CountryCode, r.Device, r.UserAgent,
                r.IsVpn is { } vpn ? (vpn ? "true" : "false") : null);
        }
        return new MonitoringExport(csv.ToBytes(), rows.Count, truncated);
    }

    private async Task<MonitoringExport> TransactionsAsync(MonitoringPeriod period, CancellationToken ct)
    {
        var (rows, truncated) = Cut(await _db.Set<Transaction>().AsNoTracking()
            .Where(t => t.CreatedAt >= period.From && t.CreatedAt < period.To)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .Take(MaxRows + 1)
            .Select(t => new
            {
                t.Id,
                t.CreatedAt,
                t.Status,
                t.ItemName,
                t.SellerId,
                t.BuyerId,
                t.Network,
                t.StablecoinType,
                t.Price,
                t.CommissionAmount,
                t.TotalAmount,
                t.AcceptedAt,
                t.SellerReadyConfirmedAt,
                t.PaymentReceivedAt,
                t.ItemDeliveredAt,
                t.CompletedAt,
                t.CancelledAt,
                t.CancelReason,
            })
            .ToListAsync(ct));
        var users = await MonitoringLookups.UsersAsync(
            _db, rows.Select(r => (Guid?)r.SellerId).Concat(rows.Select(r => r.BuyerId)), ct);

        static string? Time(DateTime? at) => at is { } value ? CsvBuilder.Time(value) : null;

        var csv = new CsvBuilder().Row(
            "id", "createdAt", "status", "itemName", "sellerSteamId", "sellerName", "buyerSteamId", "buyerName",
            "network", "token", "price", "commission", "total", "acceptedAt", "sellerConfirmedAt",
            "paymentReceivedAt", "itemDeliveredAt", "completedAt", "cancelledAt", "cancelReason");
        foreach (var r in rows)
        {
            var seller = users.Find(r.SellerId);
            var buyer = users.Find(r.BuyerId);
            csv.Row(
                r.Id.ToString(), CsvBuilder.Time(r.CreatedAt), r.Status.ToString(), r.ItemName,
                seller?.SteamId, seller?.DisplayName, buyer?.SteamId, buyer?.DisplayName,
                r.Network?.ToString(), r.StablecoinType.ToString(), MonitoringFormat.Money(r.Price),
                MonitoringFormat.Money(r.CommissionAmount), MonitoringFormat.Money(r.TotalAmount),
                Time(r.AcceptedAt), Time(r.SellerReadyConfirmedAt), Time(r.PaymentReceivedAt),
                Time(r.ItemDeliveredAt), Time(r.CompletedAt), Time(r.CancelledAt), r.CancelReason);
        }
        return new MonitoringExport(csv.ToBytes(), rows.Count, truncated);
    }

    /// <summary>One line per step of a visit, dated by the step.</summary>
    private async Task<MonitoringExport> VisitsAsync(MonitoringPeriod period, CancellationToken ct)
    {
        var (rows, truncated) = Cut(await _db.Set<VisitEvent>().AsNoTracking()
            .Where(e => e.OccurredAt >= period.From && e.OccurredAt < period.To)
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
            .Take(MaxRows + 1)
            .Select(e => new
            {
                e.VisitId,
                e.OccurredAt,
                e.Kind,
                e.RouteKey,
                e.TransactionId,
                e.ActionKey,
                e.Detail,
                e.Visit.UserId,
                e.Visit.StartedAt,
                e.Visit.ReferrerHost,
                e.Visit.Device,
                e.Visit.DeviceType,
                e.Visit.CountryCode,
                e.Visit.Locale,
            })
            .ToListAsync(ct));
        var users = await MonitoringLookups.UsersAsync(_db, rows.Select(r => r.UserId), ct);

        var csv = new CsvBuilder().Row(
            "visitId", "visitStartedAt", "steamId", "displayName", "occurredAt", "kind", "routeKey", "transactionId",
            "actionKey", "detail", "referrerHost", "device", "deviceType", "countryCode", "locale");
        foreach (var r in rows)
        {
            var user = users.Find(r.UserId);
            csv.Row(
                r.VisitId.ToString(), CsvBuilder.Time(r.StartedAt), user?.SteamId, user?.DisplayName,
                CsvBuilder.Time(r.OccurredAt), r.Kind.ToString(), r.RouteKey, r.TransactionId?.ToString(),
                r.ActionKey, r.Detail, r.ReferrerHost, r.Device, r.DeviceType.ToString(), r.CountryCode, r.Locale);
        }
        return new MonitoringExport(csv.ToBytes(), rows.Count, truncated);
    }

    private static (IReadOnlyList<T> Rows, bool Truncated) Cut<T>(IReadOnlyList<T> rows) =>
        rows.Count > MaxRows ? (rows.Take(MaxRows).ToList(), true) : (rows, false);
}
