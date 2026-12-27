using Microsoft.EntityFrameworkCore;
using Skinora.API.Services.AdminMonitoring;
using Skinora.Disputes.Domain.Entities;
using Skinora.Fraud.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.Monitoring;

/// <summary>T172s — the numbers of <c>GET /admin/monitoring/overview</c> (07 §9.36).</summary>
[Trait("Category", "Integration")]
public class MonitoringOverviewServiceTests : MonitoringTestBase
{
    private async Task<OverviewResponse> GetAsync(MonitoringPeriod? period = null) =>
        await new MonitoringOverviewService(Context, Clock).GetAsync(period ?? LastDay, default);

    private static string? Value(OverviewResponse r, string key) => r.Kpis.Single(k => k.Key == key).Value;

    private static string? Before(OverviewResponse r, string key) => r.Kpis.Single(k => k.Key == key).PreviousValue;

    [Fact]
    public async Task Empty_IsZero_AndUndefinedIsNull()
    {
        var result = await GetAsync();

        Assert.Equal(
            [
                "VISITS", "VISITORS", "LOGINS", "USERS_LOGGED_IN", "REJECTED_LOGINS", "NEW_USERS",
                "TRANSACTIONS_CREATED", "TRANSACTIONS_COMPLETED", "TRANSACTIONS_CANCELLED", "COMPLETION_RATE",
                "COMPLETED_VOLUME", "AVERAGE_TRANSACTION_VALUE", "COMMISSION_REVENUE", "NETWORK_COST",
                "REFUNDED_AMOUNT", "DISPUTES_OPENED", "FLAGS_CREATED", "MEDIAN_COMPLETION_MINUTES",
            ],
            result.Kpis.Select(k => k.Key));
        string[] undefined = ["COMPLETION_RATE", "AVERAGE_TRANSACTION_VALUE", "MEDIAN_COMPLETION_MINUTES"];
        Assert.All(result.Kpis, k => Assert.Equal(undefined.Contains(k.Key) ? null : "0", k.Value));

        Assert.Equal(MonitoringBucket.HOUR, result.Bucket);
        Assert.Equal(25, result.Series.Count);
        Assert.All(result.Series, p => Assert.Equal((0, "0"), (p.TransactionsCreated, p.CompletedVolume)));
        Assert.Equal(6, result.TransactionFunnel.Count);
        Assert.Equal(5, result.StageDurations.Count);
        Assert.All(result.StageDurations, d => Assert.Equal((0, null, null), (d.SampleSize, d.MedianMinutes, d.P90Minutes)));
        Assert.Equal([BlockchainNetwork.TRON, BlockchainNetwork.ETHEREUM], result.Networks.Select(n => n.Network));
        Assert.Empty(result.StatusDistribution);
        Assert.Empty(result.Cancellations);
    }

