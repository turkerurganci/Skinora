using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Networks;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>T193 — MK5, the page on which the buyer sees the total and agrees to it (04 §7.13). Reads only; Steam is not asked.</summary>
public interface ICheckoutService
{
    Task<OrderAnswer<CheckoutDto>> GetAsync(Guid buyerId, Guid listingId, CancellationToken cancellationToken);
}

/// <inheritdoc cref="ICheckoutService"/>
public sealed class CheckoutService : ICheckoutService
{
    private readonly AppDbContext _db;
    private readonly BuyerEntry _entry;
    private readonly IListingPublication _publication;
    private readonly IBlockchainNetworkAvailability _networks;
    private readonly INetworkFeeQuoteService _networkFees;
    private readonly NextOfferFinder _nextOffers;
    private readonly IBuyMemory _memory;

    public CheckoutService(
        AppDbContext db,
        BuyerEntry entry,
        IListingPublication publication,
        IBlockchainNetworkAvailability networks,
        INetworkFeeQuoteService networkFees,
        NextOfferFinder nextOffers,
        IBuyMemory memory)
    {
        _db = db;
        _entry = entry;
        _publication = publication;
        _networks = networks;
        _networkFees = networkFees;
        _nextOffers = nextOffers;
        _memory = memory;
    }

    public async Task<OrderAnswer<CheckoutDto>> GetAsync(
        Guid buyerId, Guid listingId, CancellationToken cancellationToken)
    {
        try
        {
            var entry = await _entry.EnterAsync(buyerId, cancellationToken);
            return entry.Ended<CheckoutDto>()
                ?? await DeadlockRetry.RunAsync(
                    ct => ReadAsync(entry.Buyer!, listingId, entry.Terms, ct), cancellationToken);
        }
        catch (Exception ex) when (BuyerEntry.IsBusy(ex))
        {
            return OrderAnswer<CheckoutDto>.Refused(BuyerEntry.Busy);
        }
    }

    private async Task<OrderAnswer<CheckoutDto>> ReadAsync(
        BuyerStanding buyer, Guid listingId, MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        var listing = await _db.Set<MarketplaceListing>().AsNoTracking()
            .SingleOrDefaultAsync(l => l.Id == listingId, cancellationToken);
        if (listing is null) return Refused(OrderCodes.ListingNotFound);
        if (listing.SellerId == buyer.User.Id) return Refused(OrderCodes.OwnListing);

        var blockedFor = await _memory.BlockedForSecondsAsync(buyer.User.Id, buyer.Limits.FailedAttempts);
        var offer = await _publication.PublishedListings(terms).Where(o => o.Listing.Id == listingId)
            .Select(MarketplaceBrowseService.Scored(terms)).Select(MarketplaceBrowseService.ToRow)
            .SingleOrDefaultAsync(cancellationToken);
        if (offer is null)
        {
            var next = blockedFor > 0
                ? null
                : await _nextOffers.FindAsync(listing, buyer, wantedNetwork: null, terms, cancellationToken);
            return Refused(OrderCodes.ListingNotAvailable, new { nextOffer = next });
        }

        var product = await _db.Set<MarketplaceProduct>().AsNoTracking()
            .SingleAsync(p => p.Id == listing.ProductId, cancellationToken);
        // The price of the row that was let through, for every amount on the page.
        var quotes = await QuotesAsync(buyer, offer.Id, offer.Price, terms, cancellationToken);
        var perItem = OrderQuote.Of(offer.Price, terms.CommissionRate, networkFeeAmount: 0m);
        return OrderAnswer<CheckoutDto>.Of(new CheckoutDto(
            new CheckoutListingDto(
                offer.Id, product.Slug, ProductNames.ItemName(product.MarketHashName, product.Exterior),
                product.Exterior?.ToString(), product.IconUrl, MarketplaceBrowseService.WithoutTrailingZeros(offer.Wear),
                offer.PaintSeed, offer.Phase, MarketplaceBrowseService.Stickers(offer.Stickers),
                MarketplaceBrowseService.Summary(offer)),
            MarketPrice.Format(perItem.Price),
            MarketplaceBrowseService.WithoutTrailingZeros(perItem.CommissionRate),
            MarketPrice.Format(perItem.CommissionAmount),
            quotes,
            HasTradeUrl: !string.IsNullOrWhiteSpace(buyer.User.SteamTradeUrl),
            terms.ApprovalTimeoutMinutes,
            terms.PaymentTimeoutMinutes,
            Blockers(buyer, listing.SellerId, blockedFor, terms)));
    }

    private async Task<List<NetworkQuoteDto>> QuotesAsync(
        BuyerStanding buyer, Guid listingId, decimal price, MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        var networks = await _publication.SellableNetworks(NextOfferFinder.Reachable(terms, _networks))
            .Where(n => n.ListingId == listingId).Select(n => n.Network).ToListAsync(cancellationToken);
        var addresses = await _db.Set<UserWalletAddress>().AsNoTracking()
            .Where(w => w.UserId == buyer.User.Id && w.Type == WalletAddressType.REFUND)
            .Select(w => new { w.Network, w.ChangedAt })
            .ToListAsync(cancellationToken);

        var quotes = new List<NetworkQuoteDto>();
        foreach (var network in networks.Order())
        {
            var fee = await _networkFees.GetBuyerNetworkFeeAsync(network, StablecoinType.USDT, cancellationToken);
            var quote = OrderQuote.Of(price, terms.CommissionRate, fee.Amount);
            var address = addresses.SingleOrDefault(a => a.Network == network);
            var usableAt = address?.ChangedAt + TimeSpan.FromHours(terms.RefundAddressCooldownHours ?? 0);
            quotes.Add(new NetworkQuoteDto(
                network.ToString(), MarketPrice.Format(quote.NetworkFeeAmount), MarketPrice.Format(quote.TotalAmount),
                HasRefundAddress: address is not null,
                RefundCooldownEndsAt: usableAt > terms.Now ? usableAt : null,
                // The first address of all does not wait (03 §13.5 step 3).
                NewAddressCooldownHours: address is null && addresses.Count > 0 ? terms.RefundAddressCooldownHours : null));
        }
        return quotes;
    }

    private static List<BuyerBlockerDto> Blockers(
        BuyerStanding buyer, Guid sellerId, int blockedForSeconds, MarketplaceTerms terms)
    {
        var blockers = new List<BuyerBlockerDto>();
        void Add(OrderRefusal? refusal)
        {
            if (refusal is not null) blockers.Add(new BuyerBlockerDto(refusal.Code, refusal.Details));
        }

        Add(buyer.Blocker);
        Add(buyer.BlockerWith(sellerId));
        if (blockedForSeconds > 0)
            Add(new OrderRefusal(OrderCodes.AttemptLimit, new { retryAfterSeconds = blockedForSeconds }));
        if (buyer.IsFlagged) Add(new OrderRefusal(TransactionErrorCodes.AccountFlagged));
        if (buyer.User.SteamAccountCreatedAt?.AddDays(SteamTradeEligibilityChecker.SteamTradeEligibilityWaitDays) > terms.Now)
            Add(new OrderRefusal(TransactionErrorCodes.SteamAccountTooNew));
        return blockers;
    }

    private static OrderAnswer<CheckoutDto> Refused(string code, object? details = null) =>
        OrderAnswer<CheckoutDto>.Refused(new OrderRefusal(code, details));
}
