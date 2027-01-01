using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Application.Wallet;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T191 — the seller's own panel: the overview (MK13) and the listings (MK14); 04 §7.15.
/// Both also answer while the marketplace is closed and to a suspended seller, and never
/// ask Steam.
/// </summary>
public interface ISellerPanelService
{
    Task<SellingAnswer<SellerPanelDto>> GetOverviewAsync(Guid sellerId, CancellationToken cancellationToken);

    /// <summary>⚠ GÜVENLİK — only the caller's own listings, whatever item is asked for.</summary>
    Task<SellingAnswer<MarketPageDto<SellerListingDto>>> ListAsync(
        Guid sellerId, SellerListingsRequest request, CancellationToken cancellationToken);
}

/// <inheritdoc cref="ISellerPanelService"/>
public sealed class SellerPanelService : ISellerPanelService
{
    private const SellerDoor Always = SellerDoor.WhileClosed | SellerDoor.WhileSuspended;

    private readonly AppDbContext _db;
    private readonly SellerEntry _entry;
    private readonly ISellerConditions _conditions;
    private readonly SellerVisibility _visibility;
    private readonly SellerItems _items;
    private readonly IListingPublication _publication;
    private readonly IReputationScoreCalculator _scores;
    private readonly IExternalNotificationReach _reach;

    public SellerPanelService(
        AppDbContext db,
        SellerEntry entry,
        ISellerConditions conditions,
        SellerVisibility visibility,
        SellerItems items,
        IListingPublication publication,
        IReputationScoreCalculator scores,
        IExternalNotificationReach reach)
    {
        _db = db;
        _entry = entry;
        _conditions = conditions;
        _visibility = visibility;
        _items = items;
        _publication = publication;
        _scores = scores;
        _reach = reach;
    }

    private enum State
    {
        ON_SALE,
        HIDDEN,
        IN_REVIEW,
        CLOSED,
    }

    public Task<SellingAnswer<SellerPanelDto>> GetOverviewAsync(Guid sellerId, CancellationToken cancellationToken) =>
        SellerEntry.OrBusyAsync(() => GetOverviewCoreAsync(sellerId, cancellationToken));