    [Fact]
    public async Task Kpis_CountThisPeriod_AndThePreviousOne()
    {
        var seller = await UserAsync("Seller", Ago(3));
        var old = await UserAsync("Old", Ago(30));

        // This period: two completed (100 + 50, one on Ethereum), one cancelled, one refunded.
        var first = await TransactionAsync(seller, Ago(5), TransactionStatus.COMPLETED, t =>
        {
            t.Price = 100m; t.CommissionAmount = 2m; t.CompletedAt = Ago(3);
        });
        await TransactionAsync(seller, Ago(5), TransactionStatus.COMPLETED, t =>
        {
            t.Price = 50.5m; t.CommissionAmount = 1m; t.CompletedAt = Ago(1); t.Network = BlockchainNetwork.ETHEREUM;
        });
        await TransactionAsync(old, Ago(5), TransactionStatus.CANCELLED_TIMEOUT, t => t.CancelledAt = Ago(4));
        var refunded = await TransactionAsync(old, Ago(30), TransactionStatus.REFUNDED, t => t.CancelledAt = Ago(2));
        // Previous period: one completed; its row must not leak into this one.
        await TransactionAsync(old, Ago(40), TransactionStatus.COMPLETED, t =>
        {
            t.Price = 7m; t.CommissionAmount = 0.5m; t.CompletedAt = Ago(30);
        });
        // The upper bound is exclusive, the lower one inclusive.
        await TransactionAsync(old, Now, TransactionStatus.COMPLETED, t => { t.Price = 1000m; t.CompletedAt = Now; });
        await TransactionAsync(old, Ago(24));

        await LedgerAsync(first, BlockchainTransactionType.SELLER_PAYOUT, BlockchainTransactionStatus.CONFIRMED, Ago(2),
            b => { b.Amount = 98m; b.PlatformNetworkCostUsdt = 1.25m; });
        await LedgerAsync(refunded, BlockchainTransactionType.BUYER_REFUND, BlockchainTransactionStatus.CONFIRMED, Ago(2),
            b => { b.Amount = 47m; b.GasFee = 3m; b.PlatformNetworkCostUsdt = 0.5m; });
        await LedgerAsync(refunded, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, BlockchainTransactionStatus.FAILED, Ago(2),
            b => b.Amount = 500m);
        await LedgerAsync(refunded, BlockchainTransactionType.EXCESS_REFUND, BlockchainTransactionStatus.CONFIRMED, Ago(30),
            b => b.Amount = 9m);

        await AddAsync(
            Login(seller, Ago(3)), Login(seller, Ago(2)), Login(old, Ago(30)),
            Rejection(Ago(1)), Rejection(Ago(26)), Rejection(Ago(27)),
            NewVisit(Ago(3), seller, "a"), NewVisit(Ago(2), null, "a"), NewVisit(Ago(1), null, "b"),
            NewVisit(Ago(30), null, "c"),
            new Dispute
            {
                Id = Guid.NewGuid(),
                TransactionId = first.Id,
                OpenedByUserId = seller.Id,
                Type = DisputeType.PAYMENT,
                Status = DisputeStatus.OPEN,
            },
            new FraudFlag
            {
                Id = Guid.NewGuid(),
                UserId = seller.Id,
                Scope = FraudFlagScope.ACCOUNT_LEVEL,
                Type = FraudFlagType.MULTI_ACCOUNT,
                Details = "{}",
                Status = ReviewStatus.PENDING,
            });
        await StampAsync();

        var r = await GetAsync();

        Assert.Equal(("3", "1"), (Value(r, "VISITS"), Before(r, "VISITS")));
        Assert.Equal(("2", "1"), (Value(r, "VISITORS"), Before(r, "VISITORS")));
        Assert.Equal(("2", "1"), (Value(r, "LOGINS"), Before(r, "LOGINS")));
        Assert.Equal(("1", "1"), (Value(r, "USERS_LOGGED_IN"), Before(r, "USERS_LOGGED_IN")));
        Assert.Equal(("1", "2"), (Value(r, "REJECTED_LOGINS"), Before(r, "REJECTED_LOGINS")));
        Assert.Equal(("1", "1"), (Value(r, "NEW_USERS"), Before(r, "NEW_USERS")));
        Assert.Equal(("4", "2"), (Value(r, "TRANSACTIONS_CREATED"), Before(r, "TRANSACTIONS_CREATED")));
        Assert.Equal(("2", "1"), (Value(r, "TRANSACTIONS_COMPLETED"), Before(r, "TRANSACTIONS_COMPLETED")));
        Assert.Equal(("2", "0"), (Value(r, "TRANSACTIONS_CANCELLED"), Before(r, "TRANSACTIONS_CANCELLED")));
        Assert.Equal(("50", "100"), (Value(r, "COMPLETION_RATE"), Before(r, "COMPLETION_RATE")));
        Assert.Equal(("150.5", "7"), (Value(r, "COMPLETED_VOLUME"), Before(r, "COMPLETED_VOLUME")));
        Assert.Equal(("75.25", "7"), (Value(r, "AVERAGE_TRANSACTION_VALUE"), Before(r, "AVERAGE_TRANSACTION_VALUE")));
        Assert.Equal(("3", "0.5"), (Value(r, "COMMISSION_REVENUE"), Before(r, "COMMISSION_REVENUE")));
        Assert.Equal(("1.75", "0"), (Value(r, "NETWORK_COST"), Before(r, "NETWORK_COST")));
        // What the buyers received, not what was withheld or what failed.
        Assert.Equal(("47", "9"), (Value(r, "REFUNDED_AMOUNT"), Before(r, "REFUNDED_AMOUNT")));
        Assert.Equal(("1", "0"), (Value(r, "DISPUTES_OPENED"), Before(r, "DISPUTES_OPENED")));
        Assert.Equal(("1", "0"), (Value(r, "FLAGS_CREATED"), Before(r, "FLAGS_CREATED")));
        Assert.Equal(("180", "600"), (Value(r, "MEDIAN_COMPLETION_MINUTES"), Before(r, "MEDIAN_COMPLETION_MINUTES")));

        // The series is the same rows, spread over the hours.
        Assert.Equal(3, r.Series.Sum(p => p.Visits));
        Assert.Equal(2, r.Series.Sum(p => p.Logins));
        Assert.Equal(1, r.Series.Sum(p => p.RejectedLogins));
        Assert.Equal(1, r.Series.Sum(p => p.NewUsers));
        Assert.Equal(4, r.Series.Sum(p => p.TransactionsCreated));
        Assert.Equal(2, r.Series.Sum(p => p.TransactionsCancelled));
        Assert.Equal("100", r.Series.Single(p => p.BucketStart == Ago(3.5)).CompletedVolume);
        Assert.Equal("50.5", r.Series.Single(p => p.BucketStart == Ago(1.5)).CompletedVolume);

        Assert.Equal(new AcquisitionDto(2, 2, 1, 1, 2), r.Acquisition);
        Assert.Equal(
            [new(BlockchainNetwork.TRON, 1, "100"), new(BlockchainNetwork.ETHEREUM, 1, "50.5")], r.Networks);
        Assert.Equal(4, r.StatusDistribution.Single(s => s.Status == TransactionStatus.COMPLETED).Count);
    }

