using System.Data.SqlTypes;
using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Administration;

/// <summary>T192 — the lists behind the admin's reviews and listings (AD53, AD54, AD58; 04 §8.13).</summary>
public interface IMarketplaceAdminQueries
{
    /// <summary>AD53. Those waiting longest first; decided ones the newest decision first.</summary>
    /// <returns>Null when <paramref name="status"/> is not a review state.</returns>
    Task<MarketPageDto<AdminListingReviewDto>?> ListListingReviewsAsync(
        string? status, MarketPaging paging, CancellationToken cancellationToken);

    /// <summary>AD54, in the same order.</summary>
    Task<MarketPageDto<AdminSellerReviewDto>?> ListSellerReviewsAsync(
        string? status, MarketPaging paging, CancellationToken cancellationToken);

    /// <summary>AD58, the newest listing first. The search text is not logged.</summary>
    /// <returns>Null when a filter has a value that does not exist, or the text is too long.</returns>
    Task<MarketPageDto<AdminListingDto>?> ListListingsAsync(
        AdminListingsRequest request, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IMarketplaceAdminQueries"/>
public sealed class MarketplaceAdminQueries : IMarketplaceAdminQueries
{
    public const int MaxSearchLength = 100;

    /// <summary>AD58 only: its time ran out and the job has not closed it yet.</summary>
    public const string Expired = "EXPIRED";

    /// <summary>AD58 only: the item is in another open sale of the seller, on either channel.</summary>
    public const string ItemInOtherSale = "ITEM_IN_OTHER_SALE";

    /// <summary>The orders closed by a review and the review itself are stamped moments apart.</summary>
    private static readonly TimeSpan SameEvent = TimeSpan.FromMinutes(5);

    private readonly AppDbContext _db;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly ISellerConditions _conditions;
    private readonly ISellerVolumeRule _volume;
    private readonly TimeProvider _clock;

    public MarketplaceAdminQueries(
        AppDbContext db, IMarketplaceTermsProvider terms, ISellerConditions conditions, ISellerVolumeRule volume,
        TimeProvider clock)
    {
        _db = db;
        _terms = terms;
        _conditions = conditions;
        _volume = volume;
        _clock = clock;
    }

    public async Task<MarketPageDto<AdminListingReviewDto>?> ListListingReviewsAsync(
        string? status, MarketPaging paging, CancellationToken cancellationToken)
    {
        if (!TryReadStatus(status, out var wanted)) return null;
        var reviews = _db.Set<MarketplaceReview>().AsNoTracking()
            .Where(r => r.ListingId != null && r.Status == wanted);
        var totalCount = await reviews.CountAsync(cancellationToken);
        var rows = await (
            from review in InOrder(reviews, wanted).Skip(paging.Offset).Take(paging.PageSize)
            join listing in _db.Set<MarketplaceListing>().AsNoTracking() on review.ListingId equals listing.Id
            join product in _db.Set<MarketplaceProduct>() on listing.ProductId equals product.Id
            select new { Review = review, Listing = listing, product.MarketHashName, product.IconUrl })
            .ToListAsync(cancellationToken);

        var sellers = await ReadSellersAsync(rows.Select(r => r.Listing.SellerId), cancellationToken);
        var removals = await ReadRemovalsAsync(rows.Select(r => r.Listing).ToList(), cancellationToken);
        var now = _clock.GetUtcNow().UtcDateTime;
        var items = Sort(rows, r => r.Review, wanted).Select(r =>
        {
            var price = r.Review.PriceAtOpen ?? r.Listing.Price;
            return new AdminListingReviewDto(
                r.Review.Id,
                r.Review.Status.ToString(),
                new AdminReviewedListingDto(
                    r.Listing.Id, r.MarketHashName, r.IconUrl, r.Listing.WearValue,
                    r.Listing.Status.ToString(), r.Listing.ActiveOrderId),
                sellers[r.Listing.SellerId],
                MarketPrice.Format(price),
                r.Review.SteamPriceAtOpen is { } steam ? MarketPrice.Format(steam) : null,
                r.Review.SteamPriceAtOpen is { } basis and > 0m ? Math.Round((price - basis) / basis, 4) : null,
                EnumName.Of(r.Review.Reasons),
                removals.Where(x => x.SellerId == r.Listing.SellerId && x.ItemTraceKey == r.Listing.ItemTraceKey
                        && x.Removal.ListingId != r.Listing.Id)
                    .Select(x => x.Removal).ToList(),
                (long)Math.Max(0, ((r.Review.DecidedAt ?? now) - r.Review.CreatedAt).TotalSeconds),
                r.Review.DecidedAt,
                r.Review.DecisionNote);
        }).ToList();
        return new MarketPageDto<AdminListingReviewDto>(items, totalCount, paging.Page, paging.PageSize);
    }

    public async Task<MarketPageDto<AdminSellerReviewDto>?> ListSellerReviewsAsync(
        string? status, MarketPaging paging, CancellationToken cancellationToken)
    {
        if (!TryReadStatus(status, out var wanted)) return null;
        var reviews = _db.Set<MarketplaceReview>().AsNoTracking()
            .Where(r => r.ListingId == null && r.Status == wanted);
        var totalCount = await reviews.CountAsync(cancellationToken);
        var page = await InOrder(reviews, wanted).Skip(paging.Offset).Take(paging.PageSize).ToListAsync(cancellationToken);

        var sellers = await ReadSellersAsync(page.Select(r => r.SellerId), cancellationToken);
        var limits = await _volume.ReadLimitsAsync(cancellationToken);
        var now = _clock.GetUtcNow().UtcDateTime;
        var items = new List<AdminSellerReviewDto>();
        foreach (var review in page)
        {
            // The review keeps one number for both channels; the split is counted again
            // over the same hours.
            var openedAt = review.CreatedAt;
            var volume = await _volume.MeasureAsync(
                review.SellerId, openedAt.AddHours(-limits.PeriodHours), openedAt, cancellationToken);
            var hidden = await _db.Set<MarketplaceListing>().CountAsync(
                l => l.SellerId == review.SellerId && l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt > now,
                cancellationToken);
            var isInForce = review.Status is MarketplaceReviewStatus.PENDING or MarketplaceReviewStatus.REJECTED;
            var closedFrom = openedAt - SameEvent;
            var closedTo = review.DecidedAt is { } decidedAt && !isInForce ? decidedAt : DateTime.MaxValue;
            var closed = await _db.Set<MarketplaceOrder>().CountAsync(
                o => o.SellerId == review.SellerId && o.CloseReason == MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW
                    && o.ClosedAt >= closedFrom && o.ClosedAt <= closedTo,
                cancellationToken);
            items.Add(new AdminSellerReviewDto(
                review.Id, review.Status.ToString(), sellers[review.SellerId],
                volume.P2PCount, MarketPrice.Format(volume.P2PAmount),
                volume.MarketCount, MarketPrice.Format(volume.MarketAmount),
                limits.Count, MarketPrice.Format(limits.Amount),
                isInForce ? hidden : 0, closed, openedAt, review.DecidedAt, review.DecisionNote));
        }
        return new MarketPageDto<AdminSellerReviewDto>(items, totalCount, paging.Page, paging.PageSize);
    }

    public async Task<MarketPageDto<AdminListingDto>?> ListListingsAsync(
        AdminListingsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        MarketplaceListingStatus? status = null;
        BlockchainNetwork? network = null;
        if (!string.IsNullOrEmpty(request.Status))
        {
            if (!EnumName.TryRead<MarketplaceListingStatus>(request.Status, out var value)) return null;
            status = value;
        }
        if (!string.IsNullOrEmpty(request.Network))
        {
            if (!EnumName.TryRead<BlockchainNetwork>(request.Network, out var value)) return null;
            network = value;
        }
        var text = request.Q?.Trim() ?? string.Empty;
        if (text.Length > MaxSearchLength) return null;

        var paging = MarketPaging.Parse(request.Page, request.PageSize);
        var found = Find(text, status, network);
        var totalCount = await found.CountAsync(cancellationToken);
        var page = await found
            .OrderByDescending(l => l.CreatedAt).ThenBy(l => l.Id)
            .Skip(paging.Offset).Take(paging.PageSize)
            .Join(_db.Set<MarketplaceProduct>(), l => l.ProductId, p => p.Id,
                (l, p) => new { Listing = l, p.MarketHashName, p.IconUrl })
            .ToListAsync(cancellationToken);
        var ids = page.Select(r => r.Listing.Id).ToList();
        var networks = (await _db.Set<MarketplaceListingNetwork>().AsNoTracking()
                .Where(n => ids.Contains(n.ListingId)).ToListAsync(cancellationToken))
            .ToLookup(n => n.ListingId, n => n.Network);

        var sellers = await ReadSellersAsync(page.Select(r => r.Listing.SellerId), cancellationToken);
        var hidden = await ReadHiddenReasonsAsync(page.Select(r => r.Listing).ToList(), networks, cancellationToken);
        var items = page
            .OrderByDescending(r => r.Listing.CreatedAt).ThenBy(r => new SqlGuid(r.Listing.Id))
            .Select(r => new AdminListingDto(
                r.Listing.Id, r.MarketHashName, r.IconUrl, r.Listing.WearValue, sellers[r.Listing.SellerId],
                MarketPrice.Format(r.Listing.Price),
                networks[r.Listing.Id].Order().Select(n => n.ToString()).ToList(),
                r.Listing.Status.ToString(), r.Listing.CloseReason?.ToString(), r.Listing.PendingCloseReason?.ToString(),
                hidden.GetValueOrDefault(r.Listing.Id, []),
                r.Listing.PublishedAt, r.Listing.ExpiresAt, r.Listing.ActiveOrderId))
            .ToList();
        return new MarketPageDto<AdminListingDto>(items, totalCount, paging.Page, paging.PageSize);
    }

    private IQueryable<MarketplaceListing> Find(
        string text, MarketplaceListingStatus? status, BlockchainNetwork? network)
    {
        var listings = _db.Set<MarketplaceListing>().AsNoTracking();
        if (status is { } wantedStatus) listings = listings.Where(l => l.Status == wantedStatus);
        if (network is { } wantedNetwork) listings = listings.Where(l => l.Networks.Any(n => n.Network == wantedNetwork));
        if (text.Length == 0) return listings;
        if (Guid.TryParse(text, out var id)) return listings.Where(l => l.Id == id);

        var pattern = $"%{SqlLikeEscaper.Escape(text)}%";
        // A deleted seller's closed listings stay findable by the item.
        return listings.Where(l =>
            _db.Set<MarketplaceProduct>().Any(p => p.Id == l.ProductId && EF.Functions.Like(p.MarketHashName, pattern))
            || _db.Set<User>().IgnoreQueryFilters().Any(u => u.Id == l.SellerId
                && (u.SteamId == text || EF.Functions.Like(u.SteamDisplayName, pattern))));
    }

    /// <summary>Of the listings for sale: every reason, from the rules the seller's own page uses.</summary>
    private async Task<Dictionary<Guid, IReadOnlyList<string>>> ReadHiddenReasonsAsync(
        List<MarketplaceListing> listings, ILookup<Guid, BlockchainNetwork> networks, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, IReadOnlyList<string>>();
        var onSale = listings.Where(l => l.Status == MarketplaceListingStatus.ACTIVE).ToList();
        if (onSale.Count == 0) return result;

        var terms = await _terms.GetAsync(cancellationToken);
        var sellerIds = onSale.Select(l => l.SellerId).Distinct().ToList();
        // As the publication rule reads them: every saved payout address.
        var addresses = (await _db.Set<UserWalletAddress>().AsNoTracking()
                .Where(w => sellerIds.Contains(w.UserId) && w.Type == WalletAddressType.PAYOUT)
                .Select(w => new { w.UserId, w.Network, w.Address, w.ChangedAt })
                .ToListAsync(cancellationToken))
            .ToLookup(w => w.UserId, w => new PayoutAddress(w.Network, w.Address, w.ChangedAt, IsSanctioned: false));
        var states = new Dictionary<Guid, SellerState?>();
        foreach (var sellerId in sellerIds)
            states[sellerId] = await _conditions.ReadAsync(sellerId, terms, cancellationToken);

        var assetIds = onSale.Select(l => l.ItemAssetId).ToList();
        var inOtherSale = (await _db.Set<Transaction>().AsNoTracking()
                .Where(t => sellerIds.Contains(t.SellerId) && assetIds.Contains(t.ItemAssetId)
                    && !EF.Constant(TransactionStatusSets.Terminal).Contains(t.Status))
                .Select(t => new { t.SellerId, t.ItemAssetId })
                .ToListAsync(cancellationToken))
            .Concat(await _db.Set<MarketplaceOrder>().AsNoTracking()
                .Where(o => sellerIds.Contains(o.SellerId) && assetIds.Contains(o.ItemAssetId)
                    && o.Status == MarketplaceOrderStatus.AWAITING_SELLER)
                .Select(o => new { o.SellerId, o.ItemAssetId })
                .ToListAsync(cancellationToken))
            .ToHashSet();

        foreach (var listing in onSale)
        {
            var reasons = states[listing.SellerId] is { } seller
                ? HiddenReasons.Of(
                    seller, addresses[listing.SellerId].ToList(), listing.Price, networks[listing.Id].ToList(), terms).ToList()
                // Closed or deleted: there is no seller left to have another reason.
                : ["ACCOUNT_CONDITION"];
            if (listing.ExpiresAt <= terms.Now) reasons.Add(Expired);
            if (inOtherSale.Contains(new { listing.SellerId, listing.ItemAssetId })) reasons.Add(ItemInOtherSale);
            result[listing.Id] = reasons;
        }
        return result;
    }

    private async Task<Dictionary<Guid, AdminSellerDto>> ReadSellersAsync(
        IEnumerable<Guid> sellerIds, CancellationToken cancellationToken)
    {
        var ids = sellerIds.Distinct().ToList();
        // A review or a listing outlives its seller's account.
        return await _db.Set<User>().IgnoreQueryFilters().AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new AdminSellerDto(u.Id, u.SteamId, u.SteamDisplayName, u.SteamAvatarUrl))
            .ToDictionaryAsync(u => u.UserId, cancellationToken);
    }

    /// <summary>What admins took down of the same items before, the last one first.</summary>
    private async Task<List<PreviousRemoval>> ReadRemovalsAsync(
        List<MarketplaceListing> listings, CancellationToken cancellationToken)
    {
        var sellerIds = listings.Select(l => l.SellerId).Distinct().ToList();
        var traceKeys = listings.Select(l => l.ItemTraceKey).Distinct().ToList();
        var rows = await (
            from listing in _db.Set<MarketplaceListing>().AsNoTracking()
            join user in _db.Set<User>().IgnoreQueryFilters() on listing.ClosedByAdminId equals user.Id into admins
            from admin in admins.DefaultIfEmpty()
            where sellerIds.Contains(listing.SellerId) && traceKeys.Contains(listing.ItemTraceKey)
                && listing.CloseReason == MarketplaceListingCloseReason.ADMIN_REMOVED
            orderby listing.ClosedAt descending
            select new
            {
                listing.Id,
                listing.SellerId,
                listing.ItemTraceKey,
                listing.CloseNote,
                listing.ClosedAt,
                listing.ClosedByAdminId,
                AdminName = admin == null ? null : admin.SteamDisplayName,
            }).ToListAsync(cancellationToken);
        return rows.Select(r => new PreviousRemoval(r.SellerId, r.ItemTraceKey, new AdminPreviousRemovalDto(
            r.Id, r.CloseNote, r.ClosedAt, r.ClosedByAdminId, r.AdminName))).ToList();
    }

    private static bool TryReadStatus(string? text, out MarketplaceReviewStatus status)
    {
        status = MarketplaceReviewStatus.PENDING;
        return string.IsNullOrEmpty(text) || EnumName.TryRead(text, out status);
    }

    private static IQueryable<MarketplaceReview> InOrder(
        IQueryable<MarketplaceReview> reviews, MarketplaceReviewStatus status) =>
        status == MarketplaceReviewStatus.PENDING
            ? reviews.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            : reviews.OrderByDescending(r => r.DecidedAt).ThenByDescending(r => r.CreatedAt).ThenBy(r => r.Id);

    /// <summary>
    /// The page's own order again: a join does not keep it. Rows of the same moment follow
    /// their numbers as SQL Server compares them, which is not how .NET does.
    /// </summary>
    private static IEnumerable<T> Sort<T>(
        IEnumerable<T> rows, Func<T, MarketplaceReview> review, MarketplaceReviewStatus status) =>
        status == MarketplaceReviewStatus.PENDING
            ? rows.OrderBy(r => review(r).CreatedAt).ThenBy(r => new SqlGuid(review(r).Id))
            : rows.OrderByDescending(r => review(r).DecidedAt).ThenByDescending(r => review(r).CreatedAt)
                .ThenBy(r => new SqlGuid(review(r).Id));

    private sealed record PreviousRemoval(Guid SellerId, string ItemTraceKey, AdminPreviousRemovalDto Removal);
}
