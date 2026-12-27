using System.Text;
using Microsoft.EntityFrameworkCore;
using Skinora.Disputes.Application.Disputes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using Skinora.API.Monitoring;
using Skinora.API.Services.AdminMonitoring;
using Skinora.Disputes.Domain.Entities;
using Skinora.Fraud.Domain.Entities;
using Skinora.Notifications.Domain.Entities;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Reconciliation;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using StackExchange.Redis;

namespace Skinora.API.Tests.Integration.Monitoring;

/// <summary>T172s — <c>/admin/monitoring/attention</c>, <c>/system</c> and <c>/export</c> (07 §9.36).</summary>
[Trait("Category", "Integration")]
public class MonitoringStatusAndExportServiceTests : MonitoringTestBase
{
    private readonly PlatformHealthMonitorState _health = new();
    private readonly Mock<IConnectionMultiplexer> _redis = new();
    private PrometheusReconciliationRunObserver? _reconciliation;

    private PrometheusReconciliationRunObserver Reconciliation => _reconciliation ??= new(Clock);

    private MonitoringStatusService Status(bool withRedis = true)
    {
        var services = new ServiceCollection();
        if (withRedis) services.AddSingleton(_redis.Object);
        return new MonitoringStatusService(
            Context, new ActiveDisputeReader(Context), _health, Reconciliation,
            new PrometheusDatabaseStorageObserver(Options.Create(new DatabaseStorageMonitorOptions()), Clock),
            services.BuildServiceProvider(), Clock);
    }

    public MonitoringStatusAndExportServiceTests() => _redis.Setup(r => r.IsConnected).Returns(true);

    // ---------- attention ----------

    [Fact]
    public async Task Attention_Empty_WhenNothingIsWrong()
    {
        await TransactionAsync(await UserAsync("Seller"), Ago(1), TransactionStatus.CREATED, t => t.AcceptDeadline = Now.AddHours(1));

        Assert.Empty((await Status().AttentionAsync(default)).Items);
    }