    private async Task<SellingAnswer<SellerPanelDto>> GetOverviewCoreAsync(Guid sellerId, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken, Always);
        return entry.Ended<SellerPanelDto>()
            ?? await DeadlockRetry.RunAsync(ct => ReadOverviewAsync(entry.Seller!, entry.Terms, ct), cancellationToken);
    }

    private async Task<SellingAnswer<SellerPanelDto>> ReadOverviewAsync(
        SellerState seller, MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        var sellerId = seller.User.Id;
        var state = await _visibility.ReadAsync(seller, terms, cancellationToken);

        var waiting = await (
            from order in _db.Set<MarketplaceOrder>()
            join listing in _db.Set<MarketplaceListing>() on order.ListingId equals listing.Id
            join product in _db.Set<MarketplaceProduct>() on listing.ProductId equals product.Id
            where order.SellerId == sellerId && order.Status == MarketplaceOrderStatus.AWAITING_SELLER
            select new
            {
                order.Id,
                order.Number,
                order.ApprovalDeadline,
                order.TimeoutFrozenAt,
                order.TimeoutRemainingSeconds,
                product.MarketHashName,
                product.Exterior,
            }).ToListAsync(cancellationToken);
        var pending = waiting
            .Select(o => new PendingOrderDto(
                o.Id, OrderNumber(o.Number), ProductNames.ItemName(o.MarketHashName, o.Exterior),
                // Maintenance stops the clock of every order (05 §12.8).
                Math.Max(0, o.TimeoutFrozenAt is not null
                    ? o.TimeoutRemainingSeconds ?? 0
                    : (int)(o.ApprovalDeadline - terms.Now).TotalSeconds)))
            .OrderBy(o => o.ApprovalRemainingSeconds).ThenBy(o => o.Number, StringComparer.Ordinal)
            .ToList();

        var awaitingSettlement = await _db.Set<Transaction>()
            .Where(t => t.SellerId == sellerId && t.Channel == TransactionChannel.MARKETPLACE
                && t.Status == TransactionStatus.ITEM_DELIVERED && t.SettlementVerifiedAt == null)
            .SumAsync(t => t.Price, cancellationToken);
        var ordersToAnswer = await _db.Set<MarketplaceOrder>().CountAsync(
            o => (o.SellerId == sellerId || o.BuyerId == sellerId) && o.Status == MarketplaceOrderStatus.AWAITING_SELLER,
            cancellationToken);
        var ordersRunning = await _db.Set<Transaction>().CountAsync(
            t => (t.SellerId == sellerId || t.BuyerId == sellerId) && t.Channel == TransactionChannel.MARKETPLACE
                && !TransactionStatusSets.Terminal.Contains(t.Status),
            cancellationToken);

        return SellingAnswer<SellerPanelDto>.Of(new SellerPanelDto(
            seller.Account.IsSelling,
            state.Reasons,
            pending,
            MarketPrice.Format(state.Open.Where(l => state.Visible.Contains(l.Id)).Sum(l => l.Price)),
            MarketPrice.Format(awaitingSettlement),
            seller.Account.AverageApprovalSeconds,
            await _scores.ComputeAsync(
                seller.User.CompletedTransactionCount, seller.User.SuccessfulTransactionRate, seller.User.CreatedAt,
                terms.Now, cancellationToken),
            await _reach.HasChannelAsync(sellerId, cancellationToken),
            state.Open.Count,
            state.Open.SelectMany(l => l.Networks).GroupBy(n => n).OrderBy(g => g.Key)
                .Select(g => new NetworkListingCountDto(g.Key.ToString(), g.Count())).ToList(),
            ordersToAnswer + ordersRunning));
    }

    public Task<SellingAnswer<MarketPageDto<SellerListingDto>>> ListAsync(
        Guid sellerId, SellerListingsRequest request, CancellationToken cancellationToken) =>
        SellerEntry.OrBusyAsync(() => ListCoreAsync(sellerId, request, cancellationToken));

    private async Task<SellingAnswer<MarketPageDto<SellerListingDto>>> ListCoreAsync(
        Guid sellerId, SellerListingsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var entry = await _entry.EnterAsync(sellerId, cancellationToken, Always);
        return entry.Ended<MarketPageDto<SellerListingDto>>()
            ?? await DeadlockRetry.RunAsync(ct => ReadListAsync(entry.Seller!, request, entry.Terms, ct), cancellationToken);
    }

    private async Task<SellingAnswer<MarketPageDto<SellerListingDto>>> ReadListAsync(
        SellerState seller, SellerListingsRequest request, MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        var sellerId = seller.User.Id;
        if (!TryRead(request, out var wanted, out var assetIds))
            return SellingAnswer<MarketPageDto<SellerListingDto>>.Refused(TransactionErrorCodes.ValidationError);
        var paging = MarketPaging.Parse(request.Page, request.PageSize);

        // The publication rule itself decides what is hidden; the reasons only explain it.
        var visibleIds = _publication.PublishedListings(terms)
            .Where(o => o.Listing.SellerId == sellerId).Select(o => o.Listing.Id);
        var listings = _db.Set<MarketplaceListing>().AsNoTracking().Where(l => l.SellerId == sellerId);
        if (assetIds is not null) listings = listings.Where(l => assetIds.Contains(l.ItemAssetId));
        listings = wanted switch
        {
            // A reserved listing is still being sold.
            State.ON_SALE => listings.Where(l =>
                l.Status == MarketplaceListingStatus.RESERVED || visibleIds.Contains(l.Id)),
            State.HIDDEN => listings.Where(l =>
                l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt > terms.Now && !visibleIds.Contains(l.Id)),
            State.IN_REVIEW => listings.Where(l => l.Status == MarketplaceListingStatus.IN_REVIEW),
            // Its time has run out and the job has not come by yet.
            State.CLOSED => listings.Where(l => l.Status == MarketplaceListingStatus.CLOSED
                || (l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt <= terms.Now)),
            _ => listings,
        };

        var totalCount = await listings.CountAsync(cancellationToken);
        var page = await (
            from listing in listings.Include(l => l.Networks)
            join product in _db.Set<MarketplaceProduct>().AsNoTracking() on listing.ProductId equals product.Id
            orderby listing.CreatedAt descending, listing.Id
            select new { Listing = listing, Product = product, IsVisible = visibleIds.Contains(listing.Id) })
            .Skip(paging.Offset).Take(paging.PageSize)
            .ToListAsync(cancellationToken);

        var cheapest = await _publication.CheapestByOthersAsync(
            terms, sellerId, page.Select(p => p.Product.Id).Distinct().ToList(), cancellationToken);
        var addresses = await _conditions.ReadAddressesAsync(sellerId, cancellationToken);
        var open = await _items.OpenListingsAsync(sellerId, terms.Now, cancellationToken);
        var inSale = await _items.InSaleAsync(sellerId, cancellationToken);

        return SellingAnswer<MarketPageDto<SellerListingDto>>.Of(new MarketPageDto<SellerListingDto>(
            page.Select(row =>
            {
                var (listing, product) = (row.Listing, row.Product);
                var networks = listing.Networks.Select(n => n.Network).Order().ToList();
                var isOver = listing.Status == MarketplaceListingStatus.ACTIVE && listing.ExpiresAt <= terms.Now;
                var closeReason = isOver ? MarketplaceListingCloseReason.EXPIRED : listing.CloseReason;
                IReadOnlyList<string> hidden = [];
                if (listing.Status == MarketplaceListingStatus.ACTIVE && !isOver && !row.IsVisible)
                {
                    hidden = HiddenReasons.Of(seller, addresses, listing.Price, networks, terms);
                    if (hidden.Count == 0) hidden = [HiddenReasons.ItemInSale];
                }
                decimal? other = cheapest.TryGetValue(product.Id, out var price) ? price : null;
                return new SellerListingDto(
                    listing.Id, listing.ItemAssetId, product.Slug,
                    ProductNames.ItemName(product.MarketHashName, product.Exterior), product.Exterior?.ToString(),
                    product.IconUrl, MarketplaceBrowseService.WithoutTrailingZeros(listing.WearValue),
                    (isOver ? MarketplaceListingStatus.CLOSED : listing.Status).ToString(),
                    terms.IsOpen ? row.IsVisible && (other is null || listing.Price <= other) : null,
                    hidden, closeReason?.ToString(), listing.CloseNote,
                    closeReason is { } reason && !ListingTransitions.NotReopenable.Contains(reason)
                        && !open.ContainsKey(listing.ItemAssetId) && !inSale.Contains(listing.ItemAssetId),
                    MarketPrice.Format(listing.Price), other is { } o ? MarketPrice.Format(o) : null,
                    listing.ExpiresAt, networks.Select(n => n.ToString()).ToList(), listing.ActiveOrderId);
            }).ToList(),
            totalCount, paging.Page, paging.PageSize));
    }

    private static bool TryRead(SellerListingsRequest request, out State? state, out List<string>? assetIds)
    {
        (state, assetIds) = (null, null);
        if (!string.IsNullOrEmpty(request.State))
        {
            // By name only: Enum.TryParse would also take a number.
            var known = Enum.GetValues<State>().Where(s => s.ToString() == request.State).ToList();
            if (known.Count == 0) return false;
            state = known[0];
        }
        if (string.IsNullOrEmpty(request.AssetIds)) return true;
        assetIds = request.AssetIds.Split(',').Distinct(StringComparer.Ordinal).ToList();
        return assetIds.Count <= ListingPublisher.MaxItems
            && assetIds.All(id => id.Length is > 0 and <= 20 && id.All(char.IsAsciiDigit));
    }

    /// <summary>The number people read out to each other (07 §13.6).</summary>
    public static string OrderNumber(int number) => "SK-" + number.ToString(CultureInfo.InvariantCulture);
}

