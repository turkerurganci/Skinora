using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Account;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T184 (O2) — the races of 05 §12.5, forced: one side is stopped between its
/// check and its write while the other is given the time to run. The lock is what
/// keeps the other side waiting; every test here is red without it.
/// </summary>
/// <remarks>
/// Publishing (T190) and buying (T193) are the real code. Buying against everything that is
/// not P2P or an account closing is in <see cref="PurchaseRaceTests"/>.
/// </remarks>
public class TwoChannelRaceTests : BuyingTestBase
{
    protected override bool OfferIsOnSale => false;

    // ---------------- one item, private sale against publish ----------------

    [Fact]
    public async Task Private_Sale_Against_Publish_The_Listing_First()
    {
        var rival = new OtherChannel();
        await using var services = Services(BeforeLock(rival.HoldsTheLock));

        var sale = OpenP2PAsync(services);
        var listingId = await rival.RunAsync(async beforeWrite =>
        {
            await using var selling = Selling(null, new BeforeSql("INSERT INTO [MarketplaceListings]", beforeWrite));
            return (await PublishOneAsync(selling)).ListingId;
        }, sale);
        var outcome = await sale;

        Assert.Equal(CreateTransactionStatus.Created, outcome.Status);
        Assert.Equal(listingId, outcome.Body!.ClosedListingId);
        Assert.Equal(MarketplaceListingStatus.CLOSED, (await ReadListingAsync(listingId!.Value)).Status);
        await AssertOnOneChannelAsync();
    }

    [Fact]
    public async Task Private_Sale_Against_Publish_The_Sale_First()
    {
        await using var selling = Selling();
        var (publish, letGo) = await StartPublishingAsync(selling);
        await using var services = Services(AfterReserve(() =>
        {
            letGo.TrySetResult();
            return GiveWayToAsync(publish);
        }));

        var outcome = await OpenP2PAsync(services);

        Assert.Equal(CreateTransactionStatus.Created, outcome.Status);
        Assert.Equal(("NOT_PUBLISHED", "ITEM_IN_PRIVATE_SALE"), (Row(await publish).Outcome, Row(await publish).Reason));
        await AssertOnOneChannelAsync();
    }

    // ---------------- one item, private sale against buy ----------------

    [Fact]
    public async Task Private_Sale_Against_Buy_The_Order_First()
    {
        await SaveAsync(Offer);
        var rival = new OtherChannel();
        await using var services = Services(BeforeLock(rival.HoldsTheLock));

        var sale = OpenP2PAsync(services);
        var answer = await rival.RunAsync(beforeWrite => BuyWithTheLockHeldAsync(beforeWrite), sale);

        Placed(answer);
        Assert.Equal(CreateTransactionStatus.ItemHasMarketOrder, (await sale).Status);
        await AssertOnOneChannelAsync();
    }

    [Fact]
    public async Task Private_Sale_Against_Buy_The_Sale_First()
    {
        await SaveAsync(Offer);
        await using var buying = Buying();
        var (buy, letGo) = await StartBuyingAsync(buying);
        await using var services = Services(AfterReserve(() =>
        {
            letGo.TrySetResult();
            return GiveWayToAsync(buy);
        }));

        var outcome = await OpenP2PAsync(services);

        Assert.Equal(Offer.Id, outcome.Body!.ClosedListingId);
        Assert.Equal("LISTING_NOT_AVAILABLE", (await buy).Refusal?.Code);
        Assert.Equal(0, await CountAsync<MarketplaceOrder>());
        await AssertOnOneChannelAsync();
    }

    /// <summary>The same three, unforced and all at once.</summary>
    [Fact]
    public async Task Everyone_At_Once_The_Item_Ends_On_One_Channel()
    {
        await using var services = Services();
        await using var buying = Buying();
        Steam.Items = Enumerable.Range(0, 8).Select(round => Item($"9000000000{round}")).ToList();
        for (var round = 0; round < 8; round++)
        {
            var asset = $"9000000000{round}";
            var listing = await SaveAsync(OfferOf(Seller.Id, asset));
            // Each time somebody else, so no limit of the buyer's decides the race.
            var buyer = await SaveBuyerAsync(round);
            await Task.WhenAll(
                OpenP2PAsync(services, asset),
                BuyAsync(buying, Purchase(listingId: listing.Id), buyer.Id),
                OpenP2PAsync(services, asset),
                PublishOneAsync(buying, asset: asset));
            await AssertOnOneChannelAsync(asset);
        }
    }

