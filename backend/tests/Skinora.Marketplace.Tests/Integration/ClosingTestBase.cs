using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Shared.Sanctions;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T194 — orders that wait for their seller, as "Buy" leaves them, and the real closing code
/// over a real SQL Server. The outbox is the table itself, so an event of something that was
/// rolled back is not there. The sanctions list is the real one too.
/// </summary>
public abstract class ClosingTestBase : BuyingTestBase
{
    private int _asset;

    protected override bool OfferIsOnSale => false;

    protected StubStops Stops { get; } = new();

    protected ServiceProvider Closing(
        Action<IServiceCollection>? configure = null, params IInterceptor[] interceptors) => Buying(s =>
    {
        s.Replace(ServiceDescriptor.Scoped<IOutboxService, TableOutbox>());
        s.Replace(ServiceDescriptor.Singleton<IPlatformStops>(Stops));
        s.AddScoped<ISanctionedAddressLookup, SanctionedAddressLookup>();
        s.Replace(ServiceDescriptor.Scoped<IWalletSanctionsCheck, DbWalletSanctionsCheck>());
        configure?.Invoke(s);
    }, interceptors);

    protected DateTime Current => Clock.GetUtcNow().UtcDateTime;

    // ---------------- requests ----------------

    protected static async Task<TResult> WithAsync<TService, TResult>(
        ServiceProvider services, Func<TService, Task<TResult>> run) where TService : notnull
    {
        await using var scope = services.CreateAsyncScope();
        return await run(scope.ServiceProvider.GetRequiredService<TService>());
    }

    /// <summary>The order's own transaction, under both locks.</summary>
    protected static Task<MarketplaceOrderCloseReason?> CloseAsync(
        ServiceProvider services, Guid orderId, OrderClosing closing) =>
        WithAsync<OrderCloser, MarketplaceOrderCloseReason?>(
            services, c => c.CloseAsync(orderId, (_, _, _) => Task.FromResult<OrderClosing?>(closing), default));

    protected static Task<MarketplaceOrderCloseReason?> CloseAsync(
        ServiceProvider services, Guid orderId, MarketplaceOrderCloseReason reason) =>
        CloseAsync(services, orderId, OrderClosing.Because(reason));

    protected static Task<OrderAnswer<OrderStoppedDto>> RejectAsync(ServiceProvider services, MarketplaceOrder order) =>
        WithAsync<IOrderStops, OrderAnswer<OrderStoppedDto>>(services, s => s.RejectAsync(order.SellerId, order.Id, default));

    protected static Task<OrderAnswer<OrderStoppedDto>> WithdrawAsync(ServiceProvider services, MarketplaceOrder order) =>
        WithAsync<IOrderStops, OrderAnswer<OrderStoppedDto>>(services, s => s.WithdrawAsync(order.BuyerId, order.Id, default));

    /// <summary>One run of the 30-second job, in a scope of its own as Hangfire gives it.</summary>
    protected static async Task RunDeadlinesAsync(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IOrderDeadlines>().RunAsync(default);
    }

    protected static async Task InTransactionAsync(ServiceProvider services, Func<IServiceProvider, Task> run)
    {
        await using var scope = services.CreateAsyncScope();
        await using var transaction =
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.BeginTransactionAsync();
        await run(scope.ServiceProvider);
        await transaction.CommitAsync();
    }

    // ---------------- rows ----------------

