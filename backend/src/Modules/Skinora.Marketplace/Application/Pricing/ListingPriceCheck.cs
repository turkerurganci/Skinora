using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Application.Pricing;

/// <summary>
/// T192 (⚠ PARA) — the price check of listings that went on sale before Steam's price was
/// known (02 §24.2, 05 §12.8, 06 §3.32 <c>PriceCheckedPrice</c>). A price beyond a
/// threshold sends the listing to review; one that passes is noted and not asked again.
/// </summary>
public interface IListingPriceCheck
{
    /// <summary>One round. An error with one listing ends neither the round nor the caller.</summary>
    Task RunAsync(CancellationToken cancellationToken);
}

/// <summary>
/// What could not be checked a short while ago, so that it does not stand in front of the
/// others: a seller whose account row was held, or one listing.
/// </summary>
public sealed class ListingPriceCheckMemory
{
    public static readonly TimeSpan SetAsideFor = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, DateTime> _until = new();

    /// <param name="id">Of the seller or of the listing.</param>
    public void SetAside(Guid id, DateTime nowUtc) => _until[id] = nowUtc + SetAsideFor;

    public List<Guid> Current(DateTime nowUtc)
    {
        foreach (var (id, until) in _until)
        {
            if (until <= nowUtc) _until.TryRemove(id, out _);
        }
        return [.. _until.Keys];
    }
}

/// <inheritdoc cref="IListingPriceCheck"/>
/// <remarks>
/// Steam is not asked here. Each listing is its own transaction under its seller's account
/// lock (05 §12.5), in a scope of its own, and everything is read again there: since the
/// round began the listing may have been closed, sold, reserved or given another price.
/// The result is written only where the price is still the one that was compared.
/// </remarks>
public sealed class ListingPriceCheck : IListingPriceCheck
{
    /// <summary>Listings of one round; the next comes ten seconds later.</summary>
    public const int BatchSize = 100;

    /// <summary>
    /// No check begins after this; what is left waits for the next round. As long as the
    /// time between two runs: the Steam prices are not read meanwhile.
    /// </summary>
    public static readonly TimeSpan RoundLimit = TimeSpan.FromSeconds(10);

    /// <summary>So many in a row say that the database, not the listing, is the trouble.</summary>
    public const int FailuresInARow = 3;

    private const int CommandTimeoutSeconds = 5;

    /// <summary>
    /// The wait for a seller's row. A seller busy with a request of his own must not use up
    /// the round: with <see cref="FailuresInARow"/> such waits there is still time for others.
    /// </summary>
    private const int LockTimeoutSeconds = 2;

    private readonly AppDbContext _db;
    private readonly IServiceScopeFactory _scopes;
    private readonly ListingPriceCheckMemory _memory;
    private readonly TimeProvider _clock;
    private readonly ILogger<ListingPriceCheck> _logger;

