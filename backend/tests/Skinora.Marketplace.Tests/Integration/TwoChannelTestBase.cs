using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Steam;
using Skinora.Shared.Tests.Integration;
using Skinora.Shared.Tests.TestSupport;
using Skinora.Transactions.Application.Account;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Account;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T184 — one seller, one buyer, one product, and the P2P services wired to the
/// real marketplace module over a real SQL Server (05 §12.5, O2).
/// </summary>
public abstract class TwoChannelTestBase : IntegrationTestBase
{
    protected const string Asset = "27348562891";
    protected const string SellerPayout = "0x1111111111111111111111111111111111111111";
    protected const string BuyerRefund = "0x2222222222222222222222222222222222222222";
    protected const string TradeUrl = "https://steamcommunity.com/tradeoffer/new/?partner=1&token=x";
    protected static readonly DateTime Now = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);

    private int _orderNumber;

    protected User Seller { get; private set; } = null!;
    protected User Buyer { get; private set; } = null!;
    protected MarketplaceProduct Product { get; private set; } = null!;
    protected CountingInventory Inventory { get; } = new();
    protected Mock<IOutboxService> Outbox { get; } = new();
    protected FakeTimeProvider Clock { get; } = new(new DateTimeOffset(Now));

    protected override async Task SeedAsync(AppDbContext context)
    {
        Seller = new User { Id = Guid.NewGuid(), SteamId = "76561198000001841", SteamDisplayName = "seller-1841" };
        Seller.WalletAddresses.Add(UserWalletAddress.For(
            BlockchainNetwork.TRON, WalletAddressType.PAYOUT, "TSUj7JoASMqs36TxFnpK9zsHs7wi1ji2vE"));
        Buyer = new User { Id = Guid.NewGuid(), SteamId = "76561198000001842", SteamDisplayName = "buyer-1842" };
        Product = new MarketplaceProduct
        {
            Id = Guid.NewGuid(),
            MarketHashName = "AK-47 | Redline (Field-Tested)",
            Slug = "ak-47-redline-field-tested",
            Category = MarketplaceProductCategory.RIFLE,
        };
        context.AddRange(Seller, Buyer, Product,
            new MarketplaceAccount { UserId = Seller.Id },
            new MarketplaceAccount { UserId = Buyer.Id });
        await context.SaveChangesAsync();
    }

    // ---------------- wiring ----------------

    /// <param name="configure">Replaces a registration, e.g. the guard.</param>
    protected ServiceProvider Services(
        Action<IServiceCollection>? configure = null, params IInterceptor[] interceptors)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddMarketplaceModule();
        services.AddDbContext<AppDbContext>(o => o.UseSqlServer(ConnectionString).AddInterceptors(interceptors));

        // Opening a P2P transaction: everything the lock does not touch is a stub.
        services.AddScoped(_ => Mock.Of<ITransactionEligibilityService>(e =>
            e.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()) == Task.FromResult(Eligible)));
        services.AddScoped(_ => Mock.Of<ITransactionLimitsProvider>(l =>
            l.GetAsync(It.IsAny<CancellationToken>()) == Task.FromResult(new TransactionLimits(
                null, null, null, null, null, null, null, null, 0.02m, null, null, false, null))));
        services.AddScoped(_ => Mock.Of<IFraudPreCheckService>(f =>
            f.EvaluateAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<StablecoinType>(), It.IsAny<decimal>(),
                It.IsAny<DateTime>(), It.IsAny<CancellationToken>())
                == Task.FromResult(new FraudPreCheckOutcome(false, null, null, null))));
        services.AddSingleton<ISteamInventoryReader>(Inventory);
        services.AddSingleton(Mock.Of<ITransactionFraudFlagWriter>());
        services.AddSingleton<IWalletAddressValidator, WalletAddressValidator>();
        services.AddSingleton<IWalletSanctionsCheck, NoMatchWalletSanctionsCheck>();
        services.AddSingleton(Mock.Of<IInvitationCodeGenerator>());
        services.AddSingleton(Outbox.Object);
        services.AddSingleton(Mock.Of<ISteamInventoryCacheInvalidator>());
        services.AddSingleton(Mock.Of<IBlockchainNetworkAvailability>(n =>
            n.IsOpenForNewTransactions(It.IsAny<BlockchainNetwork>())));
        services.AddScoped<ITransactionCreationService, TransactionCreationService>();

        // Closing an account.
        services.AddScoped<IUserActiveTransactionChecker, UserActiveTransactionChecker>();
        services.AddScoped(_ => Mock.Of<INotificationAccountAnonymizer>());
        services.AddScoped(_ => Mock.Of<IAuthAccountAnonymizer>());
        services.AddScoped(_ => Mock.Of<IVisitAccountAnonymizer>());
        services.AddScoped<IAccountLifecycleService, AccountLifecycleService>();

        configure?.Invoke(services);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static readonly EligibilityDto Eligible = new(
        Eligible: true, MobileAuthenticatorActive: true,
        ConcurrentLimit: null!, CancelCooldown: null!, NewAccountLimit: null!, Reasons: null);

    // ---------------- the two channels ----------------

    protected async Task<CreateTransactionOutcome> OpenP2PAsync(ServiceProvider services, string asset = Asset)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITransactionCreationService>()
            .CreateAsync(Seller.Id, P2PRequest(asset), CancellationToken.None);
    }

    protected CreateTransactionRequest P2PRequest(string asset) => new(
        ItemAssetId: asset,
        Stablecoin: StablecoinType.USDT,
        Price: "100.00",
        PaymentTimeoutHours: 24,
        BuyerIdentificationMethod: BuyerIdentificationMethod.STEAM_ID,
        BuyerSteamId: Buyer.SteamId,
        AcceptedNetworks: null);

    protected async Task<AccountDeleteOutcome> DeleteAccountAsync(ServiceProvider services, Guid userId)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccountLifecycleService>()
            .DeleteAsync(userId, "SİL", CancellationToken.None);
    }

    protected async Task<AccountDeactivateOutcome> DeactivateAccountAsync(ServiceProvider services, Guid userId)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccountLifecycleService>()
            .DeactivateAsync(userId, CancellationToken.None);
    }

    /// <summary>
    /// Stands in for the seller's publish (T190): the lock and the checks of the
    /// 05 §12.5 table, nothing else. T190 binds its real code to the race tests
    /// that call this and removes it.
    /// </summary>
    /// <param name="beforeWrite">Runs after the checks, with the lock held.</param>
    /// <returns>The new listing, or null when the item was taken.</returns>
    protected async Task<Guid?> PublishAsync(
        ServiceProvider services, string asset = Asset, Func<Task>? beforeWrite = null)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var accounts = scope.ServiceProvider.GetRequiredService<IMarketplaceAccounts>();

        await accounts.EnsureAsync(Seller.Id, default);
        await using var tx = await db.Database.BeginTransactionAsync();
        await accounts.LockAsync([Seller.Id], default);
        var taken = !await IsLiveAsync(db, Seller.Id)
            || await HasOpenTransactionAsync(db, Seller.Id, asset)
            || await db.Set<MarketplaceListing>().AnyAsync(l => l.SellerId == Seller.Id
                && l.ItemAssetId == asset && l.Status != MarketplaceListingStatus.CLOSED);
        if (beforeWrite is not null) await beforeWrite();
        if (taken) return null;

        var listing = Listing(asset);
        db.Add(listing);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return listing.Id;
    }

    /// <summary>
    /// Stands in for "Buy" (T193), the same way. Locks BOTH parties: the buyer's
    /// row is what makes the buyer's own account closing wait.
    /// </summary>
    /// <returns>The new order, or null when the listing could not be taken.</returns>
    protected async Task<Guid?> BuyAsync(
        ServiceProvider services, Guid listingId, Func<Task>? beforeWrite = null)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var accounts = scope.ServiceProvider.GetRequiredService<IMarketplaceAccounts>();

        await accounts.EnsureAsync(Seller.Id, default);
        await accounts.EnsureAsync(Buyer.Id, default);
        await using var tx = await db.Database.BeginTransactionAsync();
        await accounts.LockAsync([Buyer.Id, Seller.Id], default);
        var listing = await db.Set<MarketplaceListing>().AsNoTracking().SingleAsync(l => l.Id == listingId);
        var available = listing.Status == MarketplaceListingStatus.ACTIVE
            && await IsLiveAsync(db, Seller.Id)
            && await IsLiveAsync(db, Buyer.Id)
            && !await HasOpenTransactionAsync(db, Seller.Id, listing.ItemAssetId);
        if (beforeWrite is not null) await beforeWrite();
        if (!available) return null;

        var order = Order(listing);
        db.Add(order);
        await db.SaveChangesAsync();
        await db.Set<MarketplaceListing>()
            .Where(l => l.Id == listingId && l.Status == MarketplaceListingStatus.ACTIVE)
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Status, MarketplaceListingStatus.RESERVED)
                .SetProperty(l => l.ActiveOrderId, order.Id));
        await tx.CommitAsync();
        return order.Id;
    }

    private static Task<bool> IsLiveAsync(AppDbContext db, Guid userId) =>
        db.Set<User>().AnyAsync(u => u.Id == userId && !u.IsDeleted && !u.IsDeactivated);

    private static Task<bool> HasOpenTransactionAsync(AppDbContext db, Guid sellerId, string asset) =>
        db.Set<Transaction>().AnyAsync(t => t.SellerId == sellerId && t.ItemAssetId == asset
            && !TransactionStatusSets.Terminal.Contains(t.Status));

    /// <summary>
    /// Gives <paramref name="other"/> the time to finish. When the lock works it
    /// cannot, and the caller goes on; without the lock it gets through first.
    /// </summary>
    protected static Task GiveWayToAsync(Task other) => Task.WhenAny(other, Task.Delay(1500));

    // ---------------- rows ----------------

    protected MarketplaceListing Listing(
        string asset = Asset, MarketplaceListingStatus status = MarketplaceListingStatus.ACTIVE) => new()
        {
            SellerId = Seller.Id,
            ProductId = Product.Id,
            Status = status,
            Price = 50m,
            ExpiresAt = status == MarketplaceListingStatus.IN_REVIEW ? null : Now.AddDays(30),
            ItemAssetId = asset,
            ItemClassId = "2",
            ItemCertificate = "00",
            ItemTraceKey = "trace",
            WearValue = 0.2m,
        };

    protected MarketplaceOrder Order(
        MarketplaceListing listing, MarketplaceOrderStatus status = MarketplaceOrderStatus.AWAITING_SELLER) => new()
        {
            Number = Interlocked.Increment(ref _orderNumber),
            ListingId = listing.Id,
            SellerId = Seller.Id,
            BuyerId = Buyer.Id,
            ItemAssetId = listing.ItemAssetId,
            ClientRequestId = Guid.NewGuid(),
            Status = status,
            CloseReason = status == MarketplaceOrderStatus.CLOSED ? MarketplaceOrderCloseReason.BUYER_WITHDREW : null,
            ClosedAt = status == MarketplaceOrderStatus.CLOSED ? Now : null,
            ConvertedAt = status == MarketplaceOrderStatus.CONVERTED ? Now : null,
            Price = 50m,
            CommissionRate = 0.02m,
            CommissionAmount = 1m,
            NetworkFeeAmount = 0.5m,
            TotalAmount = 51.5m,
            Network = BlockchainNetwork.ETHEREUM,
            SellerPayoutAddress = SellerPayout,
            BuyerRefundAddress = BuyerRefund,
            BuyerTradeUrl = TradeUrl,
            PaymentTimeoutMinutes = 60,
            PaymentGraceMinutes = 25,
            DeliveryTimeoutMinutes = 720,
            ApprovalDeadline = Now.AddMinutes(30),
        };

    /// <summary>A listing with a running (or just ended) order, the way "Buy" leaves it.</summary>
    protected async Task<(MarketplaceListing Listing, MarketplaceOrder Order)> SaveReservedAsync(
        MarketplaceOrderStatus orderStatus = MarketplaceOrderStatus.AWAITING_SELLER, string asset = Asset)
    {
        var listing = await SaveAsync(Listing(asset));
        var order = await SaveAsync(Order(listing, orderStatus));
        await using var ctx = CreateContext();
        await ctx.Set<MarketplaceListing>().Where(l => l.Id == listing.Id).ExecuteUpdateAsync(s => s
            .SetProperty(l => l.Status, MarketplaceListingStatus.RESERVED)
            .SetProperty(l => l.ActiveOrderId, order.Id));
        return (listing, order);
    }

    protected MarketplaceReview Review(Guid? listingId) => new()
    {
        Id = Guid.NewGuid(),
        SellerId = Seller.Id,
        ListingId = listingId,
        Reasons = MarketplaceReviewReason.PRICE_ABOVE,
        Status = MarketplaceReviewStatus.PENDING,
    };

    protected async Task<T> SaveAsync<T>(T entity) where T : class
    {
        await using var ctx = CreateContext();
        ctx.Add(entity);
        await ctx.SaveChangesAsync();
        return entity;
    }

    protected async Task<T> ReadAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> which) where T : class
    {
        await using var ctx = CreateContext();
        return await ctx.Set<T>().IgnoreQueryFilters().AsNoTracking().SingleAsync(which);
    }

    protected Task<MarketplaceListing> ReadListingAsync(Guid id) => ReadAsync<MarketplaceListing>(l => l.Id == id);

    protected async Task<int> CountAsync<T>() where T : class
    {
        await using var ctx = CreateContext();
        return await ctx.Set<T>().CountAsync();
    }

    /// <summary>Every asset is there, tradeable and traceable; counts how often Steam was asked.</summary>
    protected sealed class CountingInventory : ISteamInventoryReader
    {
        private int _reads;

        public int Reads => _reads;

        public Task<InventoryLookupResult> GetItemAsync(
            string steamId64, string itemAssetId, InventoryReadFreshness freshness, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            var (seed, wear) = ItemCertificateBuilder.LookOf(itemAssetId);
            return Task.FromResult(InventoryLookupResult.Found(new InventoryItemSnapshot(
                itemAssetId, "2", "3", "AK-47 | Redline", "AK-47 | Redline (Field-Tested)",
                null, "Field-Tested", "Rifle", null, IsTradeable: true)
            {
                AssetProperties =
                [
                    new InventoryAssetProperty(ItemCertificateDecoder.CertificatePropertyId, "Item Certificate",
                        IntValue: null, FloatValue: null,
                        StringValue: ItemCertificateBuilder.ForAsset(itemAssetId, seed, wear)),
                ],
            }));
        }

        public Task<InventoryClassBaselineResult> CaptureClassBaselineAsync(
            string steamId64, string classId, string? instanceId, InventoryReadFreshness freshness,
            CancellationToken cancellationToken) => throw new InvalidOperationException("not read when opening");

        public Task<InventoryFingerprintResult> CaptureInventoryFingerprintAsync(
            string steamId64, InventoryReadFreshness freshness, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not read when opening");

        public Task<PartnerTraceReadResult> ReadPartnerTraceAsync(
            string steamId64, string tradeToken, string traceKey, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not read when opening");

        public Task<PartnerTraceReadResult> FindTraceInPublicInventoryAsync(
            string steamId64, string traceKey, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("not read when opening");
    }
}