    /// <summary>An order of 30 minutes, placed now, with its reserved listing.</summary>
    protected async Task<MarketplaceOrder> WaitAsync(
        Guid? buyerId = null, Guid? sellerId = null, string? asset = null, Action<MarketplaceOrder>? change = null)
    {
        var listing = await SaveAsync(OfferOf(
            sellerId ?? Seller.Id, asset ?? $"66{Interlocked.Increment(ref _asset):D9}"));
        var order = Order(listing);
        (order.SellerId, order.BuyerId) = (listing.SellerId, buyerId ?? Buyer.Id);
        order.ApprovalDeadline = Current.AddMinutes(30);
        change?.Invoke(order);
        await SaveAsync(order);
        await ChangeAsync(async db =>
        {
            // Saving stamped it with the real clock.
            var created = order.ApprovalDeadline.AddMinutes(-30);
            await db.Set<MarketplaceOrder>().Where(o => o.Id == order.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.CreatedAt, created));
            await db.Set<MarketplaceListing>().Where(l => l.Id == listing.Id).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Status, MarketplaceListingStatus.RESERVED)
                .SetProperty(l => l.ActiveOrderId, order.Id));
        });
        return await ReadOrderAsync(order.Id);
    }

    /// <summary>Another item of the seller's on sale.</summary>
    protected Task<MarketplaceListing> OnSaleAsync(Guid? sellerId = null, decimal price = 50m, string? asset = null) =>
        SaveAsync(OfferOf(sellerId ?? Seller.Id, asset ?? $"67{Interlocked.Increment(ref _asset):D9}", price));

    protected async Task<List<Guid>> SaveBuyersAsync(int count)
    {
        var buyers = new List<Guid>();
        for (var i = 0; i < count; i++) buyers.Add((await SaveBuyerAsync(i)).Id);
        return buyers;
    }

    protected Task<MarketplaceOrder> ReadOrderAsync(Guid id) => ReadAsync<MarketplaceOrder>(o => o.Id == id);

    protected Task<MarketplaceAccount> AccountAsync(Guid? userId = null)
    {
        var id = userId ?? Seller.Id;
        return ReadAsync<MarketplaceAccount>(a => a.UserId == id);
    }

    protected async Task<List<MarketplaceSellerFault>> FaultsAsync()
    {
        await using var db = CreateContext();
        return await db.Set<MarketplaceSellerFault>().AsNoTracking().OrderBy(f => f.OccurredAt).ToListAsync();
    }

    protected async Task<List<T>> EventsAsync<T>() where T : IDomainEvent
    {
        await using var db = CreateContext();
        return (await db.Set<OutboxMessage>().AsNoTracking().Where(m => m.EventType == typeof(T).Name).ToListAsync())
            .Select(m => System.Text.Json.JsonSerializer.Deserialize<T>(m.Payload)!).ToList();
    }

    protected Task<List<MarketplaceOrderClosedEvent>> ClosedEventsAsync() => EventsAsync<MarketplaceOrderClosedEvent>();

    protected async Task<List<MarketplaceListingsHiddenReason>> HiddenNoticesAsync() =>
        (await EventsAsync<MarketplaceListingsHiddenEvent>()).Select(e => e.Reason).ToList();

    /// <summary>What somebody who looks at the list sees.</summary>
    protected static Task<List<Guid>> VisibleAsync(ServiceProvider services) =>
        WithAsync<IServiceProvider, List<Guid>>(services, async scoped =>
        {
            var terms = await scoped.GetRequiredService<IMarketplaceTermsProvider>().GetAsync(default);
            return await scoped.GetRequiredService<IListingPublication>()
                .PublishedListings(terms).Select(l => l.Listing.Id).ToListAsync();
        });

    /// <summary>How often this buyer may still withdraw today.</summary>
    protected static Task<BuyerStanding> StandingAsync(ServiceProvider services, Guid buyerId) =>
        WithAsync<IServiceProvider, BuyerStanding>(services, async scoped =>
        {
            var terms = await scoped.GetRequiredService<IMarketplaceTermsProvider>().GetAsync(default);
            return (await scoped.GetRequiredService<BuyerStandingReader>().ReadAsync(buyerId, terms, default))!;
        });

    /// <summary>
    /// Closed exactly once, with everything that belongs to it: the listing no longer held,
    /// one event, no trade link, at most one fault.
    /// </summary>
    protected async Task<MarketplaceOrder> AssertClosedOnceAsync(Guid orderId, params MarketplaceOrderCloseReason[] either)
    {
        var order = await ReadOrderAsync(orderId);
        Assert.Equal((MarketplaceOrderStatus.CLOSED, null), (order.Status, order.BuyerTradeUrl));
        Assert.Contains(order.CloseReason!.Value, either);
        var listing = await ReadListingAsync(order.ListingId);
        Assert.NotEqual(MarketplaceListingStatus.RESERVED, listing.Status);
        Assert.Null(listing.ActiveOrderId);
        var told = Assert.Single(await ClosedEventsAsync(), e => e.OrderId == orderId);
        Assert.Equal(order.CloseReason, told.CloseReason);
        return order;
    }

    /// <summary>Still waiting, its listing held, and nothing told or counted.</summary>
    protected async Task AssertUntouchedAsync(MarketplaceOrder before)
    {
        var order = await ReadOrderAsync(before.Id);
        Assert.Equal(
            (MarketplaceOrderStatus.AWAITING_SELLER, before.BuyerTradeUrl, before.ApprovalDeadline),
            (order.Status, order.BuyerTradeUrl, order.ApprovalDeadline));
        var listing = await ReadListingAsync(before.ListingId);
        Assert.Equal((MarketplaceListingStatus.RESERVED, before.Id), (listing.Status, listing.ActiveOrderId));
        Assert.DoesNotContain(await ClosedEventsAsync(), e => e.OrderId == before.Id);
        Assert.DoesNotContain(await FaultsAsync(), f => f.OrderId == before.Id);
    }

    protected static UserWalletAddress Payout(Guid userId, BlockchainNetwork network, string address) =>
        MarketplaceSeed.Address(userId, network, address, Now.AddDays(-30));

    // ---------------- stand-ins ----------------

    protected sealed class StubStops : IPlatformStops
    {
        public PlatformStops Now { get; set; } = new(Maintenance: false, SteamOutage: false);

        public Task<PlatformStops> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Now);
    }

    /// <summary>
    /// The <paramref name="number"/>th command outside a transaction fails as a deadlock's victim
    /// does, and the same command after it until it has failed <paramref name="times"/> times.
    /// </summary>
    protected sealed class PlainReadVictim(int number, int times) : DbCommandInterceptor
    {
        private int _seen;
        private int _failed;

        /// <summary>The command that was chosen; null when there were not so many.</summary>
        public string? Text { get; private set; }

        private void Count(DbCommand command)
        {
            if (command.Transaction is not null) return;
            if (++_seen == number) Text = command.CommandText;
            if (Text is null || command.CommandText != Text || _failed >= times) return;
            _failed++;
            throw VictimAt.Error();
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }
    }
}
