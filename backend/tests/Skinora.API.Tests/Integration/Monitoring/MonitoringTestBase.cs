using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.Services.AdminMonitoring;
using Skinora.API.Tests.Integration.NetworkDimension;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Monitoring;

/// <summary>
/// Rows with chosen timestamps for the monitoring tests (T172s). SQL Server
/// only: the queries use DATEDIFF and decimal sums, which SQLite does not have.
/// </summary>
public abstract class MonitoringTestBase : IntegrationTestBase
{
    protected static readonly DateTime Now = new(2026, 12, 27, 14, 30, 0, DateTimeKind.Utc);

    protected readonly FakeTimeProvider Clock = new(new DateTimeOffset(Now));

    private int _userNumber;
    private int _depositNumber;

    protected static MonitoringPeriod LastDay => new(Now.AddHours(-24), Now, 0);

    protected static DateTime Ago(double hours) => Now.AddHours(-hours);

    /// <summary>Adds rows on their own context, so the tested code never sees them tracked.</summary>
    protected async Task AddAsync(params object[] entities)
    {
        await using var db = CreateContext();
        db.AddRange(entities);
        await db.SaveChangesAsync();
    }

    protected async Task<User> UserAsync(string name, DateTime? createdAt = null)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            SteamId = $"765611980000{++_userNumber:D5}",
            SteamDisplayName = name,
            TosAcceptedVersion = "1.0",
            TosAcceptedAt = Now.AddDays(-60),
            AgeConfirmedAt = Now.AddDays(-60),
        };
        await AddAsync(user);
        var at = createdAt ?? Now.AddDays(-60);
        await using var db = CreateContext();
        await db.Set<User>().Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.CreatedAt, at));
        return user;
    }

    protected async Task<Transaction> TransactionAsync(
        User seller, DateTime createdAt, TransactionStatus status = TransactionStatus.CREATED,
        Action<Transaction>? configure = null)
    {
        var transaction = NetworkDimensionTestSupport.NewTransaction(seller.Id, status, BlockchainNetwork.TRON);
        transaction.AcceptDeadline = null;
        configure?.Invoke(transaction);
        if (transaction.CancelledAt is not null)
        {
            transaction.CancelledBy ??= CancelledByType.TIMEOUT;
            transaction.CancelReason ??= "test";
        }
        await AddAsync(transaction);
        await using var db = CreateContext();
        await db.Set<Transaction>().Where(t => t.Id == transaction.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAt, createdAt));
        return transaction;
    }

    protected Task HistoryAsync(
        Transaction transaction, TransactionStatus? from, TransactionStatus to, DateTime at,
        ActorType actorType = ActorType.SYSTEM, Guid? actorId = null) =>
        AddAsync(new TransactionHistory
        {
            TransactionId = transaction.Id,
            PreviousStatus = from,
            NewStatus = to,
            Trigger = "Test",
            ActorType = actorType,
            ActorId = actorId ?? Skinora.Shared.Domain.Seed.SeedConstants.SystemUserId,
            CreatedAt = at,
        });

    protected async Task<BlockchainTransaction> LedgerAsync(
        Transaction transaction, BlockchainTransactionType type, BlockchainTransactionStatus status, DateTime at,
        Action<BlockchainTransaction>? configure = null)
    {
        var row = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = transaction.Id,
            Network = BlockchainNetwork.TRON,
            Type = type,
            FromAddress = NetworkDimensionTestSupport.TronAddress,
            ToAddress = NetworkDimensionTestSupport.SellerWallet,
            Amount = 10m,
            Token = StablecoinType.USDT,
            Status = status,
            ConfirmedAt = status == BlockchainTransactionStatus.CONFIRMED ? at : null,
            ConfirmationCount = status == BlockchainTransactionStatus.CONFIRMED ? 20 : 0,
            CreatedAt = at,
        };
        if (type is BlockchainTransactionType.BUYER_PAYMENT or BlockchainTransactionType.SWEEP)
        {
            var deposit = NetworkDimensionTestSupport.NewPaymentAddress(
                transaction.Id, BlockchainNetwork.TRON, $"TDeposit{++_depositNumber:D26}", _depositNumber);
            await AddAsync(deposit);
            row.PaymentAddressId = deposit.Id;
        }
        configure?.Invoke(row);
        await AddAsync(row);
        return row;
    }

    protected static Visit NewVisit(DateTime startedAt, User? user = null, string visitorKey = "visitor-a") => new()
    {
        Id = Guid.NewGuid(),
        ClientVisitId = Guid.NewGuid(),
        UserId = user?.Id,
        VisitorKey = visitorKey,
        StartedAt = startedAt,
        LastSeenAt = startedAt,
        EntryRouteKey = "/",
        DeviceType = VisitDeviceType.DESKTOP,
        Device = "Chrome · Windows",
        CountryCode = "TR",
        Locale = "tr",
    };

    protected static VisitEvent Step(
        Visit visit, double afterSeconds, VisitEventKind kind, string routeKey = "/",
        string? actionKey = null, string? detail = null, Guid? transactionId = null) => new()
        {
            VisitId = visit.Id,
            Kind = kind,
            RouteKey = routeKey,
            ActionKey = actionKey,
            Detail = detail,
            TransactionId = transactionId,
            OccurredAt = visit.StartedAt.AddSeconds(afterSeconds),
        };

    protected static UserLoginLog Login(User user, DateTime at, string ip = "10.0.0.1", string? country = "TR", bool vpn = false) => new()
    {
        UserId = user.Id,
        IpAddress = ip,
        CountryCode = country,
        UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
        HasVpnSignal = vpn,
        CreatedAt = at,
    };

    protected static LoginRejection Rejection(
        DateTime at, LoginRejectionReason reason = LoginRejectionReason.AUTH_FAILED,
        string ip = "10.0.0.9", string? steamId = null, Guid? userId = null, string? country = null) => new()
        {
            Reason = reason,
            SteamId = steamId,
            UserId = userId,
            IpAddress = ip,
            CountryCode = country,
            CreatedAt = at,
        };
}
