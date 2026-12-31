using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T191 — what buyers see of a seller now, and what hides the rest (07 §13.6). Worked out
/// at every request: a reason that has ended is gone without any job (02 §24.2).
/// </summary>
public sealed class SellerVisibility
{
    private readonly AppDbContext _db;
    private readonly ISellerConditions _conditions;
    private readonly IListingPublication _publication;

    public SellerVisibility(AppDbContext db, ISellerConditions conditions, IListingPublication publication)
    {
        _db = db;
        _conditions = conditions;
        _publication = publication;
    }

    public async Task<SellerVisibilityState> ReadAsync(
        SellerState seller, MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(terms);
        var sellerId = seller.User.Id;
        var open = await OpenListingsAsync(_db, sellerId, terms.Now, cancellationToken);
        var visible = await _publication.PublishedListings(terms)
            .Where(o => o.Listing.SellerId == sellerId)
            .Select(o => o.Listing.Id)
            .ToListAsync(cancellationToken);
        var addresses = await _conditions.ReadAddressesAsync(sellerId, cancellationToken);

        var reasons = HiddenReasons.OfSeller(seller, terms).Select(code => Describe(code, seller, terms, open.Count > 0))
            .OfType<HiddenReasonDto>().ToList();
        // A network with no room belongs to one listing, unless it holds them all.
        var onSale = open.Where(l => l.Status == MarketplaceListingStatus.ACTIVE).ToList();
        if (onSale.Count > 0 && onSale.All(l =>
                HiddenReasons.OfListing(addresses, l.Price, l.Networks, terms) == HiddenReasons.Congested))
            reasons.Add(new HiddenReasonDto(HiddenReasons.Congested, null, null, [], CanReopen: false));
        return new SellerVisibilityState(open, visible.ToHashSet(), reasons);
    }

    /// <summary>On sale, hidden, reserved or in review; one whose time has run out is not open.</summary>
    internal static async Task<IReadOnlyList<OpenListing>> OpenListingsAsync(
        AppDbContext db, Guid sellerId, DateTime nowUtc, CancellationToken cancellationToken) =>
        await db.Set<MarketplaceListing>()
            .Where(l => l.SellerId == sellerId
                && l.Status != MarketplaceListingStatus.CLOSED
                && !(l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt <= nowUtc))
            .Select(l => new OpenListing(l.Id, l.Status, l.Price, l.Networks.Select(n => n.Network).ToList()))
            .ToListAsync(cancellationToken);

    private static HiddenReasonDto? Describe(string code, SellerState seller, MarketplaceTerms terms, bool hasListings)
    {
        var missing = code == HiddenReasons.AccountCondition
            ? HiddenReasons.MissingConditions(seller, terms.Now)
                // Steam is first asked when something goes on sale; before that nobody has to do anything.
                .Where(c => hasListings || c != TransactionErrorCodes.SteamUnavailable).ToList()
            : [];
        if (code == HiddenReasons.AccountCondition && missing.Count == 0) return null;
        return new HiddenReasonDto(
            code,
            code == HiddenReasons.SalesBan ? seller.Account.SalesBannedUntil : null,
            code == HiddenReasons.OrderLimit ? seller.UndeliveredOrders : null,
            missing,
            HiddenReasons.Reopenable.Contains(code));
    }
}

/// <param name="Visible">The listings that can be seen and bought.</param>
/// <param name="Reasons">What hides all of them; empty when nothing does.</param>
public sealed record SellerVisibilityState(
    IReadOnlyList<OpenListing> Open, IReadOnlySet<Guid> Visible, IReadOnlyList<HiddenReasonDto> Reasons);

public sealed record OpenListing(
    Guid Id, MarketplaceListingStatus Status, decimal Price, IReadOnlyList<BlockchainNetwork> Networks);