    [Fact]
    public async Task Attention_ListsEveryKindOfProblem()
    {
        var seller = await UserAsync("Seller");
        var admin = await UserAsync("Admin");

        for (var i = 0; i < 3; i++) _health.Record(PlatformComponents.Steam, false, 3, Ago(1).AddMinutes(i));
        _health.Record(PlatformComponents.BlockchainTron, false, 3, Ago(1)); // one failure is not an outage
        Reconciliation.Report(BlockchainNetwork.TRON, true);
        Reconciliation.ReportMismatches(BlockchainNetwork.TRON, ReconciliationScope.HotWallet, 2);
        Reconciliation.Report(BlockchainNetwork.ETHEREUM, true);
        Reconciliation.ReportMismatches(BlockchainNetwork.ETHEREUM, ReconciliationScope.HotWallet, 0);

        var delivered = await TransactionAsync(seller, Ago(50), TransactionStatus.ITEM_DELIVERED,
            t => { t.ItemDeliveredAt = Ago(40); t.SettlementEscalatedAt = Ago(20); });
        await LedgerAsync(delivered, BlockchainTransactionType.SELLER_PAYOUT, BlockchainTransactionStatus.PENDING, Ago(6));
        await LedgerAsync(delivered, BlockchainTransactionType.EXCESS_REFUND, BlockchainTransactionStatus.PENDING, Ago(5),
            b => { b.ApprovedAt = Ago(4); b.ApprovedByAdminId = admin.Id; });
        await LedgerAsync(delivered, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, BlockchainTransactionStatus.FAILED, Ago(7));
        // Failed once, then the same transfer went through.
        await LedgerAsync(delivered, BlockchainTransactionType.LATE_PAYMENT_REFUND, BlockchainTransactionStatus.FAILED, Ago(9));
        await LedgerAsync(delivered, BlockchainTransactionType.LATE_PAYMENT_REFUND, BlockchainTransactionStatus.CONFIRMED, Ago(8));

        var held = await TransactionAsync(seller, Ago(50), TransactionStatus.CREATED, t =>
        {
            t.AcceptDeadline = Ago(10); // overdue, but its clock is stopped
            t.IsOnHold = true; t.EmergencyHoldAt = Ago(12); t.EmergencyHoldReason = "x"; t.EmergencyHoldByAdminId = admin.Id;
            t.TimeoutFrozenAt = Ago(12); t.TimeoutFreezeReason = TimeoutFreezeReason.EMERGENCY_HOLD; t.TimeoutRemainingSeconds = 1;
        });
        var overdue = await TransactionAsync(seller, Ago(50), TransactionStatus.PAYMENT_RECEIVED, t =>
        {
            t.PaymentDeadline = Ago(30); t.DeliveryDeadline = Now.AddMinutes(-16);
        });
        await TransactionAsync(seller, Ago(50), TransactionStatus.ACCEPTED, t => t.SellerConfirmDeadline = Now.AddMinutes(-14));
        await TransactionAsync(seller, Ago(50), TransactionStatus.SELLER_CONFIRMED,
            t => { t.AcceptDeadline = Ago(40); t.PaymentDeadline = Now.AddHours(1); }); // an old deadline that was met

        var notification = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = seller.Id,
            Type = NotificationType.TRANSACTION_COMPLETED,
            Title = "t",
            Body = "b",
        };
        await AddAsync(
            new Dispute
            {
                Id = Guid.NewGuid(),
                TransactionId = overdue.Id, // T172t — an open dispute on `delivered` would block its payout
                OpenedByUserId = seller.Id,
                Type = DisputeType.PAYMENT,
                Status = DisputeStatus.ESCALATED,
            },
            new FraudFlag
            {
                Id = Guid.NewGuid(),
                UserId = seller.Id,
                Scope = FraudFlagScope.ACCOUNT_LEVEL,
                Type = FraudFlagType.HIGH_VOLUME,
                Details = "{}",
                Status = ReviewStatus.PENDING,
            },
            notification);
        await AddAsync(new NotificationDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = notification.Id,
            Channel = NotificationChannel.TELEGRAM,
            TargetExternalId = "5551234",
            Status = DeliveryStatus.FAILED,
            LastError = "x",
        });
        await using (var db = CreateContext())
            await db.Set<NotificationDelivery>().ExecuteUpdateAsync(s => s.SetProperty(d => d.UpdatedAt, Ago(3)));
        await AddAsync([.. Enumerable.Range(0, 10).Select(i => (object)Rejection(Now.AddMinutes(-i), ip: "10.0.0.66"))]);
        await AddAsync([.. Enumerable.Range(0, 9).Select(i => (object)Rejection(Now.AddMinutes(-i), ip: "10.0.0.67"))]);
        await AddAsync(Rejection(Ago(2), ip: "10.0.0.67")); // outside the hour

        var items = (await Status().AttentionAsync(default)).Items;

        Assert.Equal(
            [
                "COMPONENT_OUTAGE", "RECONCILIATION_MISMATCH", "PAYOUT_AWAITING_APPROVAL", "OUTBOUND_FAILED",
                "SETTLEMENT_AWAITING_ADMIN", "DISPUTE_ESCALATED", "FLAG_PENDING", "TRANSACTION_OVERDUE",
                "TRANSACTION_ON_HOLD", "NOTIFICATION_FAILED", "LOGIN_REJECTION_SPIKE",
            ],
            items.Select(i => i.Key));
        Assert.All(items, i => Assert.Equal(1, i.Count));
        AttentionSampleDto Sample(string key) => Assert.Single(items.Single(i => i.Key == key).Samples);

        Assert.Equal(new(null, "STEAM", Ago(1)), Sample("COMPONENT_OUTAGE"));
        Assert.Equal(new(null, "TRON", Now), Sample("RECONCILIATION_MISMATCH"));
        Assert.Equal(new(delivered.Id, "AK-47 | Redline", Ago(6)), Sample("PAYOUT_AWAITING_APPROVAL"));
        Assert.Equal(new(delivered.Id, "AK-47 | Redline", Ago(7)), Sample("OUTBOUND_FAILED"));
        Assert.Equal(new(delivered.Id, "AK-47 | Redline", Ago(20)), Sample("SETTLEMENT_AWAITING_ADMIN"));
        Assert.Equal("Seller", Sample("FLAG_PENDING").Label);
        Assert.Equal(new(overdue.Id, "AK-47 | Redline", Now.AddMinutes(-16)), Sample("TRANSACTION_OVERDUE"));
        Assert.Equal(held.Id, Sample("TRANSACTION_ON_HOLD").TransactionId);
        Assert.Equal(new(null, "TELEGRAM", Ago(3)), Sample("NOTIFICATION_FAILED"));
        Assert.Equal(new(null, "10.0.0.66", Now.AddMinutes(-9)), Sample("LOGIN_REJECTION_SPIKE"));
    }

    [Fact]
    public async Task Attention_ShowsAtMostFiveSamples_OldestFirst()
    {
        var seller = await UserAsync("Seller");
        for (var i = 1; i <= 7; i++)
            await TransactionAsync(seller, Ago(50), TransactionStatus.CREATED, t => t.AcceptDeadline = Ago(i));

        var item = Assert.Single((await Status().AttentionAsync(default)).Items);

        Assert.Equal((7, Ago(7)), (item.Count, item.OldestAt));
        Assert.Equal([Ago(7), Ago(6), Ago(5), Ago(4), Ago(3)], item.Samples.Select(s => s.At!.Value));
    }

    /// <summary>T172t — a payout closed for a refund is no failed transfer, and a blocked row asks nothing of the admin.</summary>
    [Fact]
    public async Task Attention_And_System_LeaveOutTheClosedAndTheBlockedPayout()
    {
        var seller = await UserAsync("Seller");
        var refunded = await TransactionAsync(seller, Ago(5), TransactionStatus.REFUNDED, t => (t.CancelledBy, t.CancelReason, t.CancelledAt) = (CancelledByType.ADMIN, "refund", Ago(2)));
        await LedgerAsync(refunded, BlockchainTransactionType.SELLER_PAYOUT, BlockchainTransactionStatus.FAILED, Ago(2),
            b => b.ErrorMessage = PayoutRefundExclusivity.SupersededPayoutCode + ": closed");
        var disputed = await TransactionAsync(
            seller, Ago(5), TransactionStatus.ITEM_DELIVERED, t => t.HasActiveDispute = true);
        await LedgerAsync(disputed, BlockchainTransactionType.SELLER_PAYOUT, BlockchainTransactionStatus.PENDING, Ago(1));

        Assert.Empty((await Status().AttentionAsync(default)).Items);
        var tron = (await Status().SystemAsync(default)).Outbound[0];
        Assert.Equal((0, 0), (tron.Failed, tron.AwaitingApproval));

        await using (var db = CreateContext())
        {
            await db.Set<Transaction>().Where(t => t.Id == disputed.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.HasActiveDispute, false));
        }

        Assert.Equal("PAYOUT_AWAITING_APPROVAL", Assert.Single((await Status().AttentionAsync(default)).Items).Key);
    }

    [Fact]
    public async Task Attention_NothingAwaitsApproval_WhenSendingIsAutomatic()
    {
        var transaction = await TransactionAsync(await UserAsync("Seller"), Ago(5));
        await LedgerAsync(transaction, BlockchainTransactionType.SELLER_PAYOUT, BlockchainTransactionStatus.PENDING, Ago(1));
        Assert.Equal("PAYOUT_AWAITING_APPROVAL", Assert.Single((await Status().AttentionAsync(default)).Items).Key);

        await using (var db = CreateContext())
        {
            await db.Set<SystemSetting>().Where(s => s.Key == OutboundApprovalGate.AutoSendKey)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, "true"));
        }

        Assert.Empty((await Status().AttentionAsync(default)).Items);
        var tron = (await Status().SystemAsync(default)).Outbound[0];
        Assert.Equal((1, 0), (tron.Pending, tron.AwaitingApproval));
    }

    [Fact]
    public async Task Attention_AfterARestart_ReadsMismatchesFromTheAuditLog()
    {
        AuditLog Mismatch(string address, DateTime at) => new()
        {
            ActorType = ActorType.SYSTEM,
            ActorId = Skinora.Shared.Domain.Seed.SeedConstants.SystemUserId,
            Action = AuditAction.RECONCILIATION_MISMATCH,
            EntityType = "HotWallet",
            EntityId = address,
            CreatedAt = at,
        };
        await AddAsync(Mismatch("wallet-1", Ago(20)), Mismatch("wallet-1", Ago(10)), Mismatch("wallet-2", Ago(26)));

        var item = Assert.Single((await Status().AttentionAsync(default)).Items);
        Assert.Equal(("RECONCILIATION_MISMATCH", 1), (item.Key, item.Count));
        Assert.Equal(new(null, "wallet-1", Ago(20)), Assert.Single(item.Samples));

        // A round since the restart found the books equal: that is the newer truth.
        Reconciliation.Report(BlockchainNetwork.TRON, true);
        Reconciliation.ReportMismatches(BlockchainNetwork.TRON, ReconciliationScope.HotWallet, 0);
        Assert.Empty((await Status().AttentionAsync(default)).Items);
    }

    // ---------- system ----------

    [Fact]
    public async Task System_WithNothingKnown_SaysUnknown()
    {
        var system = await Status(withRedis: false).SystemAsync(default);

        Assert.Equal(
            [
                new("DATABASE", ComponentStatus.UP, Now, null), new("REDIS", ComponentStatus.UNKNOWN, null, null),
                new("STEAM", ComponentStatus.UNKNOWN, null, null),
                new("BLOCKCHAIN_TRON", ComponentStatus.UNKNOWN, null, null),
                new("BLOCKCHAIN_ETHEREUM", ComponentStatus.UNKNOWN, null, null),
            ],
            system.Components);
        Assert.Equal(
            [new(BlockchainNetwork.TRON, 0, 0, 0, null), new(BlockchainNetwork.ETHEREUM, 0, 0, 0, null)], system.Outbound);
        Assert.Equal(
            [new(BlockchainNetwork.TRON, null, null, null), new(BlockchainNetwork.ETHEREUM, null, null, null)],
            system.Reconciliation);
        Assert.All(system.Notifications, n => Assert.Equal((0, 0, 0), (n.Sent, n.Failed, n.Pending)));
        Assert.Null(system.Database);
        Assert.NotNull(system.Heartbeat); // seeded row
    }

    [Fact]
    public async Task System_ReportsWhatTheProbesAndQueuesLeft()
    {
        _redis.Setup(r => r.IsConnected).Returns(false);
        _health.Record(PlatformComponents.Steam, true, 3, Ago(0.1));
        _health.Record(PlatformComponents.BlockchainTron, false, 3, Ago(0.2));
        for (var i = 0; i < 3; i++) _health.Record(PlatformComponents.BlockchainEthereum, false, 3, Ago(0.3));
        Reconciliation.ReportMismatches(BlockchainNetwork.TRON, ReconciliationScope.HotWallet, 1);
        Reconciliation.ReportMismatches(BlockchainNetwork.TRON, ReconciliationScope.DepositAddress, 2);
        Reconciliation.Report(BlockchainNetwork.TRON, false);

        var user = await UserAsync("Seller");
        var transaction = await TransactionAsync(user, Ago(50));
        await LedgerAsync(transaction, BlockchainTransactionType.SELLER_PAYOUT, BlockchainTransactionStatus.PENDING, Ago(2));
        await LedgerAsync(transaction, BlockchainTransactionType.SWEEP, BlockchainTransactionStatus.PENDING, Ago(3));
        await LedgerAsync(transaction, BlockchainTransactionType.EXCESS_REFUND, BlockchainTransactionStatus.FAILED, Ago(4));
        // Money coming in is not in the sending queue.
        await LedgerAsync(await TransactionAsync(user, Ago(50)),
            BlockchainTransactionType.BUYER_PAYMENT, BlockchainTransactionStatus.PENDING, Ago(9));

        async Task DeliveryAsync(DeliveryStatus status, DateTime at)
        {
            var notification = new Notification
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                Type = NotificationType.TRANSACTION_COMPLETED,
                Title = "t",
                Body = "b",
            };
            var delivery = new NotificationDelivery
            {
                Id = Guid.NewGuid(),
                NotificationId = notification.Id,
                Channel = NotificationChannel.EMAIL,
                TargetExternalId = "a@b.c",
                Status = status,
                LastError = "x",
                SentAt = status == DeliveryStatus.SENT ? at : null,
            };
            await AddAsync(notification);
            await AddAsync(delivery);
            await using var db = CreateContext();
            await db.Set<NotificationDelivery>().Where(d => d.Id == delivery.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.UpdatedAt, at));
        }
        await DeliveryAsync(DeliveryStatus.SENT, Ago(1));
        await DeliveryAsync(DeliveryStatus.SENT, Ago(25));
        await DeliveryAsync(DeliveryStatus.FAILED, Ago(1));
        await DeliveryAsync(DeliveryStatus.FAILED, Ago(25));
        await DeliveryAsync(DeliveryStatus.PENDING, Ago(25));
        await DeliveryAsync(DeliveryStatus.DEFERRED, Ago(1));

        var system = await Status().SystemAsync(default);

        Assert.Equal(
            [
                new("DATABASE", ComponentStatus.UP, Now, null), new("REDIS", ComponentStatus.DOWN, Now, null),
                new("STEAM", ComponentStatus.UP, Ago(0.1), null),
                new("BLOCKCHAIN_TRON", ComponentStatus.DOWN, Ago(0.2), "PROBE_FAILED"),
                new("BLOCKCHAIN_ETHEREUM", ComponentStatus.DOWN, Ago(0.3), "OUTAGE"),
            ],
            system.Components);
        Assert.Equal(new(BlockchainNetwork.TRON, 2, 1, 1, Ago(3)), system.Outbound[0]);
        Assert.Equal(new(BlockchainNetwork.TRON, Now, false, 3), system.Reconciliation[0]);
        Assert.Equal(new(NotificationChannel.EMAIL, 1, 1, 2), system.Notifications.Single(n => n.Channel == NotificationChannel.EMAIL));
    }

    // ---------- export ----------

    private async Task<(string[] Lines, MonitoringExport Export)> ExportAsync(MonitoringDataset dataset)
    {
        var export = await new MonitoringExportService(
                Context, new MonitoringActivityService(Context), new MonitoringLoginsService(Context))
            .ExportAsync(dataset, LastDay, default);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, export.Content[..3]);
        return (Encoding.UTF8.GetString(export.Content[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries), export);
    }

    [Theory]
    [InlineData(MonitoringDataset.ACTIVITY)]
    [InlineData(MonitoringDataset.LOGINS)]
    [InlineData(MonitoringDataset.TRANSACTIONS)]
    [InlineData(MonitoringDataset.VISITS)]
    public async Task Export_Empty_IsTheHeaderAlone(MonitoringDataset dataset)
    {
        var (lines, export) = await ExportAsync(dataset);

        Assert.Single(lines);
        Assert.Equal((0, false), (export.RowCount, export.Truncated));
    }

    [Fact]
    public async Task Export_EveryDataset_NeutralisesNamesFromOutside()
    {
        var evil = await UserAsync("=cmd|'/c calc'!A1");
        var transaction = await TransactionAsync(evil, Ago(2), configure: t => t.ItemName = "@SUM(1,2)");
        var visit = NewVisit(Ago(1), evil);
        await AddAsync(Login(evil, Ago(1)), visit);
        await AddAsync(Step(visit, 0, VisitEventKind.PAGE_VIEW, transactionId: transaction.Id));

        foreach (var dataset in Enum.GetValues<MonitoringDataset>())
        {
            var (lines, export) = await ExportAsync(dataset);
            Assert.Equal(lines.Length - 1, export.RowCount);
            Assert.Contains(lines, l => l.Contains(",'=cmd|", StringComparison.Ordinal));
            Assert.All(lines, l => Assert.DoesNotContain(",=cmd", l));
        }
        var steps = (await ExportAsync(MonitoringDataset.VISITS)).Lines; // no cell with a comma of its own
        Assert.Equal(steps[0].Split(',').Length, steps[1].Split(',').Length);
        Assert.Contains("\"'@SUM(1,2)\"", (await ExportAsync(MonitoringDataset.TRANSACTIONS)).Lines[1]);
    }

    [Theory]
    [InlineData(MonitoringDataset.LOGINS)]
    [InlineData(MonitoringDataset.ACTIVITY)]
    public async Task Export_StopsAtTenThousandRows_AndSaysSo(MonitoringDataset dataset)
    {
        var user = await UserAsync("User");
        await AddAsync([.. Enumerable.Range(0, 10_000).Select(i => (object)Login(user, Ago(1).AddTicks(i % 7)))]);
        Assert.Equal((10_000, false), Summary(await ExportAsync(dataset)));

        await AddAsync(Login(user, Ago(2)));
        Assert.Equal((10_000, true), Summary(await ExportAsync(dataset)));

        static (int, bool) Summary((string[] Lines, MonitoringExport Export) result)
        {
            Assert.Equal(10_001, result.Lines.Length);
            return (result.Export.RowCount, result.Export.Truncated);
        }
    }
}
