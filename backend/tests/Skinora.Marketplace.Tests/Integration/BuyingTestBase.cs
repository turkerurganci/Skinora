using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Skinora.Fraud.Application.Account;
using Skinora.Fraud.Domain.Entities;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Application.Settings;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T193 — a listing on sale, a buyer who may buy it, and the real ordering code over a real
/// SQL Server. Stand-ins: Steam, the chain (network fee, network health), the sanctions
/// list and the memory of attempts (<see cref="BuyingCostTests"/> has the real one).
/// </summary>
public abstract class BuyingTestBase : AdministrationTestBase
{
    protected const string BuyerTradeUrl = "https://steamcommunity.com/tradeoffer/new/?partner=39736114&token=AbCd1234";
    protected const string TronPayout = "TXLAQ63Xg1NAzckPwKHvzw7CSEmLMEqcdj";
    protected const string TronRefund = "TSUj7JoASMqs36TxFnpK9zsHs7wi1ji2vE";
    private const string CooldownKey = "wallet.refund_address_cooldown_hours";

    /// <summary>50.00 USDT, on Ethereum, by <see cref="TwoChannelTestBase.Seller"/>.</summary>
    protected MarketplaceListing Offer { get; private set; } = null!;

    /// <summary>False: the test puts <see cref="Offer"/> on sale itself, or something else with the item.</summary>
    protected virtual bool OfferIsOnSale => true;