    [Fact]
    public async Task Funnel_EveryStage_EqualsNextPlusLostPlusInProgress()
    {
        var seller = await UserAsync("Seller");
        // Open at each stage.
        await TransactionAsync(seller, Ago(5));
        await TransactionAsync(seller, Ago(5), TransactionStatus.ACCEPTED, t => t.AcceptedAt = Ago(4));
        await TransactionAsync(seller, Ago(5), TransactionStatus.SELLER_CONFIRMED, t => t.SellerReadyConfirmedAt = Ago(4));
        await TransactionAsync(seller, Ago(5), TransactionStatus.PAYMENT_RECEIVED, t => t.PaymentReceivedAt = Ago(4));
        await TransactionAsync(seller, Ago(5), TransactionStatus.ITEM_DELIVERED, t => t.ItemDeliveredAt = Ago(4));
        await TransactionAsync(seller, Ago(5), TransactionStatus.COMPLETED, t => t.CompletedAt = Ago(4));
        // Closed, the furthest stage known from a stamp…
        await TransactionAsync(seller, Ago(5), TransactionStatus.CANCELLED_SELLER, t => t.CancelledAt = Ago(4));
        await TransactionAsync(seller, Ago(5), TransactionStatus.REFUNDED, t =>
        {
            t.PaymentReceivedAt = Ago(4); t.CancelledAt = Ago(3);
        });
        // …and from the history alone (the stamp is missing).
        var fromHistory = await TransactionAsync(
            seller, Ago(5), TransactionStatus.CANCELLED_TIMEOUT, t => t.CancelledAt = Ago(3));
        await HistoryAsync(fromHistory, TransactionStatus.CREATED, TransactionStatus.ACCEPTED, Ago(4));
        await HistoryAsync(fromHistory, TransactionStatus.ACCEPTED, TransactionStatus.CANCELLED_TIMEOUT, Ago(3));
        // Another cohort: created earlier, completed today.
        await TransactionAsync(seller, Ago(30), TransactionStatus.COMPLETED, t => t.CompletedAt = Ago(1));

        var result = await GetAsync();
        var funnel = result.TransactionFunnel;

        Assert.Equal(
            [
                new(TransactionStatus.CREATED, 9, 1, 1),
                new(TransactionStatus.ACCEPTED, 7, 1, 1),
                new(TransactionStatus.SELLER_CONFIRMED, 5, 0, 1),
                new(TransactionStatus.PAYMENT_RECEIVED, 4, 1, 1),
                new(TransactionStatus.ITEM_DELIVERED, 2, 0, 1),
                new(TransactionStatus.COMPLETED, 1, 0, 0),
            ],
            funnel);
        for (var i = 0; i < funnel.Count - 1; i++)
            Assert.Equal(funnel[i].Reached, funnel[i + 1].Reached + funnel[i].Lost + funnel[i].InProgress);

        Assert.Equal(
            [
                new(TransactionStatus.CANCELLED_TIMEOUT, TransactionStatus.ACCEPTED, 1),
                new(TransactionStatus.CANCELLED_SELLER, null, 1),
                new(TransactionStatus.REFUNDED, null, 1),
            ],
            result.Cancellations);
    }

