using Microsoft.EntityFrameworkCore;
using Skinora.Disputes.Domain.Entities;
using Skinora.Fraud.Domain.Entities;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Services.AdminMonitoring;

/// <summary><c>GET /admin/monitoring/overview</c> — 07 §9.36 (T172s).</summary>
public interface IMonitoringOverviewService
{
    Task<OverviewResponse> GetAsync(MonitoringPeriod period, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IMonitoringOverviewService"/>
/// <remarks>
/// Money and state definitions follow the counters that already exist: completed
/// = <c>COMPLETED</c> dated by <c>CompletedAt</c> (AD1), refunds and network cost
/// = the confirmed ledger rows AD38 adds up. Queries run one after the other:
/// one DbContext allows no concurrent readers.
/// </remarks>
public sealed class MonitoringOverviewService : IMonitoringOverviewService
{
    /// <summary>
    /// Most rows a median is computed from. Above it the newest rows are used
    /// and <c>sampleSize</c> says so (07 §9.36).
    /// </summary>
    public const int MaxDurationSamples = 20_000;

    private static readonly TransactionStatus[] Stages =
    [
        TransactionStatus.CREATED,
        TransactionStatus.ACCEPTED,
        TransactionStatus.SELLER_CONFIRMED,
        TransactionStatus.PAYMENT_RECEIVED,
        TransactionStatus.ITEM_DELIVERED,
        TransactionStatus.COMPLETED,
    ];

    private static readonly TransactionStatus[] Terminal = TransactionStatusSets.Terminal;
    private static readonly TransactionStatus[] Cancelled = TransactionStatusSets.Cancelled;
    private static readonly BlockchainTransactionType[] RefundTypes = RefundFeeLedger.RefundTypes;

    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;

    public MonitoringOverviewService(AppDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<OverviewResponse> GetAsync(MonitoringPeriod period, CancellationToken cancellationToken)
    {
        var previous = period.Previous;
        var current = await TotalsAsync(period, cancellationToken);
        var before = await TotalsAsync(previous, cancellationToken);

        return new OverviewResponse(
            new PeriodDto(period.From, period.To),
            new PeriodDto(previous.From, previous.To),
            period.Bucket,
            _clock.GetUtcNow().UtcDateTime,
            Kpis(current, before),
            await SeriesAsync(period, cancellationToken),
            new AcquisitionDto(
                current.Visitors,
                current.Logins,
                current.UsersLoggedIn,
                current.NewUsers,
                await CreatedIn(period).Select(t => t.SellerId).Distinct().CountAsync(cancellationToken)),
            await FunnelAsync(period, cancellationToken),
            await StageDurationsAsync(period, cancellationToken),
            await StatusDistributionAsync(cancellationToken),
            await CancellationsAsync(period, cancellationToken),
            await NetworksAsync(period, cancellationToken));
    }

    // ---------- building blocks ----------

    private IQueryable<Transaction> CreatedIn(MonitoringPeriod p) =>
        _db.Set<Transaction>().AsNoTracking()
            .Where(t => t.CreatedAt >= p.From && t.CreatedAt < p.To);

    private IQueryable<Transaction> CompletedIn(MonitoringPeriod p) =>
        _db.Set<Transaction>().AsNoTracking()
            .Where(t => t.Status == TransactionStatus.COMPLETED && t.CompletedAt >= p.From && t.CompletedAt < p.To);

    private IQueryable<Transaction> CancelledIn(MonitoringPeriod p) =>
        _db.Set<Transaction>().AsNoTracking()
            .Where(t => Cancelled.Contains(t.Status) && t.CancelledAt >= p.From && t.CancelledAt < p.To);

    private IQueryable<Visit> VisitsIn(MonitoringPeriod p) =>
        _db.Set<Visit>().AsNoTracking().Where(v => v.StartedAt >= p.From && v.StartedAt < p.To);

    // Deleted accounts still registered and logged in: the counts are history.
    private IQueryable<UserLoginLog> LoginsIn(MonitoringPeriod p) =>
        _db.Set<UserLoginLog>().AsNoTracking().IgnoreQueryFilters()
            .Where(l => l.CreatedAt >= p.From && l.CreatedAt < p.To);

    private IQueryable<LoginRejection> RejectionsIn(MonitoringPeriod p) =>
        _db.Set<LoginRejection>().AsNoTracking().Where(r => r.CreatedAt >= p.From && r.CreatedAt < p.To);

    private IQueryable<User> NewUsersIn(MonitoringPeriod p) =>
        _db.Set<User>().AsNoTracking().IgnoreQueryFilters()
            .Where(u => u.Id != SeedConstants.SystemUserId && u.CreatedAt >= p.From && u.CreatedAt < p.To);

    private IQueryable<BlockchainTransaction> ConfirmedIn(MonitoringPeriod p) =>
        _db.Set<BlockchainTransaction>().AsNoTracking().IgnoreQueryFilters()
            .Where(b => b.Status == BlockchainTransactionStatus.CONFIRMED
                && b.ConfirmedAt >= p.From && b.ConfirmedAt < p.To);

    // ---------- KPIs ----------

    private sealed record Totals(
        int Visits, int Visitors, int Logins, int UsersLoggedIn, int RejectedLogins, int NewUsers,
        int Created, int Completed, int CancelledCount, decimal Volume, decimal Commission,
        decimal NetworkCost, decimal Refunded, int Disputes, int Flags, double? MedianMinutes);

    private async Task<Totals> TotalsAsync(MonitoringPeriod p, CancellationToken ct)
    {
        var completed = CompletedIn(p);
        var durations = await DurationsAsync(
            completed.Select(t => new Span { From = t.CreatedAt, To = t.CompletedAt!.Value }), ct);

        return new Totals(
            Visits: await VisitsIn(p).CountAsync(ct),
            Visitors: await VisitsIn(p).Select(v => v.VisitorKey).Distinct().CountAsync(ct),
            Logins: await LoginsIn(p).CountAsync(ct),
            UsersLoggedIn: await LoginsIn(p).Select(l => l.UserId).Distinct().CountAsync(ct),
            RejectedLogins: await RejectionsIn(p).CountAsync(ct),
            NewUsers: await NewUsersIn(p).CountAsync(ct),
            Created: await CreatedIn(p).CountAsync(ct),
            Completed: await completed.CountAsync(ct),
            CancelledCount: await CancelledIn(p).CountAsync(ct),
            Volume: await completed.SumAsync(t => t.Price, ct),
            Commission: await completed.SumAsync(t => t.CommissionAmount, ct),
            NetworkCost: await ConfirmedIn(p).SumAsync(b => b.PlatformNetworkCostUsdt ?? 0m, ct),
            Refunded: await ConfirmedIn(p).Where(b => RefundTypes.Contains(b.Type)).SumAsync(b => b.Amount, ct),
            Disputes: await _db.Set<Dispute>().AsNoTracking()
                .CountAsync(d => d.CreatedAt >= p.From && d.CreatedAt < p.To, ct),
            Flags: await _db.Set<FraudFlag>().AsNoTracking()
                .CountAsync(f => f.CreatedAt >= p.From && f.CreatedAt < p.To, ct),
            MedianMinutes: MonitoringFormat.Percentile(durations, 0.5));
    }

    private static IReadOnlyList<KpiDto> Kpis(Totals now, Totals before)
    {
        KpiDto Kpi(string key, KpiUnit unit, Func<Totals, string?> value) => new(key, value(now), value(before), unit);
        KpiDto CountKpi(string key, Func<Totals, int> value) =>
            Kpi(key, KpiUnit.COUNT, t => MonitoringFormat.Count(value(t)));
        KpiDto MoneyKpi(string key, Func<Totals, decimal> value) =>
            Kpi(key, KpiUnit.USDT, t => MonitoringFormat.Money(value(t)));

        return
        [
            CountKpi("VISITS", t => t.Visits),
            CountKpi("VISITORS", t => t.Visitors),
            CountKpi("LOGINS", t => t.Logins),
            CountKpi("USERS_LOGGED_IN", t => t.UsersLoggedIn),
            CountKpi("REJECTED_LOGINS", t => t.RejectedLogins),
            CountKpi("NEW_USERS", t => t.NewUsers),
            CountKpi("TRANSACTIONS_CREATED", t => t.Created),
            CountKpi("TRANSACTIONS_COMPLETED", t => t.Completed),
            CountKpi("TRANSACTIONS_CANCELLED", t => t.CancelledCount),
            Kpi("COMPLETION_RATE", KpiUnit.PERCENT, t => MonitoringFormat.Rounded(
                t.Completed + t.CancelledCount == 0
                    ? null
                    : 100d * t.Completed / (t.Completed + t.CancelledCount))),
            MoneyKpi("COMPLETED_VOLUME", t => t.Volume),
            Kpi("AVERAGE_TRANSACTION_VALUE", KpiUnit.USDT, t =>
                t.Completed == 0 ? null : MonitoringFormat.Money(Math.Round(t.Volume / t.Completed, 2))),
            MoneyKpi("COMMISSION_REVENUE", t => t.Commission),
            MoneyKpi("NETWORK_COST", t => t.NetworkCost),
            MoneyKpi("REFUNDED_AMOUNT", t => t.Refunded),
            CountKpi("DISPUTES_OPENED", t => t.Disputes),
            CountKpi("FLAGS_CREATED", t => t.Flags),
            Kpi("MEDIAN_COMPLETION_MINUTES", KpiUnit.MINUTES, t => MonitoringFormat.Rounded(t.MedianMinutes)),
        ];
    }

    // ---------- series ----------

    private async Task<IReadOnlyList<OverviewSeriesPointDto>> SeriesAsync(MonitoringPeriod p, CancellationToken ct)
    {
        var visits = (await p.BucketRows(VisitsIn(p).Select(v => new TimedKey { At = v.StartedAt, Key = v.VisitorKey }))
            .GroupBy(r => r.Bucket)
            .Select(g => new { g.Key, Visits = g.Count(), Visitors = g.Select(x => x.Key).Distinct().Count() })
            .ToListAsync(ct)).ToDictionary(r => r.Key);
        var completed = (await p.BucketRows(
                CompletedIn(p).Select(t => new TimedKey { At = t.CompletedAt!.Value, Amount = t.Price }))
            .GroupBy(r => r.Bucket)
            .Select(g => new { g.Key, Count = g.Count(), Volume = g.Sum(x => x.Amount) })
            .ToListAsync(ct)).ToDictionary(r => r.Key);

        var logins = await p.CountByBucketAsync(LoginsIn(p).Select(l => l.CreatedAt), ct);
        var rejected = await p.CountByBucketAsync(RejectionsIn(p).Select(r => r.CreatedAt), ct);
        var users = await p.CountByBucketAsync(NewUsersIn(p).Select(u => u.CreatedAt), ct);
        var created = await p.CountByBucketAsync(CreatedIn(p).Select(t => t.CreatedAt), ct);
        var cancelled = await p.CountByBucketAsync(CancelledIn(p).Select(t => t.CancelledAt!.Value), ct);

        return p.BucketStarts().Select((start, i) => new OverviewSeriesPointDto(
            start,
            visits.GetValueOrDefault(i)?.Visits ?? 0,
            visits.GetValueOrDefault(i)?.Visitors ?? 0,
            logins.GetValueOrDefault(i),
            rejected.GetValueOrDefault(i),
            users.GetValueOrDefault(i),
            created.GetValueOrDefault(i),
            completed.GetValueOrDefault(i)?.Count ?? 0,
            cancelled.GetValueOrDefault(i),
            MonitoringFormat.Money(completed.GetValueOrDefault(i)?.Volume ?? 0m))).ToList();
    }

    // ---------- funnel ----------

    /// <summary>
    /// A cohort: the transactions CREATED in the range, by the furthest stage
    /// each one reached. A later stage implies the earlier ones, which is what
    /// makes <c>reached = next reached + lost + inProgress</c> hold. A stage
    /// whose timestamp is missing is taken from the history.
    /// </summary>
    private async Task<IReadOnlyList<FunnelStageDto>> FunnelAsync(MonitoringPeriod p, CancellationToken ct)
    {
        var groups = await CreatedIn(p)
            .Select(t => new
            {
                Closed = Terminal.Contains(t.Status),
                Stage =
                    t.Status == TransactionStatus.COMPLETED || t.CompletedAt != null
                        || t.History.Any(h => h.NewStatus == TransactionStatus.COMPLETED) ? 5
                    : t.Status == TransactionStatus.ITEM_DELIVERED || t.ItemDeliveredAt != null
                        || t.History.Any(h => h.NewStatus == TransactionStatus.ITEM_DELIVERED) ? 4
                    : t.Status == TransactionStatus.PAYMENT_RECEIVED || t.PaymentReceivedAt != null
                        || t.History.Any(h => h.NewStatus == TransactionStatus.PAYMENT_RECEIVED) ? 3
                    : t.Status == TransactionStatus.SELLER_CONFIRMED || t.SellerReadyConfirmedAt != null
                        || t.History.Any(h => h.NewStatus == TransactionStatus.SELLER_CONFIRMED) ? 2
                    : t.Status == TransactionStatus.ACCEPTED || t.AcceptedAt != null
                        || t.History.Any(h => h.NewStatus == TransactionStatus.ACCEPTED) ? 1
                    : 0,
            })
            .GroupBy(x => new { x.Stage, x.Closed })
            .Select(g => new { g.Key.Stage, g.Key.Closed, Count = g.Count() })
            .ToListAsync(ct);

        return Stages.Select((stage, i) =>
        {
            var isLast = i == Stages.Length - 1;
            return new FunnelStageDto(
                stage,
                Reached: groups.Where(g => g.Stage >= i).Sum(g => g.Count),
                Lost: isLast ? 0 : groups.Where(g => g.Stage == i && g.Closed).Sum(g => g.Count),
                InProgress: isLast ? 0 : groups.Where(g => g.Stage == i && !g.Closed).Sum(g => g.Count));
        }).ToList();
    }

    // ---------- durations ----------

    private sealed class Span
    {
        public DateTime From { get; set; }
        public DateTime To { get; set; }
    }

    private async Task<IReadOnlyList<StageDurationDto>> StageDurationsAsync(MonitoringPeriod p, CancellationToken ct)
    {
        var all = _db.Set<Transaction>().AsNoTracking();
        // Dated by the end of the step: "how long did the steps that finished in this range take".
        IQueryable<Span>[] steps =
        [
            all.Where(t => t.AcceptedAt >= p.From && t.AcceptedAt < p.To)
                .Select(t => new Span { From = t.CreatedAt, To = t.AcceptedAt!.Value }),
            all.Where(t => t.SellerReadyConfirmedAt >= p.From && t.SellerReadyConfirmedAt < p.To && t.AcceptedAt != null)
                .Select(t => new Span { From = t.AcceptedAt!.Value, To = t.SellerReadyConfirmedAt!.Value }),
            all.Where(t => t.PaymentReceivedAt >= p.From && t.PaymentReceivedAt < p.To && t.SellerReadyConfirmedAt != null)
                .Select(t => new Span { From = t.SellerReadyConfirmedAt!.Value, To = t.PaymentReceivedAt!.Value }),
            all.Where(t => t.ItemDeliveredAt >= p.From && t.ItemDeliveredAt < p.To && t.PaymentReceivedAt != null)
                .Select(t => new Span { From = t.PaymentReceivedAt!.Value, To = t.ItemDeliveredAt!.Value }),
            all.Where(t => t.CompletedAt >= p.From && t.CompletedAt < p.To && t.ItemDeliveredAt != null)
                .Select(t => new Span { From = t.ItemDeliveredAt!.Value, To = t.CompletedAt!.Value }),
        ];

        var result = new List<StageDurationDto>();
        for (var i = 0; i < steps.Length; i++)
        {
            var minutes = await DurationsAsync(steps[i], ct);
            result.Add(new StageDurationDto(
                Stages[i], Stages[i + 1], minutes.Count,
                Round(MonitoringFormat.Percentile(minutes, 0.5)),
                Round(MonitoringFormat.Percentile(minutes, 0.9))));
        }
        return result;
    }

    /// <summary>Ascending minutes of at most <see cref="MaxDurationSamples"/> newest spans.</summary>
    private static async Task<IReadOnlyList<double>> DurationsAsync(IQueryable<Span> spans, CancellationToken ct)
    {
        var rows = await spans.OrderByDescending(s => s.To).Take(MaxDurationSamples).ToListAsync(ct);
        return rows.Select(s => (s.To - s.From).TotalMinutes).Where(m => m >= 0).Order().ToList();
    }

    private static double? Round(double? minutes) =>
        minutes is { } m ? Math.Round(m, 1, MidpointRounding.AwayFromZero) : null;

    // ---------- distributions ----------

    private async Task<IReadOnlyList<StatusCountDto>> StatusDistributionAsync(CancellationToken ct)
    {
        var rows = await _db.Set<Transaction>().AsNoTracking()
            .GroupBy(t => t.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return rows.OrderBy(r => r.Key).Select(r => new StatusCountDto(r.Key, r.Count)).ToList();
    }

    private async Task<IReadOnlyList<CancellationDto>> CancellationsAsync(MonitoringPeriod p, CancellationToken ct)
    {
        var rows = await CancelledIn(p)
            .Select(t => new
            {
                t.Status,
                Stage = t.History
                    .Where(h => h.NewStatus == t.Status)
                    .OrderByDescending(h => h.Id)
                    .Select(h => h.PreviousStatus)
                    .FirstOrDefault(),
            })
            .GroupBy(x => new { x.Status, x.Stage })
            .Select(g => new { g.Key.Status, g.Key.Stage, Count = g.Count() })
            .ToListAsync(ct);
        return rows.OrderByDescending(r => r.Count).ThenBy(r => r.Status).ThenBy(r => r.Stage)
            .Select(r => new CancellationDto(r.Status, r.Stage, r.Count)).ToList();
    }

    private async Task<IReadOnlyList<NetworkVolumeDto>> NetworksAsync(MonitoringPeriod p, CancellationToken ct)
    {
        var rows = await CompletedIn(p)
            .Where(t => t.Network != null)
            .GroupBy(t => t.Network!.Value)
            .Select(g => new { g.Key, Count = g.Count(), Volume = g.Sum(t => t.Price) })
            .ToListAsync(ct);
        return Enum.GetValues<BlockchainNetwork>().Select(network =>
        {
            var row = rows.FirstOrDefault(r => r.Key == network);
            return new NetworkVolumeDto(network, row?.Count ?? 0, MonitoringFormat.Money(row?.Volume ?? 0m));
        }).ToList();
    }
}
