using Microsoft.EntityFrameworkCore;
using Skinora.API.Services.AdminMonitoring;
using Skinora.Disputes.Domain.Entities;
using Skinora.Fraud.Domain.Entities;
using Skinora.Notifications.Domain.Entities;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Monitoring;

/// <summary>T172s — <c>GET /admin/monitoring/activity</c> (07 §9.36).</summary>
[Trait("Category", "Integration")]
public class MonitoringActivityServiceTests : MonitoringTestBase
{
    private static ActivityQuery Query(
        IReadOnlyCollection<ActivityType>? types = null, string? steamId = null, Guid? transactionId = null,
        ActivityCursor? cursor = null, int pageSize = 50) =>
        new(LastDay, types ?? [], steamId, transactionId, cursor, pageSize);

    private async Task<ActivityResponse> ListAsync(ActivityQuery? query = null) =>
        await new MonitoringActivityService(Context).ListAsync(query ?? Query(), default);

    [Fact]
    public async Task Empty_HasNoItemsAndNoCursor()
    {
        var result = await ListAsync();

        Assert.Empty(result.Items);
        Assert.Null(result.NextCursor);
    }

    [Fact]
    public async Task EveryType_IsShown_WithItsDataAndPeople()
    {
        var (seller, buyer, admin, transaction, visit) = await SeedOneOfEachAsync();

        var result = await ListAsync();
        ActivityItemDto Item(ActivityType type) => Assert.Single(result.Items, i => i.Type == type);

        Assert.Equal(Enum.GetValues<ActivityType>().Order(), result.Items.Select(i => i.Type).Order());
        Assert.Equal(result.Items.Select(i => i.OccurredAt).OrderDescending(), result.Items.Select(i => i.OccurredAt));
        Assert.All(result.Items, i => Assert.StartsWith($"{i.Type}-", i.Id));
        Assert.All(result.Items, i => Assert.Equal(DateTimeKind.Utc, i.OccurredAt.Kind));

        var sellerDto = new MonitoringUserDto(seller.SteamId, "Seller");
        var buyerDto = new MonitoringUserDto(buyer.SteamId, "Buyer");

        var login = Item(ActivityType.LOGIN);
        Assert.Equal((sellerDto, ActorType.USER, ActivitySeverity.INFO), (login.User, login.ActorType, login.Severity));
        AssertData(login, ("ipAddress", "10.0.0.1"), ("countryCode", "TR"), ("device", "Chrome · Windows"), ("isVpn", "true"));

        var rejected = Item(ActivityType.LOGIN_REJECTED);
        Assert.Equal((null, ActivitySeverity.CRITICAL), (rejected.User, rejected.Severity));
        AssertData(rejected, ("reason", "SANCTIONS_MATCH"), ("ipAddress", "10.0.0.9"), ("countryCode", null), ("detail", null));

        Assert.Equal("Newcomer", Item(ActivityType.USER_REGISTERED).User!.DisplayName);

        var status = Item(ActivityType.TRANSACTION_STATUS);
        Assert.Equal(
            (buyerDto, ActorType.USER, transaction.Id, "AK-47 | Redline"),
            (status.User, status.ActorType, status.TransactionId, status.TransactionItemName));
        AssertData(status, ("previousStatus", "CREATED"), ("newStatus", "ACCEPTED"), ("trigger", "Test"), ("price", "50"));

        var payment = Item(ActivityType.PAYMENT_MOVEMENT);
        Assert.Equal((sellerDto, ActivitySeverity.CRITICAL), (payment.User, payment.Severity));
        AssertData(payment, ("movementType", "SELLER_PAYOUT"), ("status", "FAILED"), ("network", "TRON"),
            ("token", "USDT"), ("amount", "10"), ("txHash", null));

        var opened = Item(ActivityType.DISPUTE_OPENED);
        Assert.Equal((buyerDto, ActorType.USER, ActivitySeverity.WARNING), (opened.User, opened.ActorType, opened.Severity));
        AssertData(opened, ("disputeType", "PAYMENT"), ("status", "RESOLVED_FOR_SELLER"));
        Assert.Equal(ActorType.ADMIN, Item(ActivityType.DISPUTE_RESOLVED).ActorType);

        AssertData(Item(ActivityType.FLAG_CREATED),
            ("flagType", "HIGH_VOLUME"), ("status", "APPROVED"), ("scope", "ACCOUNT_LEVEL"));
        Assert.Equal(ActorType.ADMIN, Item(ActivityType.FLAG_REVIEWED).ActorType);

        var action = Item(ActivityType.ADMIN_ACTION);
        Assert.Equal("Admin", action.User!.DisplayName);
        Assert.Equal(transaction.Id, action.TransactionId);
        // The changed values stay in the audit log.
        AssertData(action, ("action", "EMERGENCY_HOLD_APPLIED"), ("category", "ADMIN_ACTION"));

        var notification = Item(ActivityType.NOTIFICATION_FAILED);
        Assert.Equal(sellerDto, notification.User);
        AssertData(notification, ("channel", "EMAIL"), ("error", "Invalid to: ***"));

        var started = Item(ActivityType.VISIT_STARTED);
        AssertData(started, ("entryRouteKey", "/"), ("referrerHost", "google.com"), ("device", "Chrome · Windows"),
            ("countryCode", "TR"), ("visitId", visit.Id.ToString()));
    }

