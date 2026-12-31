using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Listings;

/// <summary>
/// T189 (⚠ GÜVENLİK) — the only place that says which listings are on sale
/// (02 §24.2 "Yayın koşulu", 05 §12.11). The list, the product and seller pages,
/// the next offer, "match the cheapest" and "Buy" all start from it; a second
/// copy of the rule is not written.
/// </summary>
public interface IListingPublication
{
    /// <summary>The listings that can be seen and bought, with their seller.</summary>
    IQueryable<PublishedListing> PublishedListings(MarketplaceTerms terms);

    /// <summary>
    /// The networks each listing can be sold on now (02 §24.2 "Satılabilir ağ").
    /// Part of the rule above; read on its own only to show the networks of
    /// listings that rule let through.
    /// </summary>
    IQueryable<SellableNetwork> SellableNetworks(MarketplaceTerms terms);
}

/// <summary>T191 — questions the seller's pages share, over the one rule above.</summary>
public static class ListingPublicationQueries
{
    /// <summary>The cheapest offer of anybody but this seller that can be bought now, by product.</summary>
    public static Task<Dictionary<Guid, decimal>> CheapestByOthersAsync(
        this IListingPublication publication, MarketplaceTerms terms, Guid sellerId,
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(publication);
        return publication.PublishedListings(terms)
            .Where(o => productIds.Contains(o.Listing.ProductId) && o.Listing.SellerId != sellerId)
            .GroupBy(o => o.Listing.ProductId)
            .Select(g => new { ProductId = g.Key, Price = g.Min(o => o.Listing.Price) })
            .ToDictionaryAsync(g => g.ProductId, g => g.Price, cancellationToken);
    }
}

/// <summary>A listing on sale. Never leaves the server; answers use <c>MarketplaceBrowseDtos</c>.</summary>
public sealed class PublishedListing
{
    public required MarketplaceListing Listing { get; init; }
    public required MarketplaceAccount Account { get; init; }
    public required User Seller { get; init; }
}

/// <inheritdoc cref="IListingPublication.SellableNetworks"/>
public sealed class SellableNetwork
{
    public required Guid ListingId { get; init; }
    public required BlockchainNetwork Network { get; init; }
}

/// <inheritdoc cref="IListingPublication"/>
public sealed class ListingPublication : IListingPublication
{
    private readonly AppDbContext _db;
    private readonly IFlaggedAccountsQuery _flaggedAccounts;

    public ListingPublication(AppDbContext db, IFlaggedAccountsQuery flaggedAccounts)
    {
        _db = db;
        _flaggedAccounts = flaggedAccounts;
    }

    public IQueryable<PublishedListing> PublishedListings(MarketplaceTerms terms)
    {
        var flaggedUserIds = _flaggedAccounts.FlaggedUserIds();
        var transactions = _db.Set<Transaction>();
        var orders = _db.Set<MarketplaceOrder>();

        return
            from candidate in WithNetworks(terms)
            let listing = candidate.Listing
            join account in _db.Set<MarketplaceAccount>().AsNoTracking() on listing.SellerId equals account.UserId
            // A deleted user is left out by the global filter.
            join seller in _db.Set<User>().AsNoTracking() on listing.SellerId equals seller.Id
            where terms.IsOpen

                // The listing: not under review, reserved, closed or expired.
                && listing.Status == MarketplaceListingStatus.ACTIVE
                && listing.ExpiresAt > terms.Now

                // The seller is selling.
                && account.IsSelling
                && account.NoResponseSince == null
                && account.InventoryPrivateSince == null
                && (account.SalesBannedUntil == null || account.SalesBannedUntil <= terms.Now)
                && account.ActiveSellerReviewId == null

                // The seller may sell: last known results, an order checks afresh.
                && account.TradeEligibility == TradeEligibilitySnapshot.ELIGIBLE
                && seller.MobileAuthenticatorVerified
                && !seller.IsSuspended
                && !seller.IsDeactivated
                && !flaggedUserIds.Contains(seller.Id)

                // Room for one more approved, undelivered order (02 §24.6).
                && transactions.Count(t =>
                    t.SellerId == listing.SellerId
                    && t.Channel == TransactionChannel.MARKETPLACE
                    && (t.Status == TransactionStatus.SELLER_CONFIRMED || t.Status == TransactionStatus.PAYMENT_RECEIVED))
                    < (seller.CreatedAt > terms.NewAccountSince ? terms.SellerOrderLimitNewAccount : terms.SellerOrderLimit)

                // The item is in no other sale, on either channel (02 §2.3).
                && !transactions.Any(t =>
                    t.SellerId == listing.SellerId
                    && t.ItemAssetId == listing.ItemAssetId
                    && !EF.Constant(TransactionStatusSets.Terminal).Contains(t.Status))
                && !orders.Any(o =>
                    o.SellerId == listing.SellerId
                    && o.ItemAssetId == listing.ItemAssetId
                    && o.Status == MarketplaceOrderStatus.AWAITING_SELLER)

                && candidate.Networks.Any()
            select new PublishedListing { Listing = listing, Account = account, Seller = seller };
    }

    public IQueryable<SellableNetwork> SellableNetworks(MarketplaceTerms terms) =>
        from candidate in WithNetworks(terms)
        from network in candidate.Networks
        select new SellableNetwork { ListingId = candidate.Listing.Id, Network = network };

    /// <summary>
    /// Each listing with the networks it can be sold on: accepted by the seller,
    /// a usable payout address there, room on the network and a price it takes.
    /// </summary>
    private IQueryable<ListingWithNetworks> WithNetworks(MarketplaceTerms terms)
    {
        // Null = no new sales there; a network not named below is closed too.
        var ethereumMinimum = MinPriceOn(terms, BlockchainNetwork.ETHEREUM);
        var tronMinimum = MinPriceOn(terms, BlockchainNetwork.TRON);
        var accepted = _db.Set<MarketplaceListingNetwork>().AsNoTracking();
        var addresses = _db.Set<UserWalletAddress>().AsNoTracking();

        return _db.Set<MarketplaceListing>().AsNoTracking().Select(listing => new ListingWithNetworks
        {
            Listing = listing,
            Networks = accepted
                .Where(n => n.ListingId == listing.Id
                    && (n.Network == BlockchainNetwork.ETHEREUM && ethereumMinimum != null && listing.Price >= ethereumMinimum
                        || n.Network == BlockchainNetwork.TRON && tronMinimum != null && listing.Price >= tronMinimum)
                    && addresses.Any(a => a.UserId == listing.SellerId
                        && a.Network == n.Network
                        && a.Type == WalletAddressType.PAYOUT
                        && (a.ChangedAt == null || a.ChangedAt <= terms.PayoutAddressUsableSince)))
                .Select(n => n.Network).AsEnumerable(),
        });
    }

    private static decimal? MinPriceOn(MarketplaceTerms terms, BlockchainNetwork network) =>
        terms.Networks.FirstOrDefault(n => n.Network == network && n.HasRoom)?.MinPrice;

    private sealed class ListingWithNetworks
    {
        public required MarketplaceListing Listing { get; init; }
        public required IEnumerable<BlockchainNetwork> Networks { get; init; }
    }
}
