using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Persistence;
using Skinora.Users.Application.Account;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;
using Skinora.Shared.Enums;

namespace Skinora.Users.Tests.Unit.Account;

/// <summary>
/// WP12 (T36) — atomicity coverage for <see cref="AccountLifecycleService"/>.
/// The delete flow anonymizes the User then fans out to the notification and
/// auth anonymizers across separate SaveChanges; wrapping all three in one DB
/// transaction must roll the User anonymization back if a downstream step
/// throws, so a failure can never leave the account half-anonymized (06 §6.2).
/// Backed by a SQLite in-memory DbContext (relational → real transactions).
/// </summary>
[Trait("Category", "Unit")]
public sealed class AccountLifecycleServiceTests : IDisposable
{
    static AccountLifecycleServiceTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
    }

    private const string DeleteConfirmation = "SİL";

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly RecordingVisitAnonymizer _visits = new();

    public AccountLifecycleServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Delete_RollsBack_User_Anonymization_When_Downstream_Anonymizer_Throws()
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198000000900",
            SteamDisplayName = "Victim",
            Email = "victim@example.com",
            WalletAddresses = { UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.REFUND, "TXyzABCDEFGHJKLMNPQRSTUVWXYZ234567") },
        };
        _db.Set<User>().Add(user);
        await _db.SaveChangesAsync();

        var sut = new AccountLifecycleService(
            _db,
            new FalseActiveTransactionChecker(),
            new ThrowingNotificationAnonymizer(),
            new NoopAuthAnonymizer(),
            _visits,
            TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.DeleteAsync(user.Id, DeleteConfirmation, CancellationToken.None));

        // Fresh context over the same connection reads the committed DB state —
        // the whole transaction rolled back, so the User keeps all its PII and
        // is not soft-deleted.
        await using var verifyCtx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        var reloaded = await verifyCtx.Set<User>()
            .IgnoreQueryFilters()
            .SingleAsync(u => u.Id == user.Id);

        Assert.False(reloaded.IsDeleted);
        Assert.Null(reloaded.DeletedAt);
        Assert.Equal("76561198000000900", reloaded.SteamId);
        Assert.Equal("Victim", reloaded.SteamDisplayName);
        Assert.Equal("victim@example.com", reloaded.Email);
        // T146 — the removal of the saved address rows rolls back too.
        Assert.Equal("TXyzABCDEFGHJKLMNPQRSTUVWXYZ234567", Assert.Single(
            await verifyCtx.Set<UserWalletAddress>().Where(w => w.UserId == user.Id).ToListAsync()).Address);
    }

    [Fact]
    public async Task Delete_HappyPath_Anonymizes_User_And_Commits()
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198000000901",
            SteamDisplayName = "Leaver",
            Email = "leaver@example.com",
            WalletAddresses =
            {
                UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, "TWHPPkNRxo1ovxC2uCWmyoir9AiWpt4F2H"),
                UserWalletAddress.For(BlockchainNetwork.ETHEREUM, WalletAddressType.REFUND, "0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed"),
            },
        };
        _db.Set<User>().Add(user);
        await _db.SaveChangesAsync();

        var sut = new AccountLifecycleService(
            _db,
            new FalseActiveTransactionChecker(),
            new NoopNotificationAnonymizer(),
            new NoopAuthAnonymizer(),
            _visits,
            TimeProvider.System);

        var outcome = await sut.DeleteAsync(user.Id, DeleteConfirmation, CancellationToken.None);

        Assert.IsType<AccountDeleteOutcome.Success>(outcome);

        await using var verifyCtx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        var reloaded = await verifyCtx.Set<User>()
            .IgnoreQueryFilters()
            .SingleAsync(u => u.Id == user.Id);

        Assert.True(reloaded.IsDeleted);
        Assert.NotNull(reloaded.DeletedAt);
        Assert.Equal("Deleted User", reloaded.SteamDisplayName);
        Assert.Null(reloaded.Email);
        // T146 (06 §6.2) — saved addresses on every network are removed.
        Assert.False(await verifyCtx.Set<UserWalletAddress>().AnyAsync(w => w.UserId == user.Id));
    }

    [Fact]
    public async Task Delete_Unlinks_Refused_Logins_And_Visits()
    {
        // T172s (06 §6.2) — a refusal can carry only the SteamId (it happened
        // before the account was looked up), so both links are followed.
        const string steamId = "76561198000000902";
        var user = new User { Id = Guid.NewGuid(), SteamId = steamId, SteamDisplayName = "Leaver" };
        _db.Set<User>().Add(user);
        LoginRejection Rejection(string? id, Guid? userId) => new()
        {
            Reason = LoginRejectionReason.AGE_BLOCKED,
            SteamId = id,
            UserId = userId,
            IpAddress = "1.2.3.4",
            CreatedAt = DateTime.UtcNow,
        };
        _db.Set<LoginRejection>().AddRange(
            Rejection(steamId, null), Rejection(steamId, user.Id), Rejection("76561198000000903", null));
        await _db.SaveChangesAsync();

        var sut = new AccountLifecycleService(
            _db,
            new FalseActiveTransactionChecker(),
            new NoopNotificationAnonymizer(),
            new NoopAuthAnonymizer(),
            _visits,
            TimeProvider.System);
        Assert.IsType<AccountDeleteOutcome.Success>(
            await sut.DeleteAsync(user.Id, DeleteConfirmation, CancellationToken.None));

        await using var verifyCtx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        var rows = await verifyCtx.Set<LoginRejection>().OrderBy(r => r.Id).ToListAsync();
        // The rows stay: how often logins are refused is still true.
        Assert.Equal(new string?[] { null, null, "76561198000000903" }, rows.Select(r => r.SteamId));
        Assert.All(rows, r => Assert.Null(r.UserId));
        Assert.Equal([user.Id], _visits.Users);
    }

    private sealed class RecordingVisitAnonymizer : IVisitAccountAnonymizer
    {
        public List<Guid> Users { get; } = [];

        public Task<int> AnonymizeAsync(Guid userId, CancellationToken cancellationToken)
        {
            Users.Add(userId);
            return Task.FromResult(0);
        }
    }

    private sealed class FalseActiveTransactionChecker : IUserActiveTransactionChecker
    {
        public Task<bool> HasActiveTransactionsAsync(Guid userId, CancellationToken cancellationToken)
            => Task.FromResult(false);
    }

    private sealed class ThrowingNotificationAnonymizer : INotificationAccountAnonymizer
    {
        public Task<NotificationAnonymizationResult> AnonymizeAsync(
            Guid userId, CancellationToken cancellationToken)
            => throw new InvalidOperationException("notification anonymizer failed (test)");
    }

    private sealed class NoopNotificationAnonymizer : INotificationAccountAnonymizer
    {
        public Task<NotificationAnonymizationResult> AnonymizeAsync(
            Guid userId, CancellationToken cancellationToken)
            => Task.FromResult(new NotificationAnonymizationResult(0, 0));
    }

    private sealed class NoopAuthAnonymizer : IAuthAccountAnonymizer
    {
        public Task<int> RevokeAllSessionsAsync(Guid userId, CancellationToken cancellationToken)
            => Task.FromResult(0);

        public Task<int> AnonymizeSessionsAsync(Guid userId, CancellationToken cancellationToken)
            => Task.FromResult(0);
    }
}
