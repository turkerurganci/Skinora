using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.API.Services.AdminSanctions;
using Skinora.Fraud.Application.Flags;
using Skinora.Fraud.Domain.Entities;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Shared.Sanctions;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T177 (⚠ GÜVENLİK, doğrulama S3-1) — AD23 taraması bir kullanıcıda hata
/// olunca kesilmez ve aynı istek yinelenerek tamamlanır.
/// </summary>
public sealed class SanctionsScanRepeatTests : SanctionedDestinationScenario
{
    private const string Listed = EvmLower2;

    [Fact]
    public async Task One_Failing_Owner_Does_Not_Stop_The_Scan_And_A_Second_Request_Finishes_It()
    {
        var owners = await SeedOwnersAsync(3);
        var log = new RecordingLogger();
        Guid failedOwner;
        await using (var ctx = CreateContext())
        {
            var violations = new FirstOwnerFails(Violations(ctx), Flags(ctx));

            await Assert.ThrowsAsync<InvalidOperationException>(() => AddAsync(ctx, violations, log));

            Assert.Equal(3, violations.Calls.Count);
            failedOwner = violations.Calls[0];
        }

        // The failing owner's half-written flag was not saved with the next owner's.
        foreach (var (user, tx) in owners)
        {
            var done = user.Id != failedOwner;
            Assert.Equal(done ? 1 : 0, (await SanctionsFlagsAsync(user)).Count);
            Assert.Equal(done, (await ReloadAsync(tx)).IsOnHold);
        }
        Assert.Contains(log.Lines, l => l.Contains("1 of 3 owners"));
        Assert.Contains(log.Lines, l => l.Contains(failedOwner.ToString()));
        Assert.DoesNotContain(log.Lines, l => l.Contains(Listed, StringComparison.OrdinalIgnoreCase));

        // The address is listed; the same request again finishes the scan and says so.
        Assert.Equal(AddSanctionedAddressStatus.AlreadyListed, await AddAsync());
        foreach (var (user, tx) in owners)
        {
            Assert.Single(await SanctionsFlagsAsync(user));
            Assert.True((await ReloadAsync(tx)).IsOnHold);
        }

        // Nothing is left to do: a third request writes nothing at all.
        var before = await SnapshotAsync();
        Assert.Equal(AddSanctionedAddressStatus.AlreadyListed, await AddAsync());
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task A_Repeated_Request_Fails_Too_While_An_Owner_Cannot_Be_Processed()
    {
        await SeedOwnersAsync(2);
        await InsertListingAsync(BlockchainNetwork.ETHEREUM, Listed);

        await using var ctx = CreateContext();
        var violations = new FirstOwnerFails(Violations(ctx), Flags(ctx));

        await Assert.ThrowsAsync<InvalidOperationException>(() => AddAsync(ctx, violations));
        Assert.Equal(2, violations.Calls.Count);
    }

    /// <summary>
    /// The other admin's row lands between the look and the insert: the index
    /// refuses ours, and the scan still runs.
    /// </summary>
    [Fact]
    public async Task A_Request_That_Loses_The_Insert_Runs_The_Scan_Too()
    {
        var (user, tx) = Assert.Single(await SeedOwnersAsync(1));
        await using var ctx = CreateContext();
        var inserted = false;
        ctx.SavingChanges += (_, _) =>
        {
            if (inserted) return;
            inserted = true;
            InsertListingAsync(BlockchainNetwork.ETHEREUM, Listed).GetAwaiter().GetResult();
        };

        var outcome = await AddAsync(ctx, Violations(ctx));

        Assert.True(inserted);
        Assert.Equal(AddSanctionedAddressStatus.AlreadyListed, outcome.Status);
        Assert.Single(await SanctionsFlagsAsync(user));
        Assert.True((await ReloadAsync(tx)).IsOnHold);
        await using var check = CreateContext();
        Assert.Equal(1, await check.Set<SanctionedAddress>().CountAsync(s => s.Address == Listed));
        Assert.Equal(0, await CountAuditAsync(AuditAction.SANCTIONS_LIST_ADDRESS_ADDED));
    }

    /// <summary>The index ignores letter case; what is scanned is the listed spelling, not the typed one.</summary>
    [Fact]
    public async Task The_Repeated_Scan_Looks_For_The_Listed_Spelling()
    {
        var tx = await SeedPinnedAsync(BlockchainNetwork.TRON);
        await InsertListingAsync(BlockchainNetwork.TRON, tx.SellerPayoutAddress!.ToLowerInvariant());

        await using var ctx = CreateContext();
        var outcome = await Sanctions(ctx).AddAsync(
            Admin.Id, new AddSanctionedAddressRequest(tx.SellerPayoutAddress!, "TRON", "MANUAL", null),
            null, CancellationToken.None);

        Assert.Equal(AddSanctionedAddressStatus.AlreadyListed, outcome.Status);
        Assert.Empty(await SanctionsFlagsAsync(Seller));
        Assert.False((await ReloadAsync(tx)).IsOnHold);
    }

    /// <summary>Sellers whose profile and open transaction both carry the address.</summary>
    private async Task<List<(User User, Transaction Transaction)>> SeedOwnersAsync(int count)
    {
        var owners = new List<(User, Transaction)>();
        for (var i = 0; i < count; i++)
        {
            var user = new User { Id = Guid.NewGuid(), SteamId = $"7656119800002{i:D4}", SteamDisplayName = $"T177 {i}" };
            var tx = NewTransaction(user.Id);
            tx.SellerPayoutAddress = Listed;
            tx.Network = BlockchainNetwork.ETHEREUM;
            await using (var ctx = CreateContext())
            {
                ctx.Set<User>().Add(user);
                await ctx.SaveChangesAsync();
                ctx.Set<Transaction>().Add(tx);
                await ctx.SaveChangesAsync();
            }
            await SetProfileAddressAsync(user, WalletAddressType.PAYOUT, BlockchainNetwork.ETHEREUM, Listed);
            owners.Add((user, tx));
        }
        return owners;
    }

    private Task<AddSanctionedAddressOutcome> AddAsync(
        AppDbContext ctx, ISanctionsViolationHandler violations, ILogger<AdminSanctionsService>? log = null) =>
        Sanctions(ctx, violations, log).AddAsync(
            Admin.Id, new AddSanctionedAddressRequest(Listed, "ETHEREUM", "MANUAL", "T177 test"),
            "10.0.0.7", CancellationToken.None);

    private async Task<AddSanctionedAddressStatus> AddAsync()
    {
        await using var ctx = CreateContext();
        return (await AddAsync(ctx, Violations(ctx))).Status;
    }

    /// <summary>Everything a scan could write: rows of each kind and the version of every transaction.</summary>
    private async Task<string> SnapshotAsync()
    {
        await using var ctx = CreateContext();
        var versions = await ctx.Set<Transaction>().AsNoTracking().OrderBy(t => t.Id)
            .Select(t => t.RowVersion).ToListAsync();
        return string.Join('|',
            await ctx.Set<FraudFlag>().CountAsync(),
            await ctx.Set<AuditLog>().CountAsync(),
            await ctx.Set<OutboxMessage>().CountAsync(),
            await ctx.Set<SanctionedAddress>().CountAsync(),
            string.Join(',', versions.Select(Convert.ToHexString)));
    }

    /// <summary>The real handler, except that the first owner's flag is staged and its save never comes.</summary>
    private sealed class FirstOwnerFails(ISanctionsViolationHandler inner, IFraudFlagService flags)
        : ISanctionsViolationHandler
    {
        public List<Guid> Calls { get; } = [];

        public async Task RecordRetroactiveMatchAsync(
            Guid userId, string matchedAddress, string matchedList, CancellationToken cancellationToken)
        {
            Calls.Add(userId);
            if (Calls.Count == 1)
            {
                await flags.StageAccountFlagAsync(
                    userId, FraudFlagType.SANCTIONS_MATCH, "{}", SeedConstants.SystemUserId, ActorType.SYSTEM,
                    cascadeEmergencyHold: true, "T177 test", cancellationToken);
                throw new TimeoutException("the database did not answer");
            }
            await inner.RecordRetroactiveMatchAsync(userId, matchedAddress, matchedList, cancellationToken);
        }

        public Task RecordWalletAttemptAsync(
            Guid userId, string attemptedAddress, string matchedList, CancellationToken cancellationToken) =>
            inner.RecordWalletAttemptAsync(userId, attemptedAddress, matchedList, cancellationToken);

        public Task RecordLoginAttemptAsync(
            string steamId64, string matchedList, CancellationToken cancellationToken) =>
            inner.RecordLoginAttemptAsync(steamId64, matchedList, cancellationToken);
    }

    private sealed class RecordingLogger : ILogger<AdminSanctionsService>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);
    }
}
