using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>T191 (⚠ PARA) — new prices for the seller's listings, one or many (MK9, 03 §13.3).</summary>
/// <remarks>
/// <para>
/// <b>Only a price the seller has seen is written:</b> "match the cheapest" and "by
/// percent" only work out prices; the client shows them and sends them back with
/// <c>SET</c>. A listing whose price is not the one the seller was looking at stays.
/// </para>
/// <para>
/// Each listing is written in a transaction of its own, under the account lock
/// (05 §12.5), and everything is asked again there.
/// </para>
/// </remarks>
public interface IListingPriceChanger
{
    Task<SellingAnswer<ChangePricesDto>> ChangeAsync(
        Guid sellerId, ChangePricesRequest? request, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IListingPriceChanger"/>
public sealed class ListingPriceChanger : IListingPriceChanger
{
    public const decimal MinPercent = -90m;
    public const decimal MaxPercent = 900m;

    private readonly AppDbContext _db;
    private readonly SellerEntry _entry;
    private readonly SellerLock _lock;
    private readonly IListingPublication _publication;
    private readonly ListingTransitions _listings;
    private readonly ListingReviewCheck _reviews;
    private readonly TimeProvider _clock;
    private readonly ILogger<ListingPriceChanger> _logger;

    public ListingPriceChanger(
        AppDbContext db,
        SellerEntry entry,
        SellerLock sellerLock,
        IListingPublication publication,
        ListingTransitions listings,
        ListingReviewCheck reviews,
        TimeProvider clock,
        ILogger<ListingPriceChanger> logger)
    {
        _db = db;
        _entry = entry;
        _lock = sellerLock;
        _publication = publication;
        _listings = listings;
        _reviews = reviews;
        _clock = clock;
        _logger = logger;
    }

    private enum Mode
    {
        SET,
        MATCH_CHEAPEST,
        PERCENT,
    }

    public Task<SellingAnswer<ChangePricesDto>> ChangeAsync(
        Guid sellerId, ChangePricesRequest? request, CancellationToken cancellationToken) =>
        SellerEntry.OrBusyAsync(() => ChangeCoreAsync(sellerId, request, cancellationToken));

    private async Task<SellingAnswer<ChangePricesDto>> ChangeCoreAsync(
        Guid sellerId, ChangePricesRequest? request, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken);
        if (entry.Ended<ChangePricesDto>() is { } ended) return ended;
        var (terms, seller) = (entry.Terms, entry.Seller!);
        if (!TryRead(request, out var asked))
            return SellingAnswer<ChangePricesDto>.Refused(TransactionErrorCodes.ValidationError);

        if (asked.IsPreview)
            return await DeadlockRetry.RunAsync(ct => PreviewAsync(seller, asked, terms, ct), cancellationToken);

        var rows = new ChangedPriceDto?[asked.Items.Count];
        var stop = await SellerRowWriter.WriteAsync(
            rows, (i, ct) => WriteAsync(sellerId, asked, asked.Items[i], terms, ct),
            (i, code) => Unchanged(asked.Items[i].ListingId, null, null, code),
            row => row.Outcome != "UNCHANGED",
            _logger, sellerId, cancellationToken);
        return stop?.To<ChangePricesDto>() ?? SellingAnswer<ChangePricesDto>.Of(new ChangePricesDto(rows!));
    }

    /// <summary>What would become of the listings. Only reads.</summary>
    private async Task<SellingAnswer<ChangePricesDto>> PreviewAsync(
        SellerState seller, Asked asked, MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        var sellerId = seller.User.Id;
        var rows = new ChangedPriceDto[asked.Items.Count];
        var ids = asked.Items.Select(i => i.ListingId).ToList();
        var own = await ReadListings(sellerId, ids).ToDictionaryAsync(l => l.Id, cancellationToken);
        var products = await ReadProductsAsync(own.Values.Select(l => l.ProductId), cancellationToken);
        var cheapest = asked.Mode == Mode.MATCH_CHEAPEST
            ? await _publication.CheapestByOthersAsync(terms, sellerId, products.Keys, cancellationToken)
            : [];
        for (var i = 0; i < rows.Length; i++)
        {
            var item = asked.Items[i];
            var listing = own.GetValueOrDefault(item.ListingId);
            rows[i] = (await ConsiderAsync(
                asked, item, seller, listing, listing is null ? null : products[listing.ProductId],
                listing is not null && cheapest.TryGetValue(listing.ProductId, out var price) ? price : null,
                terms, terms.Now, cancellationToken)).Row;
        }
        return SellingAnswer<ChangePricesDto>.Of(new ChangePricesDto(rows));
    }

    // ---------------- the request ----------------

    private static bool TryRead(ChangePricesRequest? request, out Asked asked)
    {
        var items = new List<AskedItem>();
        asked = new Asked(request?.Preview ?? false, Mode.SET, 0m, items, request?.SendToReview ?? false);
        if (request?.Items is not { Count: > 0 and <= ListingPublisher.MaxItems }) return false;

        // By name only: Enum.TryParse would also take a number.
        var mode = Enum.GetValues<Mode>().Where(m => m.ToString() == request.Mode).ToList();
        if (mode.Count == 0) return false;
        // ⚠ PARA — a worked out price nobody has looked at is never written.
        if (mode[0] != Mode.SET && !asked.IsPreview) return false;
        if (mode[0] == Mode.PERCENT && request.Percent is not (>= MinPercent and <= MaxPercent and not 0m)) return false;
        asked = asked with { Mode = mode[0], Percent = request.Percent ?? 0m };

        foreach (var item in request.Items)
        {
            var price = 0m;
            if (item?.ListingId is not { } id || items.Any(other => other.ListingId == id)
                || !MarketPrice.TryParse(item.ExpectedPrice, out var expected)
                || (mode[0] == Mode.SET && !MarketPrice.TryParse(item.Price, out price)))
                return false;
            items.Add(new AskedItem(id, price, expected));
        }
        return true;
    }

    // ---------------- one listing ----------------

    private async Task<(ChangedPriceDto? Row, SellerRowWriter.Stop? Stop)> WriteAsync(
        Guid sellerId, Asked asked, AskedItem item, MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        // What a failed row, or a failed attempt, left in memory is not this one's.
        _db.ChangeTracker.Clear();
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        var (seller, stop) = await _lock.TakeAsync(sellerId, terms, SellerDoor.Selling, cancellationToken);
        if (stop is not null) return (null, stop);

        var now = _clock.GetUtcNow().UtcDateTime;
        var listing = await ReadListings(sellerId, [item.ListingId]).SingleOrDefaultAsync(cancellationToken);
        var product = listing is null
            ? null
            : (await ReadProductsAsync([listing.ProductId], cancellationToken))[listing.ProductId];
        var (row, change) = await ConsiderAsync(
            asked, item, seller!, listing, product, null, terms, now, cancellationToken);
        if (change is null) return (row, null);

        var written = change.Review is { } review
            ? await _listings.SendToReviewAsync(item.ListingId, item.ExpectedPrice, review, now, cancellationToken)
            : await _listings.ChangePriceAsync(
                sellerId, item.ListingId, item.ExpectedPrice, change.Price, change.CheckedPrice, now, cancellationToken);
        if (!written)
        {
            // The job that ends listings by time holds no account lock and came first.
            listing = await ReadListings(sellerId, [item.ListingId]).SingleOrDefaultAsync(cancellationToken);
            return (Unchanged(
                item.ListingId, listing?.Price, change.Price,
                StateProblem(listing, item.ExpectedPrice, now) ?? SellingCodes.ListingClosed), null);
        }
        await transaction.CommitAsync(cancellationToken);
        return (row, null);
    }

    /// <summary>What becomes of one listing. Writes nothing.</summary>
    /// <param name="cheapest">The cheapest offer of anybody else; asked for only with <c>MATCH_CHEAPEST</c>.</param>
    /// <returns>The answer, and what has to be written for it to be true; null when nothing.</returns>
    private async Task<(ChangedPriceDto Row, Change? Change)> ConsiderAsync(
        Asked asked, AskedItem item, SellerState seller, MarketplaceListing? listing, MarketplaceProduct? product,
        decimal? cheapest, MarketplaceTerms terms, DateTime now, CancellationToken cancellationToken)
    {
        if (StateProblem(listing, item.ExpectedPrice, now) is { } problem)
            return (Unchanged(item.ListingId, listing?.Price, null, problem), null);
        var old = listing!.Price;

        decimal price;
        switch (asked.Mode)
        {
            case Mode.MATCH_CHEAPEST when cheapest is null:
                return (Unchanged(item.ListingId, old, null, "NO_OTHER_OFFER"), null);
            case Mode.MATCH_CHEAPEST when old <= cheapest:
                return (Unchanged(item.ListingId, old, null, "ALREADY_CHEAPEST"), null);
            case Mode.MATCH_CHEAPEST:
                price = cheapest.Value;
                break;
            case Mode.PERCENT:
                price = Math.Round(old * (1m + asked.Percent / 100m), 2, MidpointRounding.AwayFromZero);
                break;
            default:
                price = item.Price;
                break;
        }

        if (price == old) return (Unchanged(item.ListingId, old, price, null), null);
        if (ListingReviewCheck.PriceProblem(price, listing.Networks.Select(n => n.Network).ToList(), terms) is { } refused)
            return (Unchanged(item.ListingId, old, price, refused), null);

        var (review, checkedPrice) = await _reviews.ForNewPriceAsync(
            seller, listing, price, product!, terms, now, cancellationToken);
        if (review is not null && !asked.SendToReview)
            return (Unchanged(item.ListingId, old, price, "REVIEW_REQUIRED"), null);
        return (
            new ChangedPriceDto(
                item.ListingId, review is null ? "CHANGED" : "SENT_TO_REVIEW",
                MarketPrice.Format(old), MarketPrice.Format(price), null),
            new Change(price, checkedPrice, review));
    }

    /// <summary>Why this listing cannot get a new price, whatever the price; null when it can.</summary>
    private static string? StateProblem(MarketplaceListing? listing, decimal expectedPrice, DateTime now) =>
        // Another seller's listing gets the same answer as one that does not exist.
        listing is null ? SellingCodes.NotFound
        : ListingStates.WhyNotOnSale(listing, now)
            ?? (listing.Price != expectedPrice ? "PRICE_CHANGED" : null);

    private static ChangedPriceDto Unchanged(Guid listingId, decimal? old, decimal? price, string? reason) => new(
        listingId, "UNCHANGED",
        old is { } o ? MarketPrice.Format(o) : null, price is { } p ? MarketPrice.Format(p) : null, reason);

    private IQueryable<MarketplaceListing> ReadListings(Guid sellerId, IReadOnlyCollection<Guid> ids) =>
        _db.Set<MarketplaceListing>().AsNoTracking()
            .Include(l => l.Networks)
            .Where(l => l.SellerId == sellerId && ids.Contains(l.Id));

    private Task<Dictionary<Guid, MarketplaceProduct>> ReadProductsAsync(
        IEnumerable<Guid> productIds, CancellationToken cancellationToken)
    {
        var ids = productIds.Distinct().ToList();
        return _db.Set<MarketplaceProduct>().AsNoTracking()
            .Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
    }

    private sealed record Asked(bool IsPreview, Mode Mode, decimal Percent, IReadOnlyList<AskedItem> Items, bool SendToReview);

    private sealed record AskedItem(Guid ListingId, decimal Price, decimal ExpectedPrice);

    /// <param name="CheckedPrice">See <see cref="MarketplaceListing.PriceCheckedPrice"/>.</param>
    private sealed record Change(decimal Price, decimal? CheckedPrice, ListingReviewRequest? Review);
}