    [Fact]
    public async Task Unfinished_MoneyRows_AndTheUpperBound_DoNotCount()
    {
        var seller = await UserAsync("Seller");
        // Dated like the finished ones, but the status says otherwise.
        var open = await TransactionAsync(seller, Ago(5), TransactionStatus.ITEM_DELIVERED, t =>
        {
            t.Price = 900m; t.CommissionAmount = 18m; t.CompletedAt = Ago(2);
        });
        await LedgerAsync(open, BlockchainTransactionType.BUYER_REFUND, BlockchainTransactionStatus.DETECTED, Ago(2),
            b => { b.Amount = 500m; b.PlatformNetworkCostUsdt = 4m; b.ConfirmedAt = Ago(2); });
        await AddAsync(NewVisit(Now));

        var r = await GetAsync();

        string[] zero =
        [
            "TRANSACTIONS_COMPLETED", "COMPLETED_VOLUME", "COMMISSION_REVENUE", "NETWORK_COST", "REFUNDED_AMOUNT",
            "VISITS", "VISITORS",
        ];
        Assert.All(zero, key => Assert.Equal((key, "0"), (key, Value(r, key))));
        Assert.All(r.Series, p => Assert.Equal((0, "0"), (p.Visits, p.CompletedVolume)));
    }

    [Theory]
    [InlineData(TransactionStatus.ACCEPTED)]
    [InlineData(TransactionStatus.SELLER_CONFIRMED)]
    [InlineData(TransactionStatus.PAYMENT_RECEIVED)]
    [InlineData(TransactionStatus.ITEM_DELIVERED)]
    public async Task Funnel_TakesAMissingStampFromTheHistory(TransactionStatus stage)
    {
        var seller = await UserAsync("Seller");
        var closed = await TransactionAsync(
            seller, Ago(5), TransactionStatus.CANCELLED_ADMIN, t => t.CancelledAt = Ago(3));
        await HistoryAsync(closed, TransactionStatus.CREATED, stage, Ago(4));

        var funnel = (await GetAsync()).TransactionFunnel;

        var reached = funnel.TakeWhile(f => f.Reached == 1).ToList();
        Assert.Equal(stage, reached[^1].Stage);
        Assert.Equal(1, reached[^1].Lost);
        Assert.All(funnel.Skip(reached.Count), f => Assert.Equal((0, 0), (f.Reached, f.Lost)));
    }