    // ---------------- closing an account against buy ----------------

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Closing_An_Account_Against_Buy_The_Order_First(bool closeSeller, bool delete)
    {
        await SaveAsync(Offer);
        var userId = closeSeller ? Seller.Id : Buyer.Id;
        var rival = new OtherChannel();
        await using var services = Services(BeforeLock(rival.HoldsTheLock));

        var closed = CloseAccountAsync(services, userId, delete);
        var answer = await rival.RunAsync(beforeWrite => BuyWithTheLockHeldAsync(beforeWrite), closed);

        Placed(answer);
        Assert.False(await closed);
        var user = await ReadAsync<User>(u => u.Id == userId);
        Assert.False(user.IsDeleted || user.IsDeactivated);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_An_Account_Against_Buy_The_Deletion_First(bool deleteSeller)
    {
        await SaveAsync(Offer);
        await using var buying = Buying();
        var (buy, letGo) = await StartBuyingAsync(buying);
        // The first step after the lock: the checks have passed, nothing is written yet.
        await using var services = Services(s => s.Replace(
            ServiceDescriptor.Scoped<IUserActiveTransactionChecker>(sp => new PausingChecker(
                sp.GetRequiredService<AppDbContext>(),
                () =>
                {
                    letGo.TrySetResult();
                    return GiveWayToAsync(buy);
                }))));

        Assert.True(await CloseAccountAsync(services, deleteSeller ? Seller.Id : Buyer.Id, delete: true));

        var answer = await buy;
        Assert.Equal((!deleteSeller, deleteSeller ? "LISTING_NOT_AVAILABLE" : null), (answer.AccountGone, answer.Refusal?.Code));
        Assert.Equal((0, 0), (await CountAsync<MarketplaceOrder>(), BuyMemory.TakeFailed()));
    }

    private async Task<bool> CloseAccountAsync(ServiceProvider services, Guid userId, bool delete)
    {
        if (delete)
        {
            var deletion = await DeleteAccountAsync(services, userId);
            Assert.True(deletion is AccountDeleteOutcome.Success or AccountDeleteOutcome.HasActiveTransactions);
            return deletion is AccountDeleteOutcome.Success;
        }
        var deactivation = await DeactivateAccountAsync(services, userId);
        Assert.True(deactivation is AccountDeactivateOutcome.Success or AccountDeactivateOutcome.HasActiveTransactions);
        return deactivation is AccountDeactivateOutcome.Success;
    }

    private sealed class PausingChecker(AppDbContext db, Func<Task> pause) : IUserActiveTransactionChecker
    {
        public async Task<bool> HasActiveTransactionsAsync(Guid userId, CancellationToken cancellationToken)
        {
            if (db.Database.CurrentTransaction is not null) await pause();
            return false;
        }
    }

    // ---------------- closing an account against publish (T190) ----------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_An_Account_Against_Publish_The_Listing_First(bool delete)
    {
        var rival = new OtherChannel();
        await using var services = Services(BeforeLock(rival.HoldsTheLock));

        var closing = CloseAccountAsync(services, Seller.Id, delete);
        var listingId = await rival.RunAsync(async beforeWrite =>
        {
            await using var selling = Selling(null, new BeforeSql("INSERT INTO [MarketplaceListings]", beforeWrite));
            return (await PublishOneAsync(selling)).ListingId;
        }, closing);

        Assert.True(await closing);
        var listing = await ReadListingAsync(listingId!.Value);
        // A paused account keeps its listings, unseen (02 §24.2); a deleted one has none open.
        Assert.Equal(delete ? MarketplaceListingCloseReason.ACCOUNT_DELETED : null, listing.CloseReason);
        await using var db = CreateContext();
        Assert.False(await new ListingPublication(db, new Skinora.Fraud.Application.Account.FlaggedAccountsQuery(db))
            .PublishedListings(await TermsAsync()).AnyAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_An_Account_Against_Publish_The_Closing_First(bool delete)
    {
        await using var selling = Selling();
        var (publish, letGo) = await StartPublishingAsync(selling);
        await using var services = Services(s => s.Replace(
            ServiceDescriptor.Scoped<IUserActiveTransactionChecker>(sp => new PausingChecker(
                sp.GetRequiredService<AppDbContext>(),
                () =>
                {
                    letGo.TrySetResult();
                    return GiveWayToAsync(publish);
                }))));

        Assert.True(await CloseAccountAsync(services, Seller.Id, delete));

        Assert.True((await publish).AccountGone);
        Assert.Equal(0, await CountAsync<MarketplaceListing>());
    }

    private async Task<MarketplaceTerms> TermsAsync()
    {
        await using var services = Selling();
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMarketplaceTermsProvider>().GetAsync(default);
    }

    // ---------------- lock order ----------------

    /// <summary>
    /// Two requests over the same two people, named in opposite order, each
    /// stopped after its first lock until the other had its chance at one.
    /// </summary>
    [Fact]
    public async Task Two_People_Locked_In_Opposite_Order_Do_Not_Deadlock()
    {
        var firstLocks = new CountdownEvent(2);
        await using var services = Services(null, new AfterFirstLock(async () =>
        {
            firstLocks.Signal();
            for (var i = 0; i < 15 && !firstLocks.IsSet; i++) await Task.Delay(100);
        }));

        await Task.WhenAll(
            LockBothAsync(services, [Seller.Id, Buyer.Id]),
            LockBothAsync(services, [Buyer.Id, Seller.Id]));

        async Task LockBothAsync(ServiceProvider provider, Guid[] users)
        {
            await using var scope = provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync();
            await scope.ServiceProvider.GetRequiredService<IMarketplaceAccounts>().LockAsync(users, default);
            await tx.CommitAsync();
        }
    }

    /// <summary>Once per connection: runs after the first account lock it takes.</summary>
    private sealed class AfterFirstLock(Func<Task> action) : DbCommandInterceptor
    {
        private readonly HashSet<Guid> _seen = [];

        public override async ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            bool first;
            lock (_seen)
                first = _seen.Add(eventData.Context!.ContextId.InstanceId);
            if (first && command.CommandText.Contains("[LockedAt]", StringComparison.Ordinal)) await action();
            return result;
        }
    }

    // ---------------- deadlock victim ----------------

    // The numbers of 05 §12.5, written out: a test that reads the constant would
    // agree with whatever it is changed to.
    private const int Retries = 2;

    [Fact]
    public void The_Retry_Numbers_Are_The_Documented_Ones() => Assert.Equal(
        (Retries, 50, 250), (DeadlockRetry.MaxRetries, DeadlockRetry.MinDelayMs, DeadlockRetry.MaxDelayMs));

    [Fact]
    public async Task A_Deadlock_Victim_Is_Run_Again_Without_Asking_Steam_Again()
    {
        var listing = await SaveAsync(Listing());
        var rival = new Rival(ConnectionString, listing.Id, Seller.Id, deadlocks: Retries);
        await using var services = Services(null, rival);

        var outcome = await OpenP2PAsync(services);

        Assert.Equal(CreateTransactionStatus.Created, outcome.Status);
        Assert.Equal(listing.Id, outcome.Body!.ClosedListingId);
        Assert.Equal(Retries + 1, rival.LocksTaken);
        Assert.Equal(1, Inventory.Reads);
        Assert.Equal(1, await CountAsync<Transaction>());
        Assert.Equal(1, await CountAsync<TransactionHistory>());
    }

    /// <summary>T193 — the look at the account row, before the lock, waits for a purchase too.</summary>
    [Fact]
    public async Task A_Private_Sale_Whose_First_Look_At_The_Account_Is_The_Victim_Is_Opened()
    {
        await using var services = Services(null, new BeforeSql(
            "FROM [MarketplaceAccounts]", () => throw VictimAt.Error(), times: Retries));

        Assert.Equal(CreateTransactionStatus.Created, (await OpenP2PAsync(services)).Status);
        Assert.Equal(1, Inventory.Reads);
    }

    [Fact]
    public async Task After_Two_Retries_The_Request_Fails_The_Way_It_Does_Today()
    {
        var listing = await SaveAsync(Listing());
        var rival = new Rival(ConnectionString, listing.Id, Seller.Id, deadlocks: int.MaxValue);
        await using var services = Services(null, rival);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => OpenP2PAsync(services));

        Assert.True(DeadlockRetry.IsDeadlockVictim(error), error.ToString());
        Assert.Equal(Retries + 1, rival.LocksTaken);
        Assert.Equal(1, Inventory.Reads);
        Assert.Equal(0, await CountAsync<Transaction>());
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(listing.Id)).Status);
    }

    /// <summary>T190 — the same for publishing: run again without asking Steam again, then 503 <c>MARKET_BUSY</c>.</summary>
    [Theory]
    [InlineData(Retries, null)]
    [InlineData(int.MaxValue, "MARKET_BUSY")]
    public async Task A_Publish_That_Is_The_Victim_Is_Run_Again_And_Then_Says_Busy(int deadlocks, string? code)
    {
        var other = await SaveAsync(Listing("27348562892"));
        var rival = new Rival(ConnectionString, other.Id, Seller.Id, deadlocks);
        await using var selling = Selling(null, rival);

        var answer = await PublishAsync(selling, (Asset, "50.00"));

        Assert.Equal(code, answer.Refusal?.Code);
        Assert.Equal(code is null ? 0 : 5, answer.RetryAfterSeconds);
        Assert.Equal(Retries + 1, rival.LocksTaken);
        Assert.Single(Steam.Reads);
        Assert.Equal(code is null ? 2 : 1, await CountAsync<MarketplaceListing>());
    }

    /// <summary>T193 — and for "Buy": Steam is asked once, and a busy database is no failed attempt.</summary>
    [Theory]
    [InlineData(Retries, null)]
    [InlineData(int.MaxValue, "MARKET_BUSY")]
    public async Task A_Purchase_That_Is_The_Victim_Is_Run_Again_And_Then_Says_Busy(int deadlocks, string? code)
    {
        await SaveAsync(Offer);
        var rival = new Rival(ConnectionString, Offer.Id, Seller.Id, deadlocks);
        await using var buying = Buying(null, rival);

        var answer = await BuyAsync(buying);

        Assert.Equal((code, code is null ? 0 : 5), (answer.Refusal?.Code, answer.Refusal?.RetryAfterSeconds ?? 0));
        Assert.Equal(Retries + 1, rival.LocksTaken);
        Assert.Equal((1, 0), (Steam.Purchases.Count, BuyMemory.TakeFailed()));
        Assert.Equal(code is null ? 1 : 0, await CountAsync<MarketplaceOrder>());
        Assert.Equal(code is null ? MarketplaceListingStatus.RESERVED : MarketplaceListingStatus.ACTIVE,
            (await ReadListingAsync(Offer.Id)).Status);
    }

    /// <summary>
    /// The deletion has already saved the emptied account when it meets the
    /// listing, so the second run must not start from what the first one remembers.
    /// </summary>
    [Fact]
    public async Task A_Deletion_That_Was_The_Victim_Starts_Over_Cleanly()
    {
        var listing = await SaveAsync(Listing());
        var rival = new Rival(ConnectionString, listing.Id, Seller.Id, deadlocks: 1);
        await using var services = Services(null, rival);

        Assert.IsType<AccountDeleteOutcome.Success>(await DeleteAccountAsync(services, Seller.Id));

        Assert.Equal(2, rival.LocksTaken);
        var user = await ReadAsync<User>(u => u.Id == Seller.Id);
        Assert.True(user.IsDeleted);
        Assert.StartsWith("ANON_", user.SteamId, StringComparison.Ordinal);
        Assert.Equal(MarketplaceListingCloseReason.ACCOUNT_DELETED, (await ReadListingAsync(listing.Id)).CloseReason);
    }

    /// <summary>
    /// Another session that takes the listing before the account — the wrong way
    /// round — and is never the one SQL Server gives up.
    /// </summary>
    private sealed class Rival(string connectionString, Guid listingId, Guid sellerId, int deadlocks)
        : DbCommandInterceptor
    {
        private SqlConnection? _connection;
        private Task _finished = Task.CompletedTask;
        private int _left = deadlocks;

        public int LocksTaken { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!IsLock(command)) return result;
            await _finished;
            if (_left == 0) return result;

            _connection = new SqlConnection(connectionString);
            await _connection.OpenAsync(cancellationToken);
            await RunAsync("SET DEADLOCK_PRIORITY HIGH; BEGIN TRANSACTION; "
                + $"UPDATE MarketplaceListings SET UpdatedAt = UpdatedAt WHERE Id = '{listingId}'");
            return result;
        }

        public override async ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (!IsLock(command)) return result;
            LocksTaken++;
            if (_left == 0) return result;

            _left--;
            _finished = FinishAsync();
            // Long enough for the rival to be waiting for the account row.
            await Task.Delay(300, cancellationToken);
            return result;
        }

        private async Task FinishAsync()
        {
            await RunAsync($"UPDATE MarketplaceAccounts SET LockedAt = LockedAt WHERE UserId = '{sellerId}'");
            await RunAsync("ROLLBACK");
            await _connection!.DisposeAsync();
        }

        private async Task RunAsync(string sql)
        {
            await using var command = new SqlCommand(sql, _connection);
            await command.ExecuteNonQueryAsync();
        }

        /// <summary>The seller's row: "Buy" takes the buyer's too, before or after it.</summary>
        private bool IsLock(DbCommand command) =>
            command.CommandText.Contains("[LockedAt]", StringComparison.Ordinal)
            && command.Parameters.Cast<DbParameter>().Any(p => p.Value is Guid id && id == sellerId);
    }

    // ---------------- helpers ----------------

    /// <summary>
    /// The other channel, having locked and checked but not yet written while the
    /// request under test arrives at the lock. Reading the account row waits for
    /// that lock too, so the request is first let past its "is there a row" step:
    /// only the lock itself is left to stop it.
    /// </summary>
    private sealed class OtherChannel
    {
        private readonly TaskCompletionSource _atTheLock = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _locked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task HoldsTheLock()
        {
            _atTheLock.TrySetResult();
            return _locked.Task.WaitAsync(TimeSpan.FromMinutes(1));
        }

        public async Task<T> RunAsync<T>(Func<Func<Task>, Task<T>> write, Task request)
        {
            // A request that ends without getting there fails the test, not hangs it.
            await Task.WhenAny(_atTheLock.Task, request);
            return await write(() =>
            {
                _locked.TrySetResult();
                return GiveWayToAsync(request);
            });
        }
    }

    private static Action<IServiceCollection> BeforeLock(Func<Task> action) => services =>
    {
        services.AddScoped<ItemReservationGuard>();
        services.Replace(ServiceDescriptor.Scoped<IItemReservationGuard>(
            sp => new PausingGuard(sp.GetRequiredService<ItemReservationGuard>(), afterPrepare: action)));
        services.AddScoped<MarketplaceAccountLifecycle>();
        services.Replace(ServiceDescriptor.Scoped<IMarketplaceAccountLifecycle>(
            sp => new PausingLifecycle(sp.GetRequiredService<MarketplaceAccountLifecycle>(), action)));
    };

    private static Action<IServiceCollection> AfterReserve(Func<Task> action) => services =>
    {
        services.AddScoped<ItemReservationGuard>();
        services.Replace(ServiceDescriptor.Scoped<IItemReservationGuard>(
            sp => new PausingGuard(sp.GetRequiredService<ItemReservationGuard>(), afterReserve: action)));
    };

    /// <summary>The real guard, stopped before the lock or between its answer and the caller's save.</summary>
    private sealed class PausingGuard(
        ItemReservationGuard real, Func<Task>? afterPrepare = null, Func<Task>? afterReserve = null)
        : IItemReservationGuard
    {
        public async Task PrepareAsync(Guid sellerId, CancellationToken cancellationToken)
        {
            await real.PrepareAsync(sellerId, cancellationToken);
            if (afterPrepare is not null) await afterPrepare();
        }

        public async Task<ItemReservation> ReserveForPrivateSaleAsync(
            Guid sellerId, string itemAssetId, CancellationToken cancellationToken)
        {
            var reservation = await real.ReserveForPrivateSaleAsync(sellerId, itemAssetId, cancellationToken);
            if (afterReserve is not null) await afterReserve();
            return reservation;
        }
    }

    /// <summary>The real account closing, stopped before the lock.</summary>
    private sealed class PausingLifecycle(MarketplaceAccountLifecycle real, Func<Task> afterEnsure)
        : IMarketplaceAccountLifecycle
    {
        public async Task EnsureAsync(Guid userId, CancellationToken cancellationToken)
        {
            await real.EnsureAsync(userId, cancellationToken);
            await afterEnsure();
        }

        public Task LockAsync(Guid userId, CancellationToken cancellationToken) =>
            real.LockAsync(userId, cancellationToken);

        public Task EraseAsync(Guid userId, DateTime nowUtc, CancellationToken cancellationToken) =>
            real.EraseAsync(userId, nowUtc, cancellationToken);
    }

    /// <summary>02 §24.1: an open transaction, an open listing and a waiting order never stand side by side.</summary>
    private async Task AssertOnOneChannelAsync(string asset = Asset)
    {
        await using var ctx = CreateContext();
        var transactions = await ctx.Set<Transaction>().CountAsync(t => t.ItemAssetId == asset);
        var listings = await ctx.Set<MarketplaceListing>()
            .CountAsync(l => l.ItemAssetId == asset && l.Status != MarketplaceListingStatus.CLOSED);
        var orders = await ctx.Set<MarketplaceOrder>()
            .CountAsync(o => o.ItemAssetId == asset && o.Status == MarketplaceOrderStatus.AWAITING_SELLER);
        Assert.True((transactions, listings, orders) is (1, 0, 0) or (0, 1, 1),
            $"transactions {transactions}, open listings {listings}, waiting orders {orders}");
    }
}
