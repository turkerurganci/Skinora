using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.API.Services.AdminSanctions;
using Skinora.Fraud.Domain.Entities;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Sanctions;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>
/// T194 (6 — ⚠ GÜVENLİK, doğrulama S1-1) — AD23 and the owner of an address that is only in an
/// order: whatever fails or comes in between, the same request again flags them (05 §12.6,
/// 07 §9.24). P2P's twin is <c>SanctionsScanRepeatTests</c>.
/// </summary>
public class OrderSanctionsScanTests : MarketReadTestBase
{
    private const string OnEthereum = "0x3f5ce5fbfe3e9af3971dd833d26ba9b5c936f0be";
    private const string OnTron = "TXLAQ63Xg1NAzckPwKHvzw7CSEmLMEqcdj";

    private readonly SellingStandIns _steam = new();
    private User _seller = null!;
    private User _buyer = null!;
    private MarketplaceOrder _order = null!;

    protected override void Configure(IServiceCollection services) => _steam.Register(services);

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        _seller = await MarketplaceSeed.SellerAsync(context);
        _buyer = await MarketplaceSeed.BuyerAsync(context);
        var product = MarketplaceSeed.Product();
        var listing = MarketplaceSeed.Listing(_seller, product);
        context.AddRange(product, listing);
        await context.SaveChangesAsync();
        _order = MarketplaceSeed.Order(listing, _buyer.Id);
        context.Add(_order);
        await context.SaveChangesAsync();
        (listing.Status, listing.ActiveOrderId) = (MarketplaceListingStatus.RESERVED, _order.Id);
        await context.SaveChangesAsync();
    }

    private static string AddressOn(BlockchainNetwork network) =>
        network == BlockchainNetwork.TRON ? OnTron : OnEthereum;

    /// <summary>The address is one party's in the order, and in no profile.</summary>
    private Task PinAsync(BlockchainNetwork network, bool sellers, string? address = null)
    {
        var (listed, other) = (address ?? AddressOn(network), network == BlockchainNetwork.TRON
            ? MarketplaceSeed.TronAddress : MarketplaceSeed.BuyerRefundAddress);
        return ChangeAsync(db => db.Set<MarketplaceOrder>().ExecuteUpdateAsync(s => s
            .SetProperty(o => o.Network, network)
            .SetProperty(o => o.SellerPayoutAddress, sellers ? listed : other)
            .SetProperty(o => o.BuyerRefundAddress, sellers ? other : listed)));
    }

    /// <summary>AD23 with the host's own services, except what <paramref name="part"/> puts in their place.</summary>
    private async Task<AddSanctionedAddressStatus> ListAsync(
        BlockchainNetwork network, Func<IServiceProvider, object>? part = null)
    {
        await using var scope = Services.CreateAsyncScope();
        object[] parts = part is null ? [] : [part(scope.ServiceProvider)];
        return (await ActivatorUtilities.CreateInstance<AdminSanctionsService>(scope.ServiceProvider, parts).AddAsync(
            _seller.Id, new AddSanctionedAddressRequest(AddressOn(network), $"{network}", "MANUAL", "T194"), null, default)).Status;
    }

    private async Task UnlistAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var listed = await Context.Set<Platform.Domain.Entities.SanctionedAddress>().AsNoTracking().SingleAsync(s => s.IsActive);
        Assert.Equal(DeactivateSanctionedAddressStatus.Deactivated,
            (await scope.ServiceProvider.GetRequiredService<IAdminSanctionsService>()
                .DeactivateAsync(_seller.Id, listed.Id, null, default)).Status);
    }

    private async Task RunDeadlinesAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IOrderDeadlines>().RunAsync(default);
    }

    private async Task<MarketplaceOrder> ReadOrderAsync()
    {
        await using var db = CreateContext();
        return await db.Set<MarketplaceOrder>().AsNoTracking().SingleAsync();
    }

    private async Task<List<Guid>> FlaggedAsync()
    {
        await using var db = CreateContext();
        return await db.Set<FraudFlag>().AsNoTracking()
            .Where(f => f.Type == FraudFlagType.SANCTIONS_MATCH).Select(f => f.UserId).ToListAsync();
    }

    private Guid Owner(bool sellers) => (sellers ? _seller : _buyer).Id;

    // ---------------- what did not finish ----------------

    /// <summary>
    /// The owner could not be flagged and the order closed all the same. The same request again
    /// finds the owner behind the closed order; a third one writes nothing.
    /// </summary>
    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM, true)]
    [InlineData(BlockchainNetwork.ETHEREUM, false)]
    [InlineData(BlockchainNetwork.TRON, true)]
    [InlineData(BlockchainNetwork.TRON, false)]
    public async Task A_Failing_Owner_Is_Flagged_By_The_Second_Request(BlockchainNetwork network, bool sellers)
    {
        await PinAsync(network, sellers);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ListAsync(network, _ => new NobodyCanBeFlagged()));
        // One's failure does not keep the order open.
        Assert.Equal(MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED, (await ReadOrderAsync()).CloseReason);
        Assert.Empty(await FlaggedAsync());

        for (var repeat = 0; repeat < 2; repeat++)
        {
            Assert.Equal(AddSanctionedAddressStatus.AlreadyListed, await ListAsync(network));
            Assert.Equal([Owner(sellers)], await FlaggedAsync());
        }
    }

    /// <summary>The 30-second job comes between the listing and the scan; nothing fails.</summary>
    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM, true)]
    [InlineData(BlockchainNetwork.TRON, false)]
    public async Task An_Order_The_Job_Closes_Before_The_Scan_Still_Names_Its_Owner(BlockchainNetwork network, bool sellers)
    {
        await PinAsync(network, sellers);

        Assert.Equal(AddSanctionedAddressStatus.Added,
            await ListAsync(network, s => new Orders(s.GetRequiredService<IRestrictedOrders>()) { BeforeOwners = RunDeadlinesAsync }));

        Assert.Equal(MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED, (await ReadOrderAsync()).CloseReason);
        Assert.Equal([Owner(sellers)], await FlaggedAsync());
    }

    /// <summary>
    /// An approval makes a transaction of the order between the two looks. The orders are read
    /// first: what is no order any more is a transaction by the time those are read.
    /// </summary>
    [Fact]
    public async Task An_Order_That_Becomes_A_Transaction_During_The_Scan_Is_Found_And_Frozen()
    {
        await PinAsync(BlockchainNetwork.ETHEREUM, sellers: true);

        Assert.Equal(AddSanctionedAddressStatus.Added, await ListAsync(BlockchainNetwork.ETHEREUM,
            s => new Orders(s.GetRequiredService<IRestrictedOrders>()) { BeforeOwners = ApproveAsync }));

        Assert.Equal([_seller.Id], await FlaggedAsync());
        await using var check = CreateContext();
        Assert.True((await check.Set<Transaction>().AsNoTracking().SingleAsync()).IsOnHold);

        Task ApproveAsync() => ChangeAsync(async db =>
        {
            var sale = MarketplaceSeed.Sale(
                _seller.Id, TransactionStatus.SELLER_CONFIRMED, TransactionChannel.MARKETPLACE, buyerId: _buyer.Id);
            (sale.Id, sale.Network, sale.SellerPayoutAddress) = (_order.Id, BlockchainNetwork.ETHEREUM, OnEthereum);
            db.Add(sale);
            await db.Set<MarketplaceOrder>().ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, MarketplaceOrderStatus.CONVERTED)
                .SetProperty(o => o.ConvertedAt, DateTime.UtcNow));
        });
    }

    /// <summary>07 §9.24 — what could not be closed fails the request, though every owner is flagged.</summary>
    [Fact]
    public async Task An_Order_That_Cannot_Be_Closed_Fails_The_Request_And_The_Second_One_Closes_It()
    {
        await PinAsync(BlockchainNetwork.ETHEREUM, sellers: true);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ListAsync(BlockchainNetwork.ETHEREUM,
            s => new Orders(s.GetRequiredService<IRestrictedOrders>()) { InsteadOfClosing = () => throw new TimeoutException() }));

        Assert.Contains("Repeat the request", error.Message, StringComparison.Ordinal);
        Assert.Equal([_seller.Id], await FlaggedAsync());
        Assert.Equal(MarketplaceOrderStatus.AWAITING_SELLER, (await ReadOrderAsync()).Status);

        Assert.Equal(AddSanctionedAddressStatus.AlreadyListed, await ListAsync(BlockchainNetwork.ETHEREUM));
        Assert.Equal(MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED, (await ReadOrderAsync()).CloseReason);
        Assert.Single(await FlaggedAsync());
    }

    // ---------------- what was over before ----------------

    /// <summary>An order that had ended before the address was listed says nothing of today.</summary>
    [Fact]
    public async Task An_Order_That_Ended_Before_The_Listing_Flags_Nobody()
    {
        await PinAsync(BlockchainNetwork.ETHEREUM, sellers: true);
        await CloseOrderAsync();

        Assert.Equal(AddSanctionedAddressStatus.Added, await ListAsync(BlockchainNetwork.ETHEREUM));
        Assert.Equal(AddSanctionedAddressStatus.AlreadyListed, await ListAsync(BlockchainNetwork.ETHEREUM));

        Assert.Empty(await FlaggedAsync());
    }

    /// <summary>
    /// Off the list and on it again is a new listing: an order that ended in between, or during
    /// the first one, had ended before this one.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_The_Listing_In_Force_Counts(bool endedDuringTheFirst)
    {
        // Listed while the order holds another address, so the first listing finds nobody.
        await PinAsync(BlockchainNetwork.ETHEREUM, sellers: true, MarketplaceSeed.EthereumAddress.ToLowerInvariant());
        Assert.Equal(AddSanctionedAddressStatus.Added, await ListAsync(BlockchainNetwork.ETHEREUM));
        await ChangeAsync(db => db.Set<Platform.Domain.Entities.SanctionedAddress>().ExecuteUpdateAsync(s => s
            .SetProperty(a => a.ListedAt, a => a.ListedAt.AddMinutes(-10))
            .SetProperty(a => a.CreatedAt, a => a.CreatedAt.AddMinutes(-10))));
        if (!endedDuringTheFirst) await UnlistAsync();
        await CloseOrderAsync();
        await PinAsync(BlockchainNetwork.ETHEREUM, sellers: true);
        if (endedDuringTheFirst) await UnlistAsync();

        Assert.Equal(AddSanctionedAddressStatus.Added, await ListAsync(BlockchainNetwork.ETHEREUM));

        Assert.Empty(await FlaggedAsync());
    }

    /// <summary>
    /// One of the row's two dates may lie far back: a source's own date, or the empty creation
    /// date of an old row (06 §3.25). The later one is when the address came on the list here.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Of_The_Two_Dates_Of_A_Listing_The_Later_Counts(bool isSourceDateOld)
    {
        await PinAsync(BlockchainNetwork.ETHEREUM, sellers: true);
        await CloseOrderAsync();
        Assert.Equal(AddSanctionedAddressStatus.Added, await ListAsync(BlockchainNetwork.ETHEREUM));
        var longAgo = new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await ChangeAsync(db => db.Set<Platform.Domain.Entities.SanctionedAddress>().ExecuteUpdateAsync(s => s
            .SetProperty(a => a.ListedAt, a => isSourceDateOld ? longAgo : a.ListedAt)
            .SetProperty(a => a.CreatedAt, a => isSourceDateOld ? a.CreatedAt : longAgo)));

        Assert.Equal(AddSanctionedAddressStatus.AlreadyListed, await ListAsync(BlockchainNetwork.ETHEREUM));

        Assert.Empty(await FlaggedAsync());
    }

    /// <summary>Two minutes ago: longer than a closing may take (05 §12.6).</summary>
    private Task CloseOrderAsync() => ChangeAsync(async db =>
    {
        await db.Set<MarketplaceListing>().ExecuteUpdateAsync(s => s
            .SetProperty(l => l.Status, MarketplaceListingStatus.ACTIVE)
            .SetProperty(l => l.ActiveOrderId, (Guid?)null));
        await db.Set<MarketplaceOrder>().ExecuteUpdateAsync(s => s
            .SetProperty(o => o.Status, MarketplaceOrderStatus.CLOSED)
            .SetProperty(o => o.CloseReason, MarketplaceOrderCloseReason.BUYER_WITHDREW)
            .SetProperty(o => o.ClosedAt, DateTime.UtcNow.AddMinutes(-2)));
    });

    // ---------------- stand-ins ----------------

    private sealed class NobodyCanBeFlagged : ISanctionsViolationHandler
    {
        public Task RecordWalletAttemptAsync(
            Guid userId, string attemptedAddress, string matchedList, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task RecordLoginAttemptAsync(string steamId64, string matchedList, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task RecordRetroactiveMatchAsync(
            Guid userId, string matchedAddress, string matchedList, CancellationToken cancellationToken) =>
            throw new TimeoutException("This owner cannot be flagged now.");
    }

    /// <summary>The real ones, with something in between.</summary>
    private sealed class Orders(IRestrictedOrders real) : IRestrictedOrders
    {
        public Func<Task>? BeforeOwners { get; init; }

        public Func<Task>? InsteadOfClosing { get; init; }

        public async Task<IReadOnlyCollection<Guid>> FindAddressOwnersAsync(
            BlockchainNetwork network, string address, DateTime listedAt, CancellationToken cancellationToken)
        {
            if (BeforeOwners is not null) await BeforeOwners();
            return await real.FindAddressOwnersAsync(network, address, listedAt, cancellationToken);
        }

        public Task CloseForAddressAsync(BlockchainNetwork network, string address, CancellationToken cancellationToken) =>
            InsteadOfClosing is not null ? InsteadOfClosing() : real.CloseForAddressAsync(network, address, cancellationToken);

        public Task CloseForUserAsync(Guid userId, CancellationToken cancellationToken) =>
            real.CloseForUserAsync(userId, cancellationToken);

        public Task CloseAllAsync(CancellationToken cancellationToken) => real.CloseAllAsync(cancellationToken);
    }
}
