using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Skinora.Fraud.Application.Account;
using Skinora.Marketplace.Application.Pricing;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Platform.Infrastructure.Reputation;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Steam;
using Skinora.Shared.Tests.TestSupport;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Settlement;
using Skinora.Transactions.Application.Steam;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T190 — a seller who may sell, and the real publishing code over a real SQL Server.
/// Only Steam and the price queue are stand-ins; the reads themselves are tested in
/// <see cref="MarketplaceSteamReadsTests"/>.
/// </summary>
public abstract class SellingTestBase : TwoChannelTestBase
{
    protected const string Redline = "AK-47 | Redline (Field-Tested)";

    /// <summary>The seller's inventory, and what reading it does.</summary>
    protected StubReads Steam { get; } = new();
    protected StubTradeProbe TradeProbe { get; } = new();
    protected List<Guid> PricesAskedFor { get; } = [];

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        await MarketplaceSeed.OpenAsync(context);
        await MarketplaceSeed.SetAsync(context, "min_transaction_amount", "10");
        await MarketplaceSeed.SetAsync(context, "max_transaction_amount", "2900");
        await MarketplaceSeed.SetAsync(context, "marketplace.steam_price_enabled", "true");
        Steam.Items = [Item(Asset)];
        await MakeSellerAsync(context, Seller);
    }

    /// <summary>Old account, authenticator, an Ethereum address without a waiting time.</summary>
    protected static async Task MakeSellerAsync(AppDbContext context, User user)
    {
        context.Add(MarketplaceSeed.Address(user.Id, BlockchainNetwork.ETHEREUM, SellerPayout, Now.AddDays(-30)));
        await context.SaveChangesAsync();
        await context.Set<User>().Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.CreatedAt, Now.AddDays(-400))
            .SetProperty(u => u.SteamAccountCreatedAt, Now.AddYears(-5))
            .SetProperty(u => u.MobileAuthenticatorVerified, true));
    }

    protected ServiceProvider Selling(
        Action<IServiceCollection>? configure = null, params IInterceptor[] interceptors) => Services(s =>
    {
        s.Replace(ServiceDescriptor.Scoped<ITransactionLimitsProvider, TransactionLimitsProvider>());
        s.AddScoped<ISettlementSettingsProvider, SettlementSettingsProvider>();
        s.AddScoped<IReputationThresholdsProvider, ReputationThresholdsProvider>();
        s.AddScoped<IFlaggedAccountsQuery, FlaggedAccountsQuery>();
        s.AddSingleton<ISteamAccountLimitedProbe>(TradeProbe);
        // Closing an order names the next offer; its price comes from the database alone (T194).
        s.AddSingleton(Mock.Of<INetworkFeeQuoteService>());
        s.AddScoped<ISteamTradeEligibilityChecker, SteamTradeEligibilityChecker>();
        s.Replace(ServiceDescriptor.Scoped<IMarketplaceSteamReads>(_ => Steam));
        var memory = new Mock<IMarketplaceReadMemory>();
        memory.Setup(m => m.GetInventoryAsync(It.IsAny<Guid>()))
            .ReturnsAsync((Guid id) => id == Seller.Id && Steam.Stored ? new StoredInventory(Now, Steam.Items, Steam.IsComplete) : null);
        s.Replace(ServiceDescriptor.Singleton(memory.Object));
        var prices = new Mock<ISteamPriceRequests>();
        prices.Setup(p => p.Request(It.IsAny<IReadOnlyCollection<Guid>>()))
            .Callback((IReadOnlyCollection<Guid> ids) => PricesAskedFor.AddRange(ids));
        s.Replace(ServiceDescriptor.Singleton(prices.Object));
        configure?.Invoke(s);
    }, interceptors);

    // ---------------- items ----------------

    /// <param name="look">Two items with the same look are the same item to the trace.</param>
    protected static InventoryItemSnapshot Item(
        string assetId, string name = Redline, bool tradeable = true, bool traced = true,
        string type = "Classified Rifle", string? look = null)
    {
        var (seed, wear) = ItemCertificateBuilder.LookOf(look ?? assetId);
        return new InventoryItemSnapshot(
            assetId, "310776001", "302028390", name.Split(" (")[0], name, "https://icons.test/ak", null, type, null, tradeable)
        {
            AssetProperties = traced
                ?
                [
                    new InventoryAssetProperty(
                        ItemCertificateDecoder.CertificatePropertyId, "Item Certificate", null, null,
                        ItemCertificateBuilder.ForAsset(assetId, seed, wear)),
                ]
                : [],
        };
    }

    protected static string TraceOf(string look)
    {
        var (seed, wear) = ItemCertificateBuilder.LookOf(look);
        return ItemCertificateBuilder.TraceKeyFor(seed, wear);
    }

    // ---------------- requests ----------------

    protected static PublishRequest Request(params (string? AssetId, string? Price)[] items) =>
        new(["ETHEREUM"], items.Select(i => new PublishItemRequest(i.AssetId, i.Price)).ToList());

    protected async Task<SellingAnswer<PublishResultDto>> PublishAsync(
        ServiceProvider services, PublishRequest? request, Guid? sellerId = null)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IListingPublisher>()
            .PublishAsync(sellerId ?? Seller.Id, request, CancellationToken.None);
    }

    protected Task<SellingAnswer<PublishResultDto>> PublishAsync(
        ServiceProvider services, params (string? AssetId, string? Price)[] items) =>
        PublishAsync(services, Request(items));

    protected async Task<PublishRowDto> PublishOneAsync(
        ServiceProvider services, string price = "50.00", string asset = Asset)
    {
        var answer = await PublishAsync(services, (asset, price));
        Assert.True(answer.Value is not null, answer.Refusal?.Code ?? "account gone");
        return Assert.Single(answer.Value.Results);
    }

    protected async Task<SellingAnswer<ReopenResultDto>> ReopenAsync(ServiceProvider services, params Guid[] listingIds)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IListingPublisher>()
            .ReopenAsync(Seller.Id, new ReopenRequest(listingIds), CancellationToken.None);
    }

    protected async Task<ReopenRowDto> ReopenOneAsync(ServiceProvider services, Guid listingId)
    {
        var answer = await ReopenAsync(services, listingId);
        Assert.True(answer.Value is not null, answer.Refusal?.Code ?? "account gone");
        return Assert.Single(answer.Value.Results);
    }

    /// <summary>
    /// Publishes, stopped while it reads Steam: its first look found nothing in the way.
    /// It goes on to the lock when let go.
    /// </summary>
    protected async Task<(Task<SellingAnswer<PublishResultDto>> Publish, TaskCompletionSource LetGo)> StartPublishingAsync(
        ServiceProvider selling, string asset = Asset, string price = "50.00")
    {
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Steam.Meanwhile = () =>
        {
            reading.TrySetResult();
            return letGo.Task.WaitAsync(TimeSpan.FromMinutes(1));
        };
        var publish = PublishAsync(selling, (asset, price));
        // A request that ends without getting there fails the test, not hangs it.
        await Task.WhenAny(reading.Task, publish);
        Steam.Meanwhile = null;
        return (publish, letGo);
    }

    protected static PublishRowDto Row(SellingAnswer<PublishResultDto> answer) => Assert.Single(answer.Value!.Results);

    protected async Task ChangeAsync(Func<AppDbContext, Task> change)
    {
        await using var db = CreateContext();
        await change(db);
        await db.SaveChangesAsync();
    }

    protected Task SetAsync(string key, string? value) => ChangeAsync(db => MarketplaceSeed.SetAsync(db, key, value));

    protected Task ChangeAccountAsync(Action<MarketplaceAccount> change, Guid? userId = null) =>
        ChangeAsync(async db => change(await db.Set<MarketplaceAccount>().SingleAsync(a => a.UserId == (userId ?? Seller.Id))));

    protected Task ChangeSellerAsync(Action<User> change) =>
        ChangeAsync(async db => change(await db.Set<User>().SingleAsync(u => u.Id == Seller.Id)));

    /// <summary>A Steam price read just now.</summary>
    protected Task SetSteamPriceAsync(decimal? price, TimeSpan age = default) => ChangeAsync(async db =>
    {
        var product = await db.Set<MarketplaceProduct>().SingleAsync(p => p.Id == Product.Id);
        (product.SteamPrice, product.SteamPriceFetchedAt) = (price, price is null ? null : Now - age);
        product.SteamPriceAttemptedAt = product.SteamPriceFetchedAt;
    });

    protected async Task<List<MarketplaceListing>> ListingsAsync()
    {
        await using var db = CreateContext();
        return await db.Set<MarketplaceListing>().AsNoTracking().Include(l => l.Networks).ToListAsync();
    }

    /// <summary>A closed listing of the seller, as <see cref="Item"/> would have made it.</summary>
    protected Task<MarketplaceListing> SaveClosedAsync(
        MarketplaceListingCloseReason reason, string asset = Asset, Action<MarketplaceListing>? change = null)
    {
        var listing = Listing(asset, MarketplaceListingStatus.CLOSED);
        (listing.CloseReason, listing.ClosedAt) = (reason, Now.AddHours(-1));
        listing.PublishedAt = Now.AddDays(-10);
        listing.ExpiresAt = Now.AddDays(-1);
        listing.ExpiryNoticeSentAt = Now.AddDays(-4);
        listing.ItemTraceKey = TraceOf(asset);
        if (reason is MarketplaceListingCloseReason.ADMIN_REMOVED or MarketplaceListingCloseReason.REVIEW_REJECTED)
            (listing.ClosedByAdminId, listing.CloseNote) = (Buyer.Id, "note");
        listing.Networks.Add(new MarketplaceListingNetwork { ListingId = listing.Id, Network = BlockchainNetwork.ETHEREUM });
        change?.Invoke(listing);
        return SaveAsync(listing);
    }

    /// <summary>Its time has run out and no job has closed it yet: the row still says it is on sale.</summary>
    protected async Task<MarketplaceListing> SaveOverdueAsync(string asset = Asset)
    {
        var listing = Listing(asset);
        listing.Networks.Add(new MarketplaceListingNetwork { ListingId = listing.Id, Network = BlockchainNetwork.ETHEREUM });
        listing.ExpiresAt = Now;
        return await SaveAsync(listing);
    }

    // ---------------- stand-ins ----------------

    protected sealed class StubReads : IMarketplaceSteamReads
    {
        public IReadOnlyList<InventoryItemSnapshot> Items { get; set; } = [];

        /// <summary>False: Steam states more items than it sent (05 §12.9).</summary>
        public bool IsComplete { get; set; } = true;

        /// <summary>Whether the price guide finds a stored read.</summary>
        public bool Stored { get; set; } = true;

        /// <summary>Instead of <see cref="Items"/>.</summary>
        public MarketRead<SellerInventory>? Answer { get; set; }

        /// <summary>Runs while Steam is being read.</summary>
        public Func<Task>? Meanwhile { get; set; }

        /// <summary>One entry per read: was a fresh one asked for?</summary>
        public List<bool> Reads { get; } = [];

        public async Task<MarketRead<SellerInventory>> ReadForSellingAsync(
            Guid sellerId, bool fresh, CancellationToken cancellationToken)
        {
            lock (Reads) Reads.Add(fresh);
            if (Meanwhile is not null) await Meanwhile();
            return Answer ?? MarketRead<SellerInventory>.Of(SellerInventory.Read(Items, Now, IsComplete));
        }

        /// <summary>What Steam says of the buyer (T193).</summary>
        public SteamAccountLimitedProbeResult BuyerTrade { get; set; } = SteamAccountLimitedProbeResult.Clear;

        /// <summary>One entry per purchase that got as far as Steam.</summary>
        public List<(Guid BuyerId, Guid SellerId)> Purchases { get; } = [];

        public async Task<MarketRead<OrderReads>> ReadForPurchaseAsync(
            Guid buyerId, Guid sellerId, CancellationToken cancellationToken)
        {
            lock (Purchases) Purchases.Add((buyerId, sellerId));
            var trade = BuyerTrade;
            if (Meanwhile is not null) await Meanwhile();
            return Answer?.Refusal is { } refusal
                ? MarketRead<OrderReads>.Refused(refusal.Reason, refusal.RetryAfterSeconds)
                : MarketRead<OrderReads>.Of(new OrderReads(
                    trade, Answer?.Value ?? SellerInventory.Read(Items, Now, IsComplete)));
        }

        public Task<MarketRead<OrderReads>> ReadForApprovalAsync(
            Guid sellerId, Guid buyerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<MarketRead<SellerInventory>> ReadForScanAsync(Guid sellerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    protected sealed class StubTradeProbe : ISteamAccountLimitedProbe
    {
        private int _asked;

        public int Asked => _asked;

        public SteamAccountLimitedProbeResult Result { get; set; } = SteamAccountLimitedProbeResult.Clear;

        public Task<SteamAccountLimitedProbeResult> ProbeAsync(string steamId64, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _asked);
            return Task.FromResult(Result);
        }
    }

    /// <summary>Runs before a command whose text contains <paramref name="text"/>, at most <paramref name="times"/> times.</summary>
    protected sealed class BeforeSql(string text, Func<Task> action, int times = int.MaxValue) : DbCommandInterceptor
    {
        private int _left = times;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await RunAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await RunAsync(command);
            return result;
        }

        private async Task RunAsync(DbCommand command)
        {
            if (command.CommandText.Contains(text, StringComparison.Ordinal) && Interlocked.Decrement(ref _left) >= 0)
                await action();
        }
    }

    /// <summary>Runs with everything written and nothing committed yet.</summary>
    protected sealed class BeforeCommit(Func<Task> action) : DbTransactionInterceptor
    {
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }
}