    [Fact]
    public async Task Filters_ByTypeUserAndTransaction()
    {
        var (seller, buyer, _, transaction, _) = await SeedOneOfEachAsync();

        var types = await ListAsync(Query([ActivityType.LOGIN, ActivityType.ADMIN_ACTION]));
        Assert.Equal([ActivityType.LOGIN, ActivityType.ADMIN_ACTION], types.Items.Select(i => i.Type).Order());

        // The buyer is a party to the transaction, opened the dispute, and did nothing else.
        var ofBuyer = await ListAsync(Query(steamId: buyer.SteamId));
        Assert.Equal(
            [
                ActivityType.TRANSACTION_STATUS, ActivityType.PAYMENT_MOVEMENT,
                ActivityType.DISPUTE_OPENED, ActivityType.DISPUTE_RESOLVED,
            ],
            ofBuyer.Items.Select(i => i.Type).Order());

        var ofSeller = await ListAsync(Query(steamId: seller.SteamId));
        Assert.Contains(ofSeller.Items, i => i.Type == ActivityType.NOTIFICATION_FAILED);
        Assert.Contains(ofSeller.Items, i => i.Type == ActivityType.LOGIN);
        Assert.DoesNotContain(ofSeller.Items, i => i.Type == ActivityType.LOGIN_REJECTED);

        var ofTransaction = await ListAsync(Query(transactionId: transaction.Id));
        Assert.Equal(
            [
                ActivityType.TRANSACTION_STATUS, ActivityType.PAYMENT_MOVEMENT, ActivityType.DISPUTE_OPENED,
                ActivityType.DISPUTE_RESOLVED, ActivityType.ADMIN_ACTION, ActivityType.NOTIFICATION_FAILED,
            ],
            ofTransaction.Items.Select(i => i.Type).Order());

        // Refused before it ever became an account.
        var stranger = await ListAsync(Query(steamId: "76561198999999999"));
        Assert.Equal(ActivityType.LOGIN_REJECTED, Assert.Single(stranger.Items).Type);
        Assert.Empty((await ListAsync(Query(steamId: "76561198999999998"))).Items);
        Assert.Empty((await ListAsync(Query(transactionId: Guid.NewGuid()))).Items);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    public async Task Cursor_NeitherSkipsNorRepeats_RowsOfTheSameInstant(int pageSize)
    {
        var user = await UserAsync("User");
        var at = Ago(1);
        var rows = new List<object>();
        for (var i = 0; i < 6; i++)
        {
            rows.Add(Login(user, at));
            rows.Add(Rejection(at));
            rows.Add(NewVisit(at, user)); // GUID keys: SQL Server orders them its own way
        }
        rows.Add(Login(user, at.AddTicks(1)));
        rows.Add(Rejection(at.AddTicks(-1)));
        await AddAsync([.. rows]);
        var expected = (await ListAsync()).Items.Select(i => i.Id).ToList();
        Assert.Equal(20, expected.Distinct().Count());

        var seen = new List<string>();
        string? next = null;
        do
        {
            var page = await ListAsync(Query(
                cursor: next is null ? null : ActivityCursor.TryDecode(next), pageSize: pageSize));
            Assert.InRange(page.Items.Count, 1, pageSize);
            seen.AddRange(page.Items.Select(i => i.Id));
            Assert.True(seen.Count <= expected.Count, "The cursor returns rows it has already returned.");
            next = page.NextCursor;
        }
        while (next is not null);

        Assert.Equal(expected, seen);
    }

    [Fact]
    public async Task Range_IsHalfOpen()
    {
        var user = await UserAsync("User");
        await AddAsync(
            Login(user, LastDay.From, "10.0.0.1"), Login(user, LastDay.From.AddTicks(-1), "10.0.0.2"),
            Login(user, LastDay.To, "10.0.0.3"));

        Assert.Equal("10.0.0.1", Assert.Single((await ListAsync()).Items).Data["ipAddress"]);
    }

    [Fact]
    public async Task DeletedAccount_KeepsItsPast_UnderItsReplacedName()
    {
        var user = await UserAsync("Deleted User");
        await AddAsync(Login(user, Ago(1)));
        await using (var db = CreateContext())
        {
            await db.Set<User>().Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s
                .SetProperty(u => u.IsDeleted, true).SetProperty(u => u.SteamId, "ANON_1"));
        }

        Assert.Equal(new MonitoringUserDto("ANON_1", "Deleted User"), Assert.Single((await ListAsync()).Items).User);
    }

