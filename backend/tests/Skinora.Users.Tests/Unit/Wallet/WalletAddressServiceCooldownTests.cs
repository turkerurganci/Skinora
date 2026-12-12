using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Sanctions;
using Skinora.Users.Application.MultiAccount;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Users.Tests.Unit.Wallet;

/// <summary>
/// T172i Orta 16 / validation round 1 B12 — the payout-address cooldown stamp
/// (<c>ChangedAt</c>) at the service, without the HTTP stack. Only the user's
/// first-ever address of a type is exempt; the first address of the same type
/// on a SECOND network (a hijacked session's new payout target, T147 xv) still
/// needs re-auth and still arms the 24 h cooldown. Removing the "same type on
/// another network" condition went unnoticed by this project before.
/// Backed by a SQLite in-memory DbContext.
/// </summary>
[Trait("Category", "Unit")]
public sealed class WalletAddressServiceCooldownTests : IDisposable
{
    static WalletAddressServiceCooldownTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
    }

    // EIP-55 / tronweb-valid vectors (see WalletAddressValidatorTests).
    private const string TronAddress = "TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t";
    private const string EthAddress = "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed";

    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public WalletAddressServiceCooldownTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task First_Ever_Payout_Address_Leaves_ChangedAt_Null()
    {
        var user = await SeedUserAsync();

        var result = await BuildSut().UpdateWalletAsync(
            user.Id, WalletRole.Seller, BlockchainNetwork.TRON, TronAddress,
            confirmedWithoutChecksum: false, reAuthValidated: false, CancellationToken.None);

        Assert.Equal(WalletUpdateStatus.Success, result.Status);
        Assert.Null((await RowAsync(user.Id, BlockchainNetwork.TRON)).ChangedAt);
    }

    [Fact]
    public async Task First_Payout_Address_On_A_Second_Network_Stamps_ChangedAt()
    {
        var user = await SeedUserAsync(UserWalletAddress.For(
            BlockchainNetwork.TRON, WalletAddressType.PAYOUT, TronAddress));

        var result = await BuildSut().UpdateWalletAsync(
            user.Id, WalletRole.Seller, BlockchainNetwork.ETHEREUM, EthAddress,
            confirmedWithoutChecksum: false, reAuthValidated: true, CancellationToken.None);

        Assert.Equal(WalletUpdateStatus.Success, result.Status);
        Assert.Equal(Now.UtcDateTime, (await RowAsync(user.Id, BlockchainNetwork.ETHEREUM)).ChangedAt);
    }

    [Fact]
    public async Task First_Payout_Address_On_A_Second_Network_Requires_ReAuth()
    {
        var user = await SeedUserAsync(UserWalletAddress.For(
            BlockchainNetwork.TRON, WalletAddressType.PAYOUT, TronAddress));

        var result = await BuildSut().UpdateWalletAsync(
            user.Id, WalletRole.Seller, BlockchainNetwork.ETHEREUM, EthAddress,
            confirmedWithoutChecksum: false, reAuthValidated: false, CancellationToken.None);

        Assert.Equal(WalletUpdateStatus.ReAuthRequired, result.Status);
        Assert.False(await _db.Set<UserWalletAddress>().AsNoTracking()
            .AnyAsync(w => w.UserId == user.Id && w.Network == BlockchainNetwork.ETHEREUM));
    }

    [Fact]
    public async Task A_Refund_Address_Elsewhere_Does_Not_Count_As_The_Same_Type()
    {
        // The exemption is per type: a REFUND row on ETHEREUM does not make the
        // first PAYOUT row a "second" payout target.
        var user = await SeedUserAsync(UserWalletAddress.For(
            BlockchainNetwork.ETHEREUM, WalletAddressType.REFUND, EthAddress.ToLowerInvariant()));

        var result = await BuildSut().UpdateWalletAsync(
            user.Id, WalletRole.Seller, BlockchainNetwork.TRON, TronAddress,
            confirmedWithoutChecksum: false, reAuthValidated: false, CancellationToken.None);

        Assert.Equal(WalletUpdateStatus.Success, result.Status);
        Assert.Null((await RowAsync(user.Id, BlockchainNetwork.TRON)).ChangedAt);
    }

    private async Task<User> SeedUserAsync(params UserWalletAddress[] addresses)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198000000950",
            SteamDisplayName = "Seller",
        };
        foreach (var address in addresses) user.WalletAddresses.Add(address);
        _db.Set<User>().Add(user);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return user;
    }

    private Task<UserWalletAddress> RowAsync(Guid userId, BlockchainNetwork network) =>
        _db.Set<UserWalletAddress>().AsNoTracking()
            .SingleAsync(w => w.UserId == userId && w.Network == network && w.Type == WalletAddressType.PAYOUT);

    private WalletAddressService BuildSut() => new(
        _db,
        new WalletAddressValidator(),
        new NoMatchWalletSanctionsCheck(),
        Mock.Of<ISanctionsViolationHandler>(),
        Mock.Of<IActiveTransactionCounter>(),
        Mock.Of<IMultiAccountDetector>(),
        new FakeTimeProvider(Now),
        NullLogger<WalletAddressService>.Instance);
}
