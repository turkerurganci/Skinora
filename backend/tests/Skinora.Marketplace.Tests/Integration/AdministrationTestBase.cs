using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Administration;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T192 — the admins' services over a real SQL Server, with the real audit log.</summary>
public abstract class AdministrationTestBase : SellingTestBase
{
    protected const string Note = "The price is not realistic.";

    protected MarketAdmin Admin { get; private set; } = null!;
    protected MarketAdmin OtherAdmin { get; private set; } = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        var first = new User { Id = Guid.NewGuid(), SteamId = "76561198000001921", SteamDisplayName = "admin-1921" };
        var second = new User { Id = Guid.NewGuid(), SteamId = "76561198000001922", SteamDisplayName = "admin-1922" };
        context.AddRange(first, second);
        await context.SaveChangesAsync();
        Admin = new MarketAdmin(first.Id, "203.0.113.7");
        OtherAdmin = new MarketAdmin(second.Id, "203.0.113.8");
    }

    protected ServiceProvider Administration(params IInterceptor[] interceptors) =>
        Selling(s => s.AddScoped<IAuditLogger, AuditLogger>(), interceptors);

    /// <summary>One request in a scope of its own.</summary>
    protected static async Task<T> AskAsync<TService, T>(ServiceProvider services, Func<TService, Task<T>> ask)
        where TService : notnull
    {
        await using var scope = services.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<TService>());
    }

    protected static Task<AdminAnswer<ListingReviewDecisionDto>> ApproveAsync(
        ServiceProvider services, MarketAdmin admin, Guid reviewId, string? price = "50.00", string? note = null) =>
        AskAsync<IMarketplaceDecisions, AdminAnswer<ListingReviewDecisionDto>>(services, d => d.ApproveListingAsync(
            admin, reviewId, new ApproveListingReviewRequest(price, note), default));

    protected static Task<AdminAnswer<ListingReviewDecisionDto>> RejectAsync(
        ServiceProvider services, MarketAdmin admin, Guid reviewId, string? note = Note) =>
        AskAsync<IMarketplaceDecisions, AdminAnswer<ListingReviewDecisionDto>>(services, d => d.RejectListingAsync(
            admin, reviewId, new StaffNoteRequest(note), default));

    protected static Task<AdminAnswer<SellerReviewDecisionDto>> DecideAsync(
        ServiceProvider services, MarketAdmin admin, Guid reviewId, string? decision, string? note = Note) =>
        AskAsync<IMarketplaceDecisions, AdminAnswer<SellerReviewDecisionDto>>(services, d => d.DecideSellerAsync(
            admin, reviewId, new DecideSellerReviewRequest(decision, note), default));

    protected static Task<AdminAnswer<RemovedListingDto>> RemoveAsync(
        ServiceProvider services, MarketAdmin admin, Guid listingId, string? note = Note) =>
        AskAsync<IMarketplaceDecisions, AdminAnswer<RemovedListingDto>>(services, d => d.RemoveListingAsync(
            admin, listingId, new StaffNoteRequest(note), default));

    /// <summary>Another change under the account lock, as its own request makes it.</summary>
    protected Task<bool> TransitionAsync(ServiceProvider services, Func<ListingTransitions, Task<bool>> change) =>
        LockedAsync<ListingTransitions>(services, change);

    /// <summary>What "Buy" does with the rule: the lock, the question, the commit.</summary>
    protected Task<bool> AskVolumeRuleAsync(ServiceProvider services) =>
        LockedAsync<ISellerVolumeRule>(services, r => r.StopSellerOverLimitAsync(Seller.Id, Clock.GetUtcNow().UtcDateTime, default));

    private async Task<bool> LockedAsync<TService>(ServiceProvider services, Func<TService, Task<bool>> run)
        where TService : notnull
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await scope.ServiceProvider.GetRequiredService<Marketplace.Application.Accounts.IMarketplaceAccounts>()
            .LockAsync([Seller.Id], default);
        var result = await run(scope.ServiceProvider.GetRequiredService<TService>());
        await transaction.CommitAsync();
        return result;
    }

    // ---------------- rows ----------------

    protected async Task<(MarketplaceListing Listing, MarketplaceReview Review)> SaveInReviewAsync(
        string asset = Asset, Action<MarketplaceReview>? change = null)
    {
        var listing = Listing(asset, MarketplaceListingStatus.IN_REVIEW);
        listing.Networks.Add(new MarketplaceListingNetwork { ListingId = listing.Id, Network = BlockchainNetwork.ETHEREUM });
        await SaveAsync(listing);
        return (listing, await SaveReviewAsync(listing.Id, change));
    }

    protected Task<MarketplaceReview> SaveReviewAsync(Guid? listingId, Action<MarketplaceReview>? change = null)
    {
        var review = Review(listingId);
        (review.PriceAtOpen, review.SteamPriceAtOpen) = (50m, 20m);
        change?.Invoke(review);
        return SaveAsync(review);
    }

    /// <summary>The seller is under review for selling too much.</summary>
    protected async Task<MarketplaceReview> SaveSellerReviewAsync(
        MarketplaceReviewStatus status = MarketplaceReviewStatus.PENDING)
    {
        var review = MarketplaceSeed.SellerReview(Seller.Id);
        (review.VolumeCountAtOpen, review.VolumeAmountAtOpen) = (21, 1071m);
        if (status != MarketplaceReviewStatus.PENDING)
            (review.Status, review.DecidedAt, review.DecidedByAdminId, review.DecisionNote) = (status, Now, Admin.Id, Note);
        await SaveAsync(review);
        await ChangeAccountAsync(a => a.ActiveSellerReviewId = review.Id);
        return review;
    }

    /// <summary>A sale made at <paramref name="at"/>: opened then on P2P, paid then on the marketplace.</summary>
    protected async Task<Transaction> SaveSaleAsync(
        TransactionChannel channel, DateTime at, decimal amount = 51m, bool paid = true, DateTime? openedAt = null)
    {
        var sale = await SaveAsync(MarketplaceSeed.Sale(Seller.Id, TransactionStatus.COMPLETED, channel));
        await ChangeAsync(db => db.Set<Transaction>().Where(t => t.Id == sale.Id).ExecuteUpdateAsync(s => s
            .SetProperty(t => t.CreatedAt, openedAt ?? at)
            .SetProperty(t => t.PaymentReceivedAt, paid ? at : null)
            .SetProperty(t => t.TotalAmount, amount)));
        return sale;
    }

    // ---------------- what was written ----------------

    protected async Task<List<AuditLog>> AuditAsync()
    {
        await using var db = CreateContext();
        return await db.Set<AuditLog>().AsNoTracking().Where(a => a.EntityType.StartsWith("Marketplace"))
            .OrderBy(a => a.Id).ToListAsync();
    }

    protected List<T> Published<T>() where T : class =>
        Outbox.Invocations.SelectMany(i => i.Arguments).OfType<T>().ToList();

    protected async Task AssertDecidedOnceAsync(AuditAction action, MarketplaceReviewOutcome outcome)
    {
        Assert.Equal(action, Assert.Single(await AuditAsync()).Action);
        Assert.Equal(outcome, Assert.Single(Published<MarketplaceReviewResolvedEvent>()).Outcome);
    }
}