/// <summary>T191 — the listings a new payout address keeps from selling (07 §13.9, U3).</summary>
public sealed class PayoutAddressListingImpact : IPayoutAddressListingImpact
{
    /// <summary>The address page waits no longer than this for a number it can do without.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private readonly AppDbContext _db;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly ISellerConditions _conditions;
    private readonly TimeProvider _clock;
    private readonly ILogger<PayoutAddressListingImpact> _logger;

    public PayoutAddressListingImpact(
        AppDbContext db, IMarketplaceTermsProvider terms, ISellerConditions conditions, TimeProvider clock,
        ILogger<PayoutAddressListingImpact> logger)
    {
        _db = db;
        _terms = terms;
        _conditions = conditions;
        _clock = clock;
        _logger = logger;
    }

    public async Task<int?> CountAsync(Guid userId, BlockchainNetwork network, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Patience);
        try
        {
            return await ReadCountAsync(userId, network, limit.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested || ex is not OperationCanceledException)
        {
            // The address is saved: P2P's answer must not fail, or wait, over a number (O1).
            _logger.LogError("The listings on a changed address could not be counted: {ErrorType}.", ex.GetType().Name);
            return null;
        }
    }

    private async Task<int?> ReadCountAsync(Guid userId, BlockchainNetwork network, CancellationToken cancellationToken)
    {
        if (!await _terms.IsOpenAsync(cancellationToken)) return null;
        var open = await SellerVisibility.OpenListingsAsync(
            _db, userId, _clock.GetUtcNow().UtcDateTime, cancellationToken);
        if (open.Count == 0) return null;

        var terms = await _terms.GetAsync(cancellationToken);
        var isWaiting = terms.Networks.Any(n => n.Network == network)
            && (await _conditions.ReadAddressesAsync(userId, cancellationToken))
                .Any(a => a.Network == network && SellerNetworks.IsWaiting(a, terms));
        return isWaiting ? open.Count(l => l.Networks.Contains(network)) : 0;
    }
}