    public ListingPriceCheck(
        AppDbContext db, IServiceScopeFactory scopes, ListingPriceCheckMemory memory,
        TimeProvider clock, ILogger<ListingPriceCheck> logger)
    {
        _db = db;
        _scopes = scopes;
        _memory = memory;
        _clock = clock;
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var round = new Round(_clock.GetTimestamp());
        int skipped;
        do
        {
            List<Candidate> candidates;
            try
            {
                candidates = await FindAsync(round, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("The listings waiting for the price check could not be read: {Error}.", ex.GetType().Name);
                return;
            }
            skipped = round.SkippedSellers.Count;
            await CheckAsync(candidates, round, cancellationToken);
            // A seller skipped just now may have filled the list alone: then it is the others' turn.
        }
        while (round.SkippedSellers.Count > skipped && !IsOver(round));
    }

    private bool IsOver(Round round) =>
        round.Tried == BatchSize || round.FailuresInARow == FailuresInARow
        || _clock.GetElapsedTime(round.StartedAt) >= RoundLimit;

    private async Task CheckAsync(List<Candidate> candidates, Round round, CancellationToken cancellationToken)
    {
        foreach (var candidate in candidates.Where(c => !round.SkippedSellers.Contains(c.SellerId)))
        {
            if (IsOver(round)) return;
            round.Tried++;
            var isSellerHeld = false;
            try
            {
                await CheckAsync(candidate, held => isSellerHeld = held, cancellationToken);
                round.FailuresInARow = 0;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                round.FailuresInARow++;
                round.SkippedSellers.Add(candidate.SellerId);
                // Without the seller's row none of his listings can be checked. Any other
                // error is the listing's own, and must not hide the rest of them for good.
                _memory.SetAside(isSellerHeld ? candidate.SellerId : candidate.ListingId, UtcNow());
                // Neither the listing nor the seller is named; an SQL error text can hold both.
                _logger.LogWarning(
                    "A listing of marketplace product {ProductId} could not be checked against the Steam price: {Error}.",
                    candidate.ProductId, ex.GetType().Name);
            }
        }
    }

    private Task<List<Candidate>> FindAsync(Round round, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        var usableSince = now - SteamPriceRules.UsableFor;
        var setAside = _memory.Current(now);
        var skippedSellers = round.SkippedSellers.ToList();
        return (
            from listing in Unchecked(_db, now)
            join product in _db.Set<MarketplaceProduct>() on listing.ProductId equals product.Id
            where product.SteamPrice != null && product.SteamPriceFetchedAt >= usableSince
                && !setAside.Contains(listing.Id) && !setAside.Contains(listing.SellerId)
                && !skippedSellers.Contains(listing.SellerId)
            orderby listing.PublishedAt, listing.Id
            select new Candidate(listing.Id, listing.SellerId, listing.ProductId))
            .Take(BatchSize - round.Tried)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// On sale or reserved, at a price that was not compared yet. Not one that waits for an
    /// admin or closes after its order: there the answer would change nothing.
    /// </summary>
    private static IQueryable<MarketplaceListing> Unchecked(AppDbContext db, DateTime now) =>
        db.Set<MarketplaceListing>().AsNoTracking().Where(l =>
            (l.PriceCheckedPrice == null || l.PriceCheckedPrice != l.Price)
            && (l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt > now
                || l.Status == MarketplaceListingStatus.RESERVED && l.PendingCloseReason == null)
            && !db.Set<MarketplaceReview>().Any(r =>
                r.ListingId == l.Id && r.Status == MarketplaceReviewStatus.PENDING));

    /// <param name="sellerIsHeld">Told true while the seller's row is waited for, false once it is locked.</param>
    private async Task CheckAsync(Candidate candidate, Action<bool> sellerIsHeld, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.SetCommandTimeout(CommandTimeoutSeconds);
        // The thresholds of now, for each listing: the round may have waited for a lock.
        var terms = await scope.ServiceProvider.GetRequiredService<IMarketplaceTermsProvider>().GetAsync(cancellationToken);
        var accounts = scope.ServiceProvider.GetRequiredService<IMarketplaceAccounts>();
        var transitions = scope.ServiceProvider.GetRequiredService<ListingTransitions>();

        await DeadlockRetry.RunAsync(async ct =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            sellerIsHeld(true);
            db.Database.SetCommandTimeout(LockTimeoutSeconds);
            await accounts.LockAsync([candidate.SellerId], ct);
            db.Database.SetCommandTimeout(CommandTimeoutSeconds);
            sellerIsHeld(false);
            var now = UtcNow();
            var listing = await Unchecked(db, now).SingleOrDefaultAsync(l => l.Id == candidate.ListingId, ct);
            if (listing is null) return false;
            var product = await db.Set<MarketplaceProduct>().AsNoTracking().SingleAsync(p => p.Id == listing.ProductId, ct);
            if (SteamPriceRules.UsablePrice(product, now) is not { } steamPrice) return false;

            var reasons = ListingReviewRules.WithoutApproved(
                ListingReviewRules.PriceReasons(listing.Price, steamPrice, terms),
                listing.Price, listing.ApprovedReasons, listing.ApprovedPriceCeiling);
            var written = reasons == 0
                ? await db.Set<MarketplaceListing>()
                    .Where(l => l.Id == listing.Id && l.Price == listing.Price)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(l => l.PriceCheckedPrice, listing.Price)
                        .SetProperty(l => l.UpdatedAt, now), ct) == 1
                : await transitions.SendToReviewAsync(
                    listing.Id, listing.Price,
                    new ListingReviewRequest(reasons, listing.Price, steamPrice, product.MarketHashName), now, ct);
            if (written) await transaction.CommitAsync(ct);
            return written;
        }, cancellationToken);
    }

    private DateTime UtcNow() => _clock.GetUtcNow().UtcDateTime;

    private sealed record Candidate(Guid ListingId, Guid SellerId, Guid ProductId);

    private sealed class Round(long startedAt)
    {
        public long StartedAt { get; } = startedAt;

        public int Tried { get; set; }

        public int FailuresInARow { get; set; }

        /// <summary>Not asked again in this round, whatever the error was.</summary>
        public HashSet<Guid> SkippedSellers { get; } = [];
    }
}
