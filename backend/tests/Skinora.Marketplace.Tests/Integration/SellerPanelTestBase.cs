using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Skinora.Fraud.Domain.Entities;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Notifications;
using Skinora.Shared.Outbox;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T191 — a seller whose listings are on sale. The outbox is the table itself: an event
/// that must live and die with its transaction is looked for there.
/// </summary>
public abstract class SellerPanelTestBase : SellingTestBase
{
    protected const string Second = "27348562892";
    protected const string Third = "27348562893";
    protected static readonly DateTime NewEnd = Now.AddDays(30);

    protected HashSet<Guid> Reachable { get; } = [];

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        await context.Set<MarketplaceAccount>().ExecuteUpdateAsync(s => s
            .SetProperty(a => a.TradeEligibility, TradeEligibilitySnapshot.ELIGIBLE)
            .SetProperty(a => a.TradeEligibilityCheckedAt, Now));
        await context.Set<MarketplaceProduct>().ExecuteUpdateAsync(s => s
            .SetProperty(p => p.Exterior, MarketplaceItemExterior.FIELD_TESTED));
    }

    protected ServiceProvider Panel(Action<IServiceCollection>? configure = null, params IInterceptor[] interceptors) =>
        Selling(s =>
        {
            s.Replace(ServiceDescriptor.Scoped<IOutboxService, TableOutbox>());
            s.AddScoped<IReputationScoreCalculator, ReputationScoreCalculator>();
            s.AddSingleton(Mock.Of<IExternalNotificationReach>(r =>
                r.HasChannelAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()) == Task.FromResult(false)));
            configure?.Invoke(s);
        }, interceptors);

    // ---------------- requests ----------------

    protected static async Task<TResult> WithAsync<TService, TResult>(
        ServiceProvider services, Func<TService, Task<TResult>> run) where TService : notnull
    {
        await using var scope = services.CreateAsyncScope();
        return await run(scope.ServiceProvider.GetRequiredService<TService>());
    }

    protected static T Value<T>(SellingAnswer<T> answer) where T : class
    {
        Assert.True(answer.Value is not null, answer.Refusal?.Code ?? "account gone");
        return answer.Value;
    }

    protected Task<SellingAnswer<ChangePricesDto>> ChangePricesAsync(
        ServiceProvider services, ChangePricesRequest? request, Guid? sellerId = null) =>
        WithAsync<IListingPriceChanger, SellingAnswer<ChangePricesDto>>(
            services, s => s.ChangeAsync(sellerId ?? Seller.Id, request, default));

    protected static ChangePricesRequest SetPrice(
        Guid listingId, string price, string expected = "50.00", bool review = false, bool preview = false) =>
        new(preview, "SET", null, [new ChangePriceItem(listingId, price, expected)], review);

    protected async Task<ChangedPriceDto> SetPriceAsync(
        ServiceProvider services, Guid listingId, string price, string expected = "50.00", bool review = false) =>
        Assert.Single(Value(await ChangePricesAsync(services, SetPrice(listingId, price, expected, review))).Results);

    protected Task<SellingAnswer<ExtendedDto>> ExtendAsync(
        ServiceProvider services, ExtendRequest? request, Guid? sellerId = null) =>
        WithAsync<IListingKeeper, SellingAnswer<ExtendedDto>>(
            services, s => s.ExtendAsync(sellerId ?? Seller.Id, request, default));

    protected Task<SellingAnswer<RemovedListingDto>> RemoveAsync(
        ServiceProvider services, Guid? listingId, Guid? sellerId = null) =>
        WithAsync<IListingKeeper, SellingAnswer<RemovedListingDto>>(
            services, s => s.RemoveAsync(sellerId ?? Seller.Id, listingId, default));

    protected Task<SellingAnswer<SellerPanelDto>> OverviewAsync(ServiceProvider services, Guid? sellerId = null) =>
        WithAsync<ISellerPanelService, SellingAnswer<SellerPanelDto>>(
            services, s => s.GetOverviewAsync(sellerId ?? Seller.Id, default));

    protected Task<SellingAnswer<MarketPageDto<SellerListingDto>>> ListAsync(
        ServiceProvider services, string? state = null, string? assetIds = null, string? page = null,
        string? pageSize = null, Guid? sellerId = null) =>
        WithAsync<ISellerPanelService, SellingAnswer<MarketPageDto<SellerListingDto>>>(
            services, s => s.ListAsync(
                sellerId ?? Seller.Id, new SellerListingsRequest(state, assetIds, page, pageSize), default));

    protected Task<SellingAnswer<AvailabilityDto>> SwitchAsync(ServiceProvider services, bool? isSelling) =>
        WithAsync<ISellerAvailability, SellingAnswer<AvailabilityDto>>(
            services, s => s.SetAsync(Seller.Id, new AvailabilityRequest(isSelling), default));

    protected Task<SellingAnswer<SellingReopenedDto>> ReopenSellingAsync(ServiceProvider services) =>
        WithAsync<ISellerAvailability, SellingAnswer<SellingReopenedDto>>(
            services, s => s.ReopenAsync(Seller.Id, default));

    protected static Task<bool> RefreshAsync(ServiceProvider services, Guid sellerId, SellerInventory inventory) =>
        WithAsync<SellerInventoryRefresh, bool>(services, s => s.ApplyAsync(sellerId, inventory, default));

    protected static async Task RunLifetimeAsync(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MarketplaceListingLifetimeJob>().ExecuteAsync();
    }

    /// <summary>One step of a listing in its own transaction, the way an order takes it.</summary>
    protected async Task<bool> StepAsync(
        ServiceProvider services, Func<ListingTransitions, Task<bool>> step, Guid? sellerId = null)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await scope.ServiceProvider.GetRequiredService<Skinora.Marketplace.Application.Accounts.IMarketplaceAccounts>()
            .LockAsync([sellerId ?? Seller.Id], default);
        var done = await step(scope.ServiceProvider.GetRequiredService<ListingTransitions>());
        if (done) await transaction.CommitAsync();
        return done;
    }

    // ---------------- rows ----------------

    protected Task<MarketplaceListing> OnSaleAsync(
        string asset = Asset, decimal price = 50m, Guid? sellerId = null, Action<MarketplaceListing>? change = null)
    {
        var listing = Listing(asset);
        (listing.Price, listing.SellerId, listing.PublishedAt) = (price, sellerId ?? Seller.Id, Now.AddDays(-5));
        listing.ExpiresAt = Now.AddDays(25);
        listing.ItemTraceKey = TraceOf(asset);
        listing.Networks.Add(new MarketplaceListingNetwork { ListingId = listing.Id, Network = BlockchainNetwork.ETHEREUM });
        change?.Invoke(listing);
        return SaveAsync(listing);
    }

    protected async Task<MarketplaceListing> InReviewAsync(string asset = Asset, Guid? sellerId = null)
    {
        var listing = await OnSaleAsync(asset, sellerId: sellerId, change: l =>
            (l.Status, l.ExpiresAt) = (MarketplaceListingStatus.IN_REVIEW, null));
        await SaveAsync(new MarketplaceReview
        {
            Id = Guid.NewGuid(),
            SellerId = listing.SellerId,
            ListingId = listing.Id,
            Reasons = MarketplaceReviewReason.PRICE_ABOVE,
            Status = MarketplaceReviewStatus.PENDING,
        });
        return listing;
    }

    protected Task ChangeListingAsync(Guid id, Action<MarketplaceListing> change) =>
        ChangeAsync(async db => change(await db.Set<MarketplaceListing>().SingleAsync(l => l.Id == id)));

    protected Task MakeBuyerASellerAsync() => ChangeAsync(db => MakeSellerAsync(db, Buyer));

    /// <summary>What somebody who looks at the list sees.</summary>
    protected async Task<List<Guid>> VisibleAsync(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var terms = await scope.ServiceProvider.GetRequiredService<IMarketplaceTermsProvider>().GetAsync(default);
        return await scope.ServiceProvider.GetRequiredService<IListingPublication>()
            .PublishedListings(terms).Select(l => l.Listing.Id).ToListAsync();
    }

    protected async Task<List<T>> EventsAsync<T>() where T : IDomainEvent
    {
        await using var db = CreateContext();
        return (await db.Set<OutboxMessage>().AsNoTracking().Where(m => m.EventType == typeof(T).Name).ToListAsync())
            .Select(m => JsonSerializer.Deserialize<T>(m.Payload)!).ToList();
    }

    protected async Task<FraudFlag> FlagAsync(Guid userId)
    {
        var flag = await SaveAsync(new FraudFlag
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Scope = FraudFlagScope.ACCOUNT_LEVEL,
            Type = FraudFlagType.MULTI_ACCOUNT,
            Details = "{}",
            Status = ReviewStatus.PENDING,
        });
        // Saving stamped it with the real clock.
        await ChangeAsync(db => db.Set<FraudFlag>().Where(f => f.Id == flag.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.CreatedAt, Clock.GetUtcNow().UtcDateTime)));
        return flag;
    }

    protected Task SaveSaleAsync(
        TransactionStatus status, TransactionChannel channel = TransactionChannel.MARKETPLACE, string? asset = null,
        decimal price = 50m, Guid? sellerId = null, Guid? buyerId = null, DateTime? settledAt = null)
    {
        var sale = MarketplaceSeed.Sale(sellerId ?? Seller.Id, status, channel, asset, buyerId);
        (sale.Price, sale.SettlementVerifiedAt) = (price, settledAt);
        return SaveAsync<Transaction>(sale);
    }

    // ---------------- suspension and flag ----------------

    private readonly HashSet<Guid> _processed = [];

    /// <summary>With the consumer of P2P's suspension and flag events.</summary>
    protected ServiceProvider Consumers() => Panel(s =>
    {
        var store = new Mock<IProcessedEventStore>();
        store.Setup(p => p.ExistsAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, string _, CancellationToken _) => _processed.Contains(id));
        store.Setup(p => p.MarkAsProcessedAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((Guid id, string _, CancellationToken _) => _processed.Add(id)).Returns(Task.CompletedTask);
        s.AddSingleton(store.Object);
        s.AddScoped<HiddenByAccountConditionConsumer>();
    });

    protected static async Task DeliverAsync(ServiceProvider services, Func<HiddenByAccountConditionConsumer, Task> handle)
    {
        await using var scope = services.CreateAsyncScope();
        await handle(scope.ServiceProvider.GetRequiredService<HiddenByAccountConditionConsumer>());
        // The outbox dispatcher does this.
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
    }

    protected AccountSuspendedEvent Suspended() => new(Guid.NewGuid(), Seller.Id, "reason", null, Now);

    protected FraudFlagCreatedEvent Flagged(
        Guid? flagId = null, FraudFlagScope scope = FraudFlagScope.ACCOUNT_LEVEL) => new(
        Guid.NewGuid(), flagId ?? Guid.NewGuid(), Seller.Id, null, scope, FraudFlagType.MULTI_ACCOUNT, false, Now);

    /// <summary>The real service lives in the API project, with the same row.</summary>
    private sealed class TableOutbox(AppDbContext db) : IOutboxService
    {
        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            db.Set<OutboxMessage>().Add(new OutboxMessage
            {
                Id = domainEvent.EventId,
                EventType = domainEvent.GetType().Name,
                Payload = JsonSerializer.Serialize(domainEvent, domainEvent.GetType()),
                Status = OutboxMessageStatus.PENDING,
                CreatedAt = Now,
                Sequence = 1,
            });
            return Task.CompletedTask;
        }
    }
}