    protected StubTradeHold TradeHold { get; } = new();
    protected StubBuyMemory BuyMemory { get; } = new();
    protected StubNetworkFees NetworkFees { get; } = new();
    protected StubNetworks Networks { get; } = new();
    protected StubSanctions Sanctions { get; } = new();

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        await MarketplaceSeed.SetAsync(context, CooldownKey, "24");
        await MarketplaceSeed.SetAsync(context, "wallet.payout_address_cooldown_hours", "24");
        await MarketplaceSeed.SetAsync(context, "new_account_period_days", "30");
        await context.Set<MarketplaceAccount>().Where(a => a.UserId == Seller.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.TradeEligibility, TradeEligibilitySnapshot.ELIGIBLE));
        await MakeBuyerAsync(context, Buyer.Id, BuyerTradeUrl);
        Offer = OfferOf(Seller.Id, Asset);
        if (OfferIsOnSale) context.Add(Offer);
        await context.SaveChangesAsync();
    }

    /// <summary>Old account, trade link, an Ethereum refund address that does not wait.</summary>
    protected static async Task MakeBuyerAsync(AppDbContext context, Guid userId, string tradeUrl)
    {
        context.Add(Refund(userId, BlockchainNetwork.ETHEREUM, BuyerRefund));
        await context.SaveChangesAsync();
        await context.Set<User>().Where(u => u.Id == userId).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.CreatedAt, Now.AddDays(-400))
            .SetProperty(u => u.SteamAccountCreatedAt, Now.AddYears(-5))
            .SetProperty(u => u.SteamTradeUrl, tradeUrl));
    }

    protected static UserWalletAddress Refund(
        Guid userId, BlockchainNetwork network, string address, DateTime? changedAt = null)
    {
        var row = UserWalletAddress.For(network, WalletAddressType.REFUND, address, changedAt ?? Now.AddDays(-30));
        row.UserId = userId;
        return row;
    }

    /// <summary>Another account that may buy; its trade link is its own.</summary>
    protected async Task<User> SaveBuyerAsync(int number)
    {
        var steamId = 76561198000005000 + number;
        var user = new User { Id = Guid.NewGuid(), SteamId = $"{steamId}", SteamDisplayName = $"buyer-{number}" };
        await SaveAsync(user);
        await SaveAsync(new MarketplaceAccount { UserId = user.Id });
        await ChangeAsync(db => MakeBuyerAsync(db, user.Id,
            $"https://steamcommunity.com/tradeoffer/new/?partner={steamId - 76561197960265728}&token=AbCd1234"));
        return user;
    }

    /// <summary>Another account that may sell.</summary>
    protected async Task<User> SaveSellerAsync(int number)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            SteamId = $"{76561198000006000 + number}",
            SteamDisplayName = $"seller-{number}",
        };
        await SaveAsync(user);
        await SaveAsync(new MarketplaceAccount { UserId = user.Id, TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE });
        await ChangeAsync(db => MakeSellerAsync(db, user));
        return user;
    }

    protected MarketplaceListing OfferOf(
        Guid sellerId, string asset, decimal price = 50m, params BlockchainNetwork[] networks)
    {
        var listing = Listing(asset);
        listing.SellerId = sellerId;
        listing.Price = price;
        listing.PublishedAt = Now.AddDays(-1);
        listing.PaintSeed = 412;
        foreach (var network in networks.Length == 0 ? [BlockchainNetwork.ETHEREUM] : networks)
            listing.Networks.Add(new MarketplaceListingNetwork { ListingId = listing.Id, Network = network });
        return listing;
    }

    /// <summary>TRON takes orders, the listing accepts it, and both parties have an address there.</summary>
    protected Task AddTronAsync(decimal price = 50m) => ChangeAsync(async db =>
    {
        await MarketplaceSeed.SetAsync(db, "marketplace.tron.enabled", "true");
        await MarketplaceSeed.SetAsync(db, "marketplace.tron.order_cap", "100000");
        await db.Set<MarketplaceListing>().Where(l => l.Id == Offer.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Price, price));
        await db.Set<UserWalletAddress>().Where(w => w.Network == BlockchainNetwork.TRON).ExecuteDeleteAsync();
        db.Add(new MarketplaceListingNetwork { ListingId = Offer.Id, Network = BlockchainNetwork.TRON });
        db.Add(MarketplaceSeed.Address(Seller.Id, BlockchainNetwork.TRON, TronPayout, Now.AddDays(-30)));
        db.Add(Refund(Buyer.Id, BlockchainNetwork.TRON, TronRefund));
    });

    protected ServiceProvider Buying(
        Action<IServiceCollection>? configure = null, params IInterceptor[] interceptors) => Selling(s =>
    {
        s.AddScoped<Platform.Application.Audit.IAuditLogger, Platform.Application.Audit.AuditLogger>();
        s.AddScoped<IAccountFlagChecker, AccountFlagChecker>();
        s.AddScoped<IReputationScoreCalculator, ReputationScoreCalculator>();
        s.AddSingleton<ITradeUrlParser, TradeUrlParser>();
        s.AddSingleton<ITradeHoldChecker>(TradeHold);
        s.AddSingleton<INetworkFeeQuoteService>(NetworkFees);
        s.Replace(ServiceDescriptor.Singleton<IWalletSanctionsCheck>(Sanctions));
        s.Replace(ServiceDescriptor.Singleton<IBlockchainNetworkAvailability>(Networks));
        s.Replace(ServiceDescriptor.Singleton<IBuyMemory>(BuyMemory));
        configure?.Invoke(s);
    }, interceptors);

    // ---------------- requests ----------------

    /// <param name="total">50.00 + 2 % commission, no network fee on Ethereum.</param>
    protected PlaceOrderRequest Purchase(
        string price = "50.00", string total = "51.00", string? network = "ETHEREUM", Guid? id = null, Guid? listingId = null) =>
        new(id ?? Guid.NewGuid(), listingId ?? Offer.Id, network, price, total);

    protected async Task<OrderAnswer<MarketOrderDto>> BuyAsync(
        ServiceProvider services, PlaceOrderRequest? request, Guid? buyerId = null)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOrderPlacer>()
            .PlaceAsync(buyerId ?? Buyer.Id, request, CancellationToken.None);
    }

    protected Task<OrderAnswer<MarketOrderDto>> BuyAsync(ServiceProvider services, Guid? buyerId = null) =>
        BuyAsync(services, Purchase(), buyerId);

    protected async Task<OrderAnswer<CheckoutDto>> CheckoutAsync(
        ServiceProvider services, Guid? listingId = null, Guid? buyerId = null)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICheckoutService>()
            .GetAsync(buyerId ?? Buyer.Id, listingId ?? Offer.Id, CancellationToken.None);
    }

    /// <summary>"Buy", with the lock held and every check passed when <paramref name="beforeWrite"/> runs.</summary>
    protected async Task<OrderAnswer<MarketOrderDto>> BuyWithTheLockHeldAsync(Func<Task> beforeWrite, PlaceOrderRequest? request = null)
    {
        await using var services = Buying(null, new BeforeSql("INSERT INTO [MarketplaceOrders]", beforeWrite, times: 1));
        return await BuyAsync(services, request ?? Purchase());
    }

    /// <summary>
    /// Buys, stopped while Steam is being read: its first look found nothing in the way.
    /// It goes on to the lock when let go.
    /// </summary>
    protected async Task<(Task<OrderAnswer<MarketOrderDto>> Buy, TaskCompletionSource LetGo)> StartBuyingAsync(
        ServiceProvider services, PlaceOrderRequest? request = null, Guid? buyerId = null)
    {
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Steam.Meanwhile = () =>
        {
            reading.TrySetResult();
            return letGo.Task.WaitAsync(TimeSpan.FromMinutes(1));
        };
        var buy = BuyAsync(services, request ?? Purchase(), buyerId);
        // A request that ends without getting there fails the test, not hangs it.
        await Task.WhenAny(reading.Task, buy);
        Steam.Meanwhile = null;
        return (buy, letGo);
    }

    protected static MarketOrderDto Placed(OrderAnswer<MarketOrderDto> answer)
    {
        Assert.True(answer is { Value: not null, IsNew: true }, answer.Refusal?.Code ?? "not a new order");
        return answer.Value!;
    }

    /// <summary>The details as the client gets them.</summary>
    protected static JsonNode? Details<T>(OrderAnswer<T> answer) where T : class =>
        JsonSerializer.SerializeToNode(answer.Refusal?.Details, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    // ---------------- rows ----------------

    protected async Task<List<MarketplaceOrder>> OrdersAsync()
    {
        await using var db = CreateContext();
        return await db.Set<MarketplaceOrder>().AsNoTracking().ToListAsync();
    }

    protected Task ChangeBuyerAsync(Action<User> change) =>
        ChangeAsync(async db => change(await db.Set<User>().SingleAsync(u => u.Id == Buyer.Id)));

    protected Task ChangeOfferAsync(Action<MarketplaceListing> change) =>
        ChangeAsync(async db => change(await db.Set<MarketplaceListing>().SingleAsync(l => l.Id == Offer.Id)));

    protected static FraudFlag Flag(Guid userId) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        Scope = FraudFlagScope.ACCOUNT_LEVEL,
        Type = FraudFlagType.MULTI_ACCOUNT,
        Details = "{}",
        Status = ReviewStatus.PENDING,
    };

    /// <summary>An order of the buyer's with another item of its own; ended ones are closed at <paramref name="closedAt"/>.</summary>
    protected async Task<MarketplaceOrder> SaveOtherOrderAsync(
        Guid? sellerId = null, MarketplaceOrderCloseReason? closeReason = null, DateTime? closedAt = null)
    {
        var listing = OfferOf(sellerId ?? Seller.Id, $"77{Random.Shared.NextInt64(100_000_000, 999_999_999)}");
        listing.Status = MarketplaceListingStatus.CLOSED;
        (listing.CloseReason, listing.ClosedAt) = (MarketplaceListingCloseReason.SELLER_REMOVED, Now);
        await SaveAsync(listing);
        var order = Order(listing);
        order.SellerId = listing.SellerId;
        if (closeReason is not null)
        {
            (order.Status, order.CloseReason, order.ClosedAt) = (MarketplaceOrderStatus.CLOSED, closeReason, closedAt ?? Now);
            order.BuyerTradeUrl = null;
            FillReason(order);
        }
        return await SaveAsync(order);
    }

    /// <summary>What the table asks for with some closing reasons (06 §3.33).</summary>
    protected static void FillReason(MarketplaceOrder order)
    {
        order.CloseDetail = order.CloseReason is MarketplaceOrderCloseReason.SELLER_SIDE_BLOCK
            or MarketplaceOrderCloseReason.SELLER_INVENTORY_PRIVATE or MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK
            ? "MOBILE_AUTHENTICATOR_REQUIRED" : null;
        order.CloseNote = order.CloseReason == MarketplaceOrderCloseReason.ADMIN_CANCELLED ? Note : null;
        if (order.CloseReason == MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED)
            order.RestrictedParty ??= MarketplaceRestrictedParty.BUYER;
    }

    /// <summary>A transaction the buyer's order became.</summary>
    protected async Task<Transaction> SavePurchaseAsync(
        TransactionStatus status, DateTime? cancelledAt = null, DateTime? paidAt = null,
        TransactionChannel channel = TransactionChannel.MARKETPLACE)
    {
        var transaction = MarketplaceSeed.Sale(Admin.Id, status, channel, buyerId: Buyer.Id);
        if (cancelledAt is not null) transaction.CancelledAt = cancelledAt;
        transaction.PaymentReceivedAt = paidAt;
        return await SaveAsync(transaction);
    }

    /// <summary>Exactly one order, for the offer, and the listing belongs to it.</summary>
    protected async Task<MarketplaceOrder> AssertOneOrderAsync()
    {
        var order = Assert.Single(await OrdersAsync());
        var listing = await ReadListingAsync(Offer.Id);
        Assert.Equal((MarketplaceListingStatus.RESERVED, order.Id), (listing.Status, listing.ActiveOrderId));
        Assert.Equal(order.Id, Assert.Single(Published<MarketplaceOrderCreatedEvent>().DistinctBy(e => e.OrderId)).OrderId);
        return order;
    }

    // ---------------- stand-ins ----------------

    protected sealed class StubTradeHold : ITradeHoldChecker
    {
        private int _asked;

        public int Asked => _asked;

        public TradeHoldResult Result { get; set; } = new(Available: true, Active: true, SetupGuideUrl: null);

        public Task<TradeHoldResult> CheckAsync(string steamId64, string tradeOfferAccessToken, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _asked);
            return Task.FromResult(Result);
        }
    }

    /// <summary>Counts and marks as the real one does, without a time limit.</summary>
    protected sealed class StubBuyMemory : IBuyMemory
    {
        private readonly ConcurrentDictionary<(Guid, Guid), Guid> _running = new();
        private int _failed;

        public int BlockedFor { get; set; }

        /// <summary>False: every request is let in, as when Redis is off.</summary>
        public bool IsOn { get; set; } = true;

        /// <summary>Attempts written down since the last look.</summary>
        public int TakeFailed() => Interlocked.Exchange(ref _failed, 0);

        public int Running => _running.Count;

        /// <summary>The limits the attempts were compared with.</summary>
        public ConcurrentBag<int> LimitsAsked { get; } = [];

        public Task<int> BlockedForSecondsAsync(Guid buyerId, int limit)
        {
            LimitsAsked.Add(limit);
            return Task.FromResult(BlockedFor);
        }

        public Task RecordFailedAttemptAsync(Guid buyerId, int limit)
        {
            Interlocked.Increment(ref _failed);
            return Task.CompletedTask;
        }

        public Task<bool> TryStartAsync(RunningRequest request) =>
            Task.FromResult(!IsOn || _running.TryAdd((request.BuyerId, request.ClientRequestId), request.Mark));

        public Task FinishAsync(RunningRequest request)
        {
            _running.TryRemove(new((request.BuyerId, request.ClientRequestId), request.Mark));
            return Task.CompletedTask;
        }
    }

    protected sealed class StubNetworkFees : INetworkFeeQuoteService
    {
        private int _asked;

        public int Asked => _asked;

        /// <summary>What happens while the fee is asked for: after the networks were looked at, before the addresses.</summary>
        public Func<Task>? Meanwhile { get; set; }

        public decimal Ethereum { get; set; }
        public decimal Tron { get; set; } = 1.37m;

        public async Task<NetworkFeeQuote> GetBuyerNetworkFeeAsync(
            BlockchainNetwork network, StablecoinType token, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _asked);
            if (Meanwhile is not null) await Meanwhile();
            return new NetworkFeeQuote(
                network, network == BlockchainNetwork.TRON ? Tron : Ethereum, NetworkFeeSource.RuntimeEstimate);
        }
    }

    protected sealed class StubNetworks : IBlockchainNetworkAvailability
    {
        public BlockchainNetwork? Down { get; set; }

        public bool IsOpenForNewTransactions(BlockchainNetwork network) => network != Down;

        public IReadOnlyList<BlockchainNetwork> OpenForNewTransactions() =>
            Enum.GetValues<BlockchainNetwork>().Where(IsOpenForNewTransactions).ToList();
    }

    protected sealed class StubSanctions : IWalletSanctionsCheck
    {
        public string? Address { get; set; }

        public Task<WalletSanctionsDecision> EvaluateAsync(
            BlockchainNetwork network, string walletAddress, CancellationToken cancellationToken) =>
            Task.FromResult(string.Equals(walletAddress, Address, StringComparison.OrdinalIgnoreCase)
                ? WalletSanctionsDecision.Match("test")
                : WalletSanctionsDecision.NoMatch());
    }
}