    [Fact]
    public async Task DayBuckets_FollowTheViewersMidnight()
    {
        var seller = await UserAsync("Seller");
        // 23:59 and 00:01 in Turkey; the same calendar day in UTC.
        var midnight = new DateTime(2026, 12, 20, 21, 0, 0, DateTimeKind.Utc);
        await TransactionAsync(seller, midnight.AddMinutes(-1));
        await TransactionAsync(seller, midnight);

        var week = new MonitoringPeriod(Now.AddDays(-9), Now, 180);
        var turkey = await GetAsync(week);
        var utc = await GetAsync(week with { TzOffsetMinutes = 0 });

        Assert.Equal(MonitoringBucket.DAY, turkey.Bucket);
        Assert.Equal(1, turkey.Series.Single(p => p.BucketStart == midnight.AddDays(-1)).TransactionsCreated);
        Assert.Equal(1, turkey.Series.Single(p => p.BucketStart == midnight).TransactionsCreated);
        Assert.Equal(2, utc.Series.Single(p => p.BucketStart == midnight.Date).TransactionsCreated);
        Assert.Equal(DateTimeKind.Utc, turkey.Series[0].BucketStart.Kind);
    }

    [Fact]
    public async Task StageDurations_AreDatedByTheEndOfTheStep()
    {
        var seller = await UserAsync("Seller");
        foreach (var minutes in new[] { 10, 20, 30, 40 })
        {
            await TransactionAsync(seller, Ago(30), TransactionStatus.SELLER_CONFIRMED, t =>
            {
                t.AcceptedAt = Ago(5);
                t.SellerReadyConfirmedAt = Ago(5).AddMinutes(minutes);
            });
        }

        var durations = (await GetAsync()).StageDurations;

        Assert.Equal(
            new StageDurationDto(TransactionStatus.ACCEPTED, TransactionStatus.SELLER_CONFIRMED, 4, 25, 37), durations[1]);
        Assert.Equal((4, 1500d), (durations[0].SampleSize, durations[0].MedianMinutes));
        Assert.Equal(0, durations[2].SampleSize);
    }

    /// <summary>Audited rows are stamped with the real clock on insert; move them into the tested day.</summary>
    [Fact]
    public async Task RefundsAndNetworkCosts_BelongToTheDayTheyWereConfirmed()
    {
        var seller = await UserAsync("Seller");
        var transaction = await TransactionAsync(seller, Ago(60), TransactionStatus.REFUNDED, t => t.CancelledAt = Ago(40));
        var row = await LedgerAsync(
            transaction, BlockchainTransactionType.BUYER_REFUND, BlockchainTransactionStatus.CONFIRMED, Ago(2),
            b => { b.Amount = 47m; b.PlatformNetworkCostUsdt = 0.5m; });
        await using (var db = CreateContext())
        {
            await db.Set<BlockchainTransaction>().Where(b => b.Id == row.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.CreatedAt, Ago(30)));
        }

        var r = await GetAsync();

        Assert.Equal(("47", "0"), (Value(r, "REFUNDED_AMOUNT"), Before(r, "REFUNDED_AMOUNT")));
        Assert.Equal(("0.5", "0"), (Value(r, "NETWORK_COST"), Before(r, "NETWORK_COST")));
    }

    [Fact]
    public async Task PreviousPeriod_IsAsLongAsTheChosenOne()
    {
        var seller = await UserAsync("Seller");
        foreach (var (hoursAgo, price) in new[] { (24, 1m), (24 * 8, 10m), (24 * 13, 100m), (24 * 15, 1000m) })
        {
            await TransactionAsync(seller, Ago(hoursAgo + 1), TransactionStatus.COMPLETED, t =>
            {
                t.Price = price; t.CompletedAt = Ago(hoursAgo);
            });
        }

        var r = await GetAsync(new MonitoringPeriod(Now.AddDays(-7), Now, 0));

        Assert.Equal(("1", "110"), (Value(r, "COMPLETED_VOLUME"), Before(r, "COMPLETED_VOLUME")));
    }

    private async Task StampAsync()
    {
        await using var db = CreateContext();
        await db.Set<Dispute>().ExecuteUpdateAsync(s => s.SetProperty(d => d.CreatedAt, Ago(2)));
        await db.Set<FraudFlag>().ExecuteUpdateAsync(s => s.SetProperty(f => f.CreatedAt, Ago(2)));
    }
}
