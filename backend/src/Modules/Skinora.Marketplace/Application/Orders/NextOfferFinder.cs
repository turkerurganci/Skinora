using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Networks;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T193 (11) — the cheapest other listing of the same product this buyer could order now
/// (07 §13.7 <c>nextOffer</c>). The buyer's own listings, the one that has just gone and
/// sellers the buyer already waits for are left out.
/// </summary>
public sealed class NextOfferFinder
{
    private readonly IListingPublication _publication;
    private readonly INetworkFeeQuoteService _networkFees;
    private readonly IBlockchainNetworkAvailability _networks;

    public NextOfferFinder(
        IListingPublication publication, INetworkFeeQuoteService networkFees, IBlockchainNetworkAvailability networks)
    {
        _publication = publication;
        _networkFees = networkFees;
        _networks = networks;
    }

    /// <param name="wantedNetwork">The total is given on this network when the offer accepts it; otherwise on the cheapest one.</param>
    /// <returns>Null when there is none, or the buyer can order nothing at all.</returns>
    public async Task<NextOfferDto?> FindAsync(
        MarketplaceListing gone, BuyerStanding buyer, BlockchainNetwork? wantedNetwork, MarketplaceTerms terms,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gone);
        terms = Reachable(terms, _networks);
        if (Offers(gone.ProductId, gone.Id, buyer, terms) is not { } offers) return null;
        var offer = await MarketplaceBrowseService
            .Order(offers.Select(MarketplaceBrowseService.Scored(terms)), OfferSort.Price)
            .Select(MarketplaceBrowseService.ToRow)
            .FirstOrDefaultAsync(cancellationToken);
        if (offer is null) return null;

        var networks = await _publication.SellableNetworks(terms)
            .Where(n => n.ListingId == offer.Id).Select(n => n.Network).ToListAsync(cancellationToken);
        if (wantedNetwork is { } wanted && networks.Contains(wanted)) networks = [wanted];
        decimal? total = null;
        foreach (var network in networks)
        {
            var fee = await _networkFees.GetBuyerNetworkFeeAsync(network, StablecoinType.USDT, cancellationToken);
            var quote = OrderQuote.Of(offer.Price, terms.CommissionRate, fee.Amount);
            if (total is null || quote.TotalAmount < total) total = quote.TotalAmount;
        }
        // Sold between the two reads.
        if (total is null) return null;

        return new NextOfferDto(
            offer.Id, MarketPrice.Format(offer.Price), MarketPrice.Format(total.Value),
            MarketPrice.Format(offer.Price - gone.Price), MarketplaceBrowseService.WithoutTrailingZeros(offer.Wear),
            MarketplaceBrowseService.Summary(offer));
    }

    /// <summary>
    /// T194 — only the price of that offer, for the notice of a closed order. Asks nothing but
    /// the database, so it may be called inside a transaction.
    /// </summary>
    /// <param name="exceptSeller">A seller who is about to be hidden.</param>
    public async Task<decimal?> FindPriceAsync(
        Guid productId, Guid goneListingId, Guid? exceptSeller, BuyerStanding buyer, MarketplaceTerms terms,
        CancellationToken cancellationToken) =>
        Offers(productId, goneListingId, buyer, Reachable(terms, _networks)) is not { } offers
            ? null
            : await offers.Where(o => exceptSeller == null || o.Listing.SellerId != exceptSeller)
                .MinAsync(o => (decimal?)o.Listing.Price, cancellationToken);

    /// <summary>What this buyer could order instead; null when nothing at all.</summary>
    private IQueryable<PublishedListing>? Offers(
        Guid productId, Guid goneListingId, BuyerStanding buyer, MarketplaceTerms terms)
    {
        ArgumentNullException.ThrowIfNull(buyer);
        if (buyer.Blockers(terms.Now).Any()) return null;
        var buyerId = buyer.User.Id;
        var waitedFor = buyer.Waiting.Select(o => o.SellerId).Distinct()
            .Where(sellerId => buyer.BlockerWith(sellerId) is not null).ToList();
        return _publication.PublishedListings(terms).Where(o =>
            o.Listing.ProductId == productId && o.Listing.Id != goneListingId
            && o.Listing.SellerId != buyerId && !waitedFor.Contains(o.Listing.SellerId));
    }

    /// <summary>
    /// The terms without the networks whose own service is down or stopped: open on the
    /// marketplace, but no order can be placed on them (P2P's "network unavailable").
    /// </summary>
    internal static MarketplaceTerms Reachable(MarketplaceTerms terms, IBlockchainNetworkAvailability networks) =>
        terms with { Networks = terms.Networks.Where(n => networks.IsOpenForNewTransactions(n.Network)).ToList() };
}