    private static void AssertData(ActivityItemDto item, params (string Key, string? Value)[] expected) =>
        Assert.Equal(
            expected.OrderBy(e => e.Key, StringComparer.Ordinal),
            item.Data.Select(d => (d.Key, d.Value)).OrderBy(d => d.Key, StringComparer.Ordinal));

    private async Task<(User Seller, User Buyer, User Admin, Transaction Transaction, Visit Visit)> SeedOneOfEachAsync()
    {
        var seller = await UserAsync("Seller");
        var buyer = await UserAsync("Buyer");
        var admin = await UserAsync("Admin");
        await UserAsync("Newcomer", Ago(3));
        var transaction = await TransactionAsync(
            seller, Ago(48), TransactionStatus.ACCEPTED, t => { t.BuyerId = buyer.Id; t.AcceptedAt = Ago(4); });
        await HistoryAsync(
            transaction, TransactionStatus.CREATED, TransactionStatus.ACCEPTED, Ago(4), ActorType.USER, buyer.Id);
        await LedgerAsync(
            transaction, BlockchainTransactionType.SELLER_PAYOUT, BlockchainTransactionStatus.FAILED, Ago(5));

        var notification = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = seller.Id,
            TransactionId = transaction.Id,
            Type = NotificationType.TRANSACTION_COMPLETED,
            Title = "t",
            Body = "b",
        };
        var visit = NewVisit(Ago(10));
        visit.ReferrerHost = "google.com";
        await AddAsync(
            Login(seller, Ago(1), vpn: true),
            Rejection(Ago(2), LoginRejectionReason.SANCTIONS_MATCH, steamId: "76561198999999999"),
            new Dispute
            {
                Id = Guid.NewGuid(),
                TransactionId = transaction.Id,
                OpenedByUserId = buyer.Id,
                AdminId = admin.Id,
                Type = DisputeType.PAYMENT,
                Status = DisputeStatus.RESOLVED_FOR_SELLER,
                ResolvedAt = Ago(6),
            },
            new FraudFlag
            {
                Id = Guid.NewGuid(),
                UserId = seller.Id,
                Scope = FraudFlagScope.ACCOUNT_LEVEL,
                Type = FraudFlagType.HIGH_VOLUME,
                Details = "{}",
                Status = ReviewStatus.APPROVED,
                ReviewedAt = Ago(7),
                ReviewedByAdminId = admin.Id,
            },
            new AuditLog
            {
                ActorId = admin.Id,
                ActorType = ActorType.ADMIN,
                Action = AuditAction.EMERGENCY_HOLD_APPLIED,
                EntityType = nameof(Transaction),
                EntityId = transaction.Id.ToString(),
                OldValue = "old-secret",
                NewValue = "new-secret",
                CreatedAt = Ago(8),
            },
            // The system's own audit rows are not an administrator's action.
            new AuditLog
            {
                ActorId = admin.Id,
                ActorType = ActorType.SYSTEM,
                Action = AuditAction.WALLET_DEPOSIT,
                EntityType = "X",
                EntityId = "1",
                CreatedAt = Ago(8),
            },
            notification,
            visit);
        await AddAsync(new NotificationDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = notification.Id,
            Channel = NotificationChannel.EMAIL,
            TargetExternalId = "seller@example.com",
            Status = DeliveryStatus.FAILED,
            LastError = "Invalid to: seller@example.com",
        });

        await using var db = CreateContext();
        await db.Set<Dispute>().ExecuteUpdateAsync(s => s.SetProperty(d => d.CreatedAt, Ago(9)));
        await db.Set<FraudFlag>().ExecuteUpdateAsync(s => s.SetProperty(f => f.CreatedAt, Ago(9.5)));
        await db.Set<NotificationDelivery>().ExecuteUpdateAsync(s => s.SetProperty(d => d.UpdatedAt, Ago(11)));
        return (seller, buyer, admin, transaction, visit);
    }
}
