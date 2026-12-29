using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T184 — the three P2P rows of the 05 §12.5 table, and what must stay exactly as it was.</summary>
public partial class PrivateSaleReservationTests : TwoChannelTestBase
{
    private const string OtherAsset = "27348562892";

    // ---------------- the table ----------------

    [Fact]
    public async Task An_Order_Waiting_For_The_Seller_Refuses_The_Private_Sale()
    {
        var (listing, order) = await SaveReservedAsync();
        await using var services = Services();

        var outcome = await OpenP2PAsync(services);

        Assert.Equal(CreateTransactionStatus.ItemHasMarketOrder, outcome.Status);
        Assert.Equal("ITEM_HAS_MARKET_ORDER", outcome.ErrorCode);
        Assert.Equal($$"""{"orderId":"{{order.Id}}"}""", JsonSerializer.Serialize(outcome.ErrorDetails));
        Assert.Null(outcome.Body);
        Assert.Equal(0, await CountAsync<Transaction>());
        Assert.Equal(0, await CountAsync<TransactionHistory>());
        var untouched = await ReadListingAsync(listing.Id);
        Assert.Equal((MarketplaceListingStatus.RESERVED, (Guid?)order.Id), (untouched.Status, untouched.ActiveOrderId));
    }

    /// <summary>O7 — the refusal, a private sale that closes a listing, and both account closings.</summary>
    [Fact]
    public async Task Nothing_Personal_Reaches_The_Log()
    {
        var log = new CapturingLog();
        var (_, order) = await SaveReservedAsync();
        await SaveAsync(Listing(OtherAsset));
        await using var services = Services(s => s.AddLogging(b => b.AddProvider(log)));

        Assert.Equal(CreateTransactionStatus.ItemHasMarketOrder, (await OpenP2PAsync(services)).Status);
        Assert.Equal(CreateTransactionStatus.Created, (await OpenP2PAsync(services, OtherAsset)).Status);
        await DeactivateAccountAsync(services, Seller.Id);
        await using (var ctx = CreateContext())
        {
            await ctx.Set<MarketplaceOrder>().ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, MarketplaceOrderStatus.CLOSED)
                .SetProperty(o => o.CloseReason, MarketplaceOrderCloseReason.BUYER_WITHDREW)
                .SetProperty(o => o.ClosedAt, Now));
        }
        await DeleteAccountAsync(services, Buyer.Id);

        // The refusal was written, so an empty log cannot pass for a clean one.
        Assert.Contains(log.Lines, line => line.Contains(order.Id.ToString(), StringComparison.Ordinal));
        foreach (var personal in new[]
                 { Seller.SteamId, Buyer.SteamId, Seller.SteamDisplayName, Buyer.SteamDisplayName,
                   SellerPayout, BuyerRefund, TradeUrl })
            Assert.DoesNotContain(log.Lines, line => line.Contains(personal, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class CapturingLog : ILoggerProvider, ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

        public IReadOnlyCollection<string> Lines => _lines;

        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Dispose() { }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => _lines.Enqueue(formatter(state, exception) + exception);
    }

    [Theory]
    [InlineData(MarketplaceListingStatus.ACTIVE)]
    [InlineData(MarketplaceListingStatus.IN_REVIEW)]
    public async Task An_Open_Listing_Closes_And_The_Answer_Names_It(MarketplaceListingStatus status)
    {
        var listing = await SaveAsync(Listing(status: status));
        var review = await SaveAsync(Review(listing.Id));
        var sellerReview = await SaveAsync(Review(listingId: null));
        await using var services = Services();

        var outcome = await OpenP2PAsync(services);

        Assert.Equal(CreateTransactionStatus.Created, outcome.Status);
        Assert.Equal(listing.Id, outcome.Body!.ClosedListingId);
        Assert.Contains($"\"ClosedListingId\":\"{listing.Id}\"", JsonSerializer.Serialize(outcome.Body), StringComparison.Ordinal);
        var closed = await ReadListingAsync(listing.Id);
        Assert.Equal(
            (MarketplaceListingStatus.CLOSED, MarketplaceListingCloseReason.MOVED_TO_PRIVATE_SALE, Now, Now),
            (closed.Status, closed.CloseReason!.Value, closed.ClosedAt!.Value, closed.UpdatedAt));
        Assert.Equal(MarketplaceReviewStatus.WITHDRAWN,
            (await ReadAsync<MarketplaceReview>(r => r.Id == review.Id)).Status);
        // The seller's own review is about the seller, not about this listing.
        Assert.Equal(MarketplaceReviewStatus.PENDING,
            (await ReadAsync<MarketplaceReview>(r => r.Id == sellerReview.Id)).Status);
    }

    [Fact]
    public async Task A_Listing_Whose_Order_Has_Just_Ended_Is_Left_To_Its_Own_Step()
    {
        var (listing, order) = await SaveReservedAsync(MarketplaceOrderStatus.CLOSED);
        await using var services = Services();

        var outcome = await OpenP2PAsync(services);

        Assert.Equal(CreateTransactionStatus.Created, outcome.Status);
        Assert.Null(outcome.Body!.ClosedListingId);
        var untouched = await ReadListingAsync(listing.Id);
        Assert.Equal((MarketplaceListingStatus.RESERVED, (Guid?)order.Id), (untouched.Status, untouched.ActiveOrderId));
    }

    /// <summary>
    /// A writer that holds no account lock closes the listing between the look-up
    /// and the closing: its reason stays, and the answer names no listing.
    /// </summary>
    [Fact]
    public async Task A_Listing_Closed_By_Someone_Else_In_Between_Keeps_Its_Reason()
    {
        var listing = await SaveAsync(Listing());
        var review = await SaveAsync(Review(listing.Id));
        await using var services = Services(null, new BeforeCommand("[CloseReason]", async () =>
        {
            await using var ctx = CreateContext();
            await ctx.Set<MarketplaceListing>().Where(l => l.Id == listing.Id).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Status, MarketplaceListingStatus.CLOSED)
                .SetProperty(l => l.CloseReason, MarketplaceListingCloseReason.EXPIRED)
                .SetProperty(l => l.ClosedAt, Now.AddMinutes(-1)));
        }));

        var outcome = await OpenP2PAsync(services);

        Assert.Equal(CreateTransactionStatus.Created, outcome.Status);
        Assert.Null(outcome.Body!.ClosedListingId);
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal(
            (MarketplaceListingCloseReason.EXPIRED, Now.AddMinutes(-1)),
            (after.CloseReason!.Value, after.ClosedAt!.Value));
        Assert.Equal(MarketplaceReviewStatus.PENDING,
            (await ReadAsync<MarketplaceReview>(r => r.Id == review.Id)).Status);
    }

    /// <summary>The refused transaction is dropped: a later save in the same request does not write it.</summary>
    [Fact]
    public async Task A_Later_Save_Does_Not_Write_The_Refused_Transaction()
    {
        await SaveReservedAsync();
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();
        var creation = scope.ServiceProvider.GetRequiredService<ITransactionCreationService>();

        var outcome = await creation.CreateAsync(Seller.Id, P2PRequest(Asset), CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();

        Assert.Equal(CreateTransactionStatus.ItemHasMarketOrder, outcome.Status);
        Assert.Equal(0, await CountAsync<Transaction>());
        Assert.Equal(0, await CountAsync<TransactionHistory>());
    }

    // ---------------- nobody else's rows ----------------

    [Fact]
    public async Task Another_Item_Or_Another_Seller_Does_Not_Count()
    {
        var otherItem = await SaveAsync(Listing(OtherAsset));
        await SaveReservedAsync(asset: "27348562893");
        var otherSeller = Listing();
        otherSeller.SellerId = Buyer.Id;
        await SaveAsync(otherSeller);
        await using var services = Services();

        var outcome = await OpenP2PAsync(services);

        Assert.Equal(CreateTransactionStatus.Created, outcome.Status);
        Assert.Null(outcome.Body!.ClosedListingId);
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(otherItem.Id)).Status);
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(otherSeller.Id)).Status);
    }

    /// <summary>
    /// Criterion 3 — for a seller with nothing on the marketplace the answer, the
    /// saved rows and the published event are the same with and without it.
    /// </summary>
    [Fact]
    public async Task A_Seller_With_Nothing_For_Sale_Gets_The_Same_Answer_And_The_Same_Rows()
    {
        await using var without = Services(s =>
            s.Replace(ServiceDescriptor.Singleton<IItemReservationGuard>(NoItemReservationGuard.Instance)));
        await using var with = Services();

        var before = await SnapshotAsync(await OpenP2PAsync(without), Asset);
        Outbox.Invocations.Clear();
        var after = await SnapshotAsync(await OpenP2PAsync(with, OtherAsset), OtherAsset);

        Assert.Equal(before, after);
        Assert.DoesNotContain("ClosedListingId", after, StringComparison.Ordinal);
        Assert.Contains("\"ItemAssetId\":\"<asset>\"", after, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync<MarketplaceListing>());
        Assert.Equal(0, await CountAsync<MarketplaceOrder>());
    }

    /// <summary>The answer, every row of the transaction and the event, with the ids and the asset blanked.</summary>
    private async Task<string> SnapshotAsync(CreateTransactionOutcome outcome, string asset)
    {
        var id = outcome.Body!.Id;
        await using var ctx = CreateContext();
        var transaction = await ctx.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id);
        var options = await ctx.Set<TransactionNetworkOption>().AsNoTracking()
            .Where(o => o.TransactionId == id).ToListAsync();
        var history = await ctx.Set<TransactionHistory>().AsNoTracking()
            .Where(h => h.TransactionId == id).ToListAsync();
        var published = Outbox.Invocations.Select(i => i.Arguments[0]).OfType<TransactionCreatedEvent>().ToList();
        Assert.Single(published);

        var text = JsonSerializer.Serialize(
            new { outcome, transaction, options, history, published },
            new JsonSerializerOptions
            {
                ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles,
                IncludeFields = false,
            });
        text = text
            .Replace(transaction.ItemCertificate!, "<certificate>", StringComparison.Ordinal)
            .Replace(transaction.ItemTraceKey!, "<trace>", StringComparison.Ordinal)
            .Replace(asset, "<asset>", StringComparison.Ordinal)
            .Replace(Seller.Id.ToString(), "<seller>", StringComparison.Ordinal)
            .Replace(Buyer.Id.ToString(), "<buyer>", StringComparison.Ordinal);
        // CreatedAt/UpdatedAt come from the wall clock, RowVersion and the audit id from the database.
        text = RowStamps().Replace(text, "$1:\"<stamp>\"");
        return AnyId().Replace(text, "<id>");
    }

    [GeneratedRegex("(\"(?:Id|CreatedAt|UpdatedAt|RowVersion)\"):(?:\"[^\"]*\"|\\d+)")]
    private static partial Regex RowStamps();

    [GeneratedRegex("[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}")]
    private static partial Regex AnyId();

    // ---------------- all or nothing ----------------

    [Fact]
    public async Task When_The_Transaction_Is_Not_Saved_The_Listing_Stays_Open()
    {
        var listing = await SaveAsync(Listing());
        await using var services = Services(null, new FailingSave());

        await Assert.ThrowsAsync<InvalidOperationException>(() => OpenP2PAsync(services));

        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(listing.Id)).Status);
        Assert.Equal(0, await CountAsync<Transaction>());
    }

    /// <summary>The uniqueness index still answers, and takes the closing back with it.</summary>
    [Fact]
    public async Task Losing_To_Another_Private_Sale_Keeps_Todays_Answer_And_The_Listing()
    {
        await using var plain = Services();
        CreateTransactionOutcome? winner = null;
        MarketplaceListing? listing = null;
        // Between the item check and the save: another request takes the item, then a listing shows up.
        await using var services = Services(null, new BeforeCommand("[LockedAt]", async () =>
        {
            winner = await OpenP2PAsync(plain);
            listing = await SaveAsync(Listing());
        }));

        var loser = await OpenP2PAsync(services);

        Assert.Equal(CreateTransactionStatus.Created, winner!.Status);
        Assert.Equal(CreateTransactionStatus.ItemAlreadyListed, loser.Status);
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(listing!.Id)).Status);
        Assert.Equal(1, await CountAsync<Transaction>());
    }

    // ---------------- the row to lock ----------------

    [Fact]
    public async Task A_Missing_Account_Row_Is_Opened()
    {
        await RemoveAccountAsync(Seller.Id);
        await using var services = Services();

        Assert.Equal(CreateTransactionStatus.Created, (await OpenP2PAsync(services)).Status);

        Assert.Equal(Now, (await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id)).LockedAt);
    }

    /// <summary>Without a row there is no lock, so there is no sale either: nothing is written.</summary>
    [Fact]
    public async Task When_The_Row_Cannot_Be_Opened_Nothing_Is_Written()
    {
        await RemoveAccountAsync(Seller.Id);
        await using var services = Services(null, new FailingSave(e => e is MarketplaceAccount));

        await Assert.ThrowsAsync<InvalidOperationException>(() => OpenP2PAsync(services));

        Assert.Equal(0, await CountAsync<Transaction>());
    }

    /// <summary>
    /// Why the port has a separate <c>PrepareAsync</c>: opening the row works on a
    /// connection of its own, and there it waits for the caller's own locks.
    /// SQL Server sees no deadlock in that, only a wait until the command times out.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Opening_The_Row_After_The_Callers_Own_Write_Waits_Until_The_Timeout(bool rowExists)
    {
        if (!rowExists) await RemoveAccountAsync(Seller.Id);
        await using var impatient = Services(s =>
        {
            s.RemoveAll<DbContextOptions<AppDbContext>>();
            s.AddSingleton(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlServer(ConnectionString, sql => sql.CommandTimeout(2)).Options);
        });
        await using var scope = impatient.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var accounts = scope.ServiceProvider.GetRequiredService<IMarketplaceAccounts>();
        await using var tx = await db.Database.BeginTransactionAsync();
        if (rowExists)
            await accounts.LockAsync([Seller.Id], default);
        else
            await db.Set<User>().Where(u => u.Id == Seller.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.SteamDisplayName, "Changed"));

        var waited = Stopwatch.StartNew();
        var error = await Assert.ThrowsAnyAsync<Exception>(() => accounts.EnsureAsync(Seller.Id, default));

        Assert.True(waited.Elapsed > TimeSpan.FromSeconds(1.5), $"gave up after {waited.Elapsed}");
        Assert.False(DeadlockRetry.IsDeadlockVictim(error));
        Assert.Equal(-2, Assert.IsType<SqlException>(error is SqlException ? error : error.InnerException).Number);
    }

    /// <summary>So P2P prepares with no transaction open, and locks and saves inside one.</summary>
    [Fact]
    public async Task The_Row_Is_Prepared_Before_The_Transaction_And_Locked_Inside_It()
    {
        var seen = new List<string>();
        await using var services = Services(s => s.Replace(ServiceDescriptor.Scoped<IItemReservationGuard>(
            sp => new RecordingGuard(sp.GetRequiredService<AppDbContext>(), seen))));

        await OpenP2PAsync(services);

        Assert.Equal(["prepare:outside", "reserve:inside"], seen);
    }

    [Fact]
    public async Task The_Lock_Refuses_To_Run_Without_A_Transaction_Or_Without_A_Row()
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var accounts = scope.ServiceProvider.GetRequiredService<IMarketplaceAccounts>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => accounts.LockAsync([Seller.Id], default));
        await using var tx = await db.Database.BeginTransactionAsync();
        await accounts.LockAsync([Seller.Id], default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => accounts.LockAsync([Guid.NewGuid()], default));
    }

    // ---------------- helpers ----------------

    private async Task RemoveAccountAsync(Guid userId)
    {
        await using var ctx = CreateContext();
        await ctx.Set<MarketplaceAccount>().Where(a => a.UserId == userId).ExecuteDeleteAsync();
    }

    private sealed class RecordingGuard(AppDbContext db, List<string> seen) : IItemReservationGuard
    {
        private string Where => db.Database.CurrentTransaction is null ? "outside" : "inside";

        public Task PrepareAsync(Guid sellerId, CancellationToken cancellationToken)
        {
            seen.Add($"prepare:{Where}");
            return Task.CompletedTask;
        }

        public Task<ItemReservation> ReserveForPrivateSaleAsync(
            Guid sellerId, string itemAssetId, CancellationToken cancellationToken)
        {
            seen.Add($"reserve:{Where}");
            return Task.FromResult(ItemReservation.Free);
        }
    }

    /// <summary>Fails a save that carries a matching entity.</summary>
    private sealed class FailingSave(Func<object, bool>? which = null) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries().Any(e => which?.Invoke(e.Entity) ?? e.Entity is Transaction))
                throw new InvalidOperationException("the database is failing");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    /// <summary>Runs once, right before the first UPDATE that names <paramref name="text"/>.</summary>
    private sealed class BeforeCommand(string text, Func<Task> action) : DbCommandInterceptor
    {
        private bool _ran;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!_ran && command.CommandText.Contains(text, StringComparison.Ordinal))
            {
                _ran = true;
                await action();
            }
            return result;
        }
    }
}
