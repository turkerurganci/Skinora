using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Administration;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Application.Settings;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>T193 (⚠ PARA) — MK19, "Buy" (03 §13.5).</summary>
public interface IOrderPlacer
{
    Task<OrderAnswer<MarketOrderDto>> PlaceAsync(
        Guid buyerId, PlaceOrderRequest? request, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IOrderPlacer"/>
/// <remarks>
/// <para>
/// Every condition is asked twice by the same code (<see cref="CheckAsync"/>): first
/// without a lock, so a refused request costs neither a lock nor a Steam read, then again
/// under the lock of both parties, because seconds have passed. Steam is asked in between,
/// outside the database transaction (05 §12.4, §12.5).
/// </para>
/// <para>
/// ⚠ PARA — nothing is asked of the buyer's money here. The order fixes what will be asked
/// after the approval, so what it stores is what was compared with the buyer's total.
/// </para>
/// </remarks>
public sealed class OrderPlacer : IOrderPlacer
{
    /// <summary>07 §13.7: when a request that is still running is asked about again.</summary>
    public const int InProgressRetrySeconds = 2;

    /// <summary>
    /// How often the order is written again when something passed the check but not the
    /// row: a number that is taken, or a listing that changed a moment before.
    /// </summary>
    private const int MaxTries = 3;

    private readonly AppDbContext _db;
    private readonly BuyerEntry _entry;
    private readonly BuyerStandingReader _buyers;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly IListingPublication _publication;
    private readonly ListingTransitions _listings;
    private readonly ISellerConditions _sellers;
    private readonly ISellerVolumeRule _volume;
    private readonly IMarketplaceAccounts _accounts;
    private readonly IBlockchainNetworkAvailability _networks;
    private readonly INetworkFeeQuoteService _networkFees;
    private readonly IMarketplaceSteamReads _reads;
    private readonly ITradeHoldChecker _tradeHold;
    private readonly BuyerConditionsFactory _conditions;
    private readonly NextOfferFinder _nextOffers;
    private readonly OrderViews _views;
    private readonly IBuyMemory _memory;
    private readonly IOutboxService _outbox;
    private readonly TimeProvider _clock;
    private readonly ILogger<SteamTradeEligibilityChecker> _tradeLogger;

    public OrderPlacer(
        AppDbContext db,
        BuyerEntry entry,
        BuyerStandingReader buyers,
        IMarketplaceTermsProvider terms,
        IListingPublication publication,
        ListingTransitions listings,
        ISellerConditions sellers,
        ISellerVolumeRule volume,
        IMarketplaceAccounts accounts,
        IBlockchainNetworkAvailability networks,
        INetworkFeeQuoteService networkFees,
        IMarketplaceSteamReads reads,
        ITradeHoldChecker tradeHold,
        BuyerConditionsFactory conditions,
        NextOfferFinder nextOffers,
        OrderViews views,
        IBuyMemory memory,
        IOutboxService outbox,
        TimeProvider clock,
        ILogger<SteamTradeEligibilityChecker> tradeLogger)
    {
        _db = db;
        _entry = entry;
        _buyers = buyers;
        _terms = terms;
        _publication = publication;
        _listings = listings;
        _sellers = sellers;
        _volume = volume;
        _accounts = accounts;
        _networks = networks;
        _networkFees = networkFees;
        _reads = reads;
        _tradeHold = tradeHold;
        _conditions = conditions;
        _nextOffers = nextOffers;
        _views = views;
        _memory = memory;
        _outbox = outbox;
        _clock = clock;
        _tradeLogger = tradeLogger;
    }

    public async Task<OrderAnswer<MarketOrderDto>> PlaceAsync(
        Guid buyerId, PlaceOrderRequest? request, CancellationToken cancellationToken)
    {
        try
        {
            var entry = await _entry.EnterAsync(buyerId, cancellationToken);
            if (entry.Ended<MarketOrderDto>() is { } ended) return ended;
            if (Purchase.TryRead(buyerId, request) is not { } purchase)
                return OrderAnswer<MarketOrderDto>.Refused(new OrderRefusal(TransactionErrorCodes.ValidationError));

            if (await RepeatAsync(purchase, cancellationToken) is { } repeat) return repeat;
            var running = RunningRequest.Of(buyerId, purchase.ClientRequestId);
            if (!await _memory.TryStartAsync(running))
                return OrderAnswer<MarketOrderDto>.Refused(
                    new OrderRefusal(OrderCodes.RequestInProgress, RetryAfterSeconds: InProgressRetrySeconds));
            try
            {
                return await PlaceNewAsync(purchase, entry.Terms, entry.Buyer!, cancellationToken);
            }
            finally
            {
                await _memory.FinishAsync(running);
            }
        }
        catch (Exception ex) when (BuyerEntry.IsBusy(ex))
        {
            // Also when the commit itself got no answer: the same request sent again finds the order.
            return OrderAnswer<MarketOrderDto>.Refused(BuyerEntry.Busy);
        }
    }

    private async Task<OrderAnswer<MarketOrderDto>> PlaceNewAsync(
        Purchase purchase, MarketplaceTerms terms, BuyerStanding buyer, CancellationToken cancellationToken)
    {
        var failedAttemptLimit = buyer.Limits.FailedAttempts;
        var blockedFor = await _memory.BlockedForSecondsAsync(purchase.BuyerId, failedAttemptLimit);
        var outcome = await RunAsync(purchase, terms, buyer, blockedFor, cancellationToken);
        if (outcome.AccountGone) return OrderAnswer<MarketOrderDto>.Gone;
        if (outcome.OrderId is { } orderId)
            return OrderAnswer<MarketOrderDto>.Of(
                await ReadAsync(ct => _views.ForBuyerAsync(orderId, ct), cancellationToken), isNew: true);

        // The same request, sent twice, may have placed the order meanwhile: then the
        // listing is taken, or the buyer waits for this seller, because of that very order.
        if (await RepeatAsync(purchase, cancellationToken) is { } repeat) return repeat;

        var refusal = outcome.Refusal!;
        // After the database transaction is over: a rollback takes no attempt back.
        if (OrderCodes.IsFailedAttempt(refusal.Code))
            await _memory.RecordFailedAttemptAsync(purchase.BuyerId, failedAttemptLimit);
        if (OrderCodes.HasNextOffer(refusal.Code) && outcome.Listing is { } gone)
        {
            var next = blockedFor > 0
                ? null
                : await ReadAsync(ct => FindNextOfferAsync(purchase, gone, ct), cancellationToken);
            refusal = refusal with { Details = new { nextOffer = next } };
        }
        return OrderAnswer<MarketOrderDto>.Refused(refusal);
    }

    private async Task<Outcome> RunAsync(
        Purchase purchase, MarketplaceTerms terms, BuyerStanding buyer, int blockedFor, CancellationToken cancellationToken)
    {
        PurchaseSteamCheck? asked = null;
        var look = await ReadAsync(async ct =>
        {
            if (await FindAsync(purchase.ListingId, ct) is not { } found) return null;
            asked ??= new PurchaseSteamCheck(
                _reads, _tradeHold, _conditions, _clock, _tradeLogger, purchase.BuyerId, found.Listing.SellerId);
            return new FirstLook(found, asked, await CheckAsync(
                purchase, found, terms, buyer, networkFee: null, blockedFor, asked.Asking(), ct));
        }, cancellationToken);
        if (look is null) return Outcome.Refused(OrderCodes.ListingNotFound);
        var (first, steam, check) = look;
        if (check.Refusal is { } refusal)
        {
            // Only the marketplace's own reads tell why Steam was not asked.
            if (refusal.Code == TransactionErrorCodes.SteamUnavailable && steam.Read?.Refusal is { } unread)
                refusal = unread.Reason switch
                {
                    MarketReadRefusalReason.Closed => BuyerEntry.Closed,
                    MarketReadRefusalReason.Busy => new OrderRefusal(SellingCodes.Busy, RetryAfterSeconds: unread.RetryAfterSeconds),
                    _ => new OrderRefusal(SellingCodes.ReadLimit, RetryAfterSeconds: unread.RetryAfterSeconds),
                };
            return new Outcome(refusal, Listing: first.Listing);
        }

        // "Not read" does not stop the order: the approval reads it again and no money has
        // been asked for (02 §24.7). A definite answer without the item does.
        var item = steam.Read!.Value.Inventory.Find(first.Listing.ItemAssetId);
        if (item.Item is null && (item.InventoryMissing || item.Visibility != InventoryVisibility.Unavailable))
            return Outcome.Refused(OrderCodes.ListingNotAvailable, first.Listing);

        await ReadAsync(async ct =>
        {
            await _accounts.EnsureAsync(first.Listing.SellerId, ct);
            return true;
        }, cancellationToken);
        for (var attempt = 0; attempt < MaxTries; attempt++)
        {
            try
            {
                var written = await DeadlockRetry.RunAsync(
                    ct => WriteAsync(
                        purchase, first.Listing.SellerId, check.Fixed!.Quote.NetworkFeeAmount, steam, ct),
                    cancellationToken);
                if (written is not null) return written;
            }
            catch (DbUpdateException ex) when (DbConstraintViolations.IsUnique(ex))
            {
                // The next look, under the lock again, sees the row that was in the way.
            }
        }
        return new Outcome(BuyerEntry.Busy, Listing: first.Listing);
    }

    /// <summary>The order, its event and the listing's reservation: all or nothing.</summary>
    /// <returns>Null when the listing changed after the check: look again.</returns>
    private async Task<Outcome?> WriteAsync(
        Purchase purchase, Guid sellerId, decimal networkFee, PurchaseSteamCheck steam, CancellationToken cancellationToken)
    {
        // What a failed attempt left in memory is not this one's.
        _db.ChangeTracker.Clear();
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        // Both: with only the seller's row the buyer could delete the account meanwhile.
        await _accounts.LockAsync([sellerId, purchase.BuyerId], cancellationToken);

        var terms = await _terms.GetAsync(cancellationToken);
        if (!terms.IsOpen) return new Outcome(BuyerEntry.Closed);
        if (await _buyers.ReadAsync(purchase.BuyerId, terms, cancellationToken) is not { } buyer)
            return Outcome.Gone;
        if (buyer.User.IsSuspended) return new Outcome(BuyerEntry.Suspended);
        // The read itself may have closed it.
        if (await FindAsync(purchase.ListingId, cancellationToken) is not { } found)
            return Outcome.Refused(OrderCodes.ListingNotFound);

        var check = await CheckAsync(
            purchase, found, terms, buyer, networkFee, blockedForSeconds: 0, steam.Remembering(), cancellationToken);
        if (check.Refusal is { } refusal) return new Outcome(refusal, Listing: found.Listing);

        var fixing = check.Fixed!;
        if (await _volume.StopSellerOverLimitAsync(sellerId, fixing.At, cancellationToken))
        {
            // The review is in this transaction; only the order is not.
            await transaction.CommitAsync(cancellationToken);
            return Outcome.Refused(OrderCodes.ListingNotAvailable, found.Listing);
        }

        var order = new MarketplaceOrder
        {
            Number = RandomNumberGenerator.GetInt32(MinNumber, MaxNumber + 1),
            ListingId = found.Listing.Id,
            SellerId = found.Listing.SellerId,
            BuyerId = purchase.BuyerId,
            ItemAssetId = found.Listing.ItemAssetId,
            ClientRequestId = purchase.ClientRequestId,
            Status = MarketplaceOrderStatus.AWAITING_SELLER,
            Price = fixing.Quote.Price,
            CommissionRate = fixing.Quote.CommissionRate,
            CommissionAmount = fixing.Quote.CommissionAmount,
            NetworkFeeAmount = fixing.Quote.NetworkFeeAmount,
            TotalAmount = fixing.Quote.TotalAmount,
            Network = purchase.Network,
            SellerPayoutAddress = fixing.SellerPayoutAddress,
            BuyerRefundAddress = fixing.BuyerRefundAddress,
            BuyerTradeUrl = fixing.BuyerTradeUrl,
            PaymentTimeoutMinutes = terms.PaymentTimeoutMinutes,
            PaymentGraceMinutes = terms.PaymentGraceMinutes[purchase.Network],
            DeliveryTimeoutMinutes = terms.DeliveryTimeoutMinutes,
            ApprovalDeadline = fixing.At.AddMinutes(terms.ApprovalTimeoutMinutes),
        };
        _db.Add(order);
        await _outbox.PublishAsync(
            new MarketplaceOrderCreatedEvent(
                Guid.NewGuid(), order.Id, order.SellerId, found.Product.MarketHashName, terms.ApprovalTimeoutMinutes,
                fixing.At),
            cancellationToken);
        // Orders come before listings in the lock order (05 §12.5).
        await _db.SaveChangesAsync(cancellationToken);
        if (!await _listings.ReserveAsync(found.Listing.Id, order.Id, order.Price, fixing.At, cancellationToken))
            return null;
        await transaction.CommitAsync(cancellationToken);
        return new Outcome(OrderId: order.Id);
    }

    /// <summary>Five digits and more, so the number says nothing about how many orders there are.</summary>
    private const int MinNumber = 10_000;
    private const int MaxNumber = 99_999_999;

    // ---------------- the conditions of 03 §13.5 step 5, in its order ----------------

    /// <param name="networkFee">Null = ask for it. On TRON that may call the chain's service: not inside a transaction.</param>
    private async Task<Check> CheckAsync(
        Purchase purchase, FoundListing found, MarketplaceTerms terms, BuyerStanding buyer, decimal? networkFee,
        int blockedForSeconds, BuyerConditions conditions, CancellationToken cancellationToken)
    {
        var listing = found.Listing;
        if (listing.SellerId == purchase.BuyerId) return Check.Refused(OrderCodes.OwnListing);
        if (!await _publication.PublishedListings(terms).AnyAsync(o => o.Listing.Id == listing.Id, cancellationToken))
            return new Check(await WhyNotOnSaleAsync(purchase, cancellationToken));

        var sellable = await _publication.SellableNetworks(NextOfferFinder.Reachable(terms, _networks))
            .Where(n => n.ListingId == listing.Id).Select(n => n.Network).ToListAsync(cancellationToken);
        if (!sellable.Contains(purchase.Network))
            return new Check(new OrderRefusal(SellingCodes.NetworkNotSellable, new
            {
                network = purchase.Network.ToString(),
                sellableNetworks = sellable.Order().Select(n => n.ToString()).ToList(),
            }));

        // ⚠ PARA — never an amount other than the one the buyer agreed to (02 §24.4).
        networkFee ??= (await _networkFees.GetBuyerNetworkFeeAsync(
            purchase.Network, StablecoinType.USDT, cancellationToken)).Amount;
        var quote = OrderQuote.Of(listing.Price, terms.CommissionRate, networkFee.Value);
        if (quote.Price != purchase.ExpectedPrice || quote.TotalAmount != purchase.ExpectedTotal)
            return new Check(new OrderRefusal(OrderCodes.TotalChanged, new
            {
                price = MarketPrice.Format(quote.Price),
                commissionRate = MarketplaceBrowseService.WithoutTrailingZeros(quote.CommissionRate),
                commissionAmount = MarketPrice.Format(quote.CommissionAmount),
                networkFeeAmount = MarketPrice.Format(quote.NetworkFeeAmount),
                totalAmount = MarketPrice.Format(quote.TotalAmount),
            }));

        if ((buyer.Blocker ?? buyer.BlockerWith(listing.SellerId)) is { } limit) return new Check(limit);
        if (blockedForSeconds > 0)
            return new Check(new OrderRefusal(OrderCodes.AttemptLimit, RetryAfterSeconds: blockedForSeconds));

        var account = await conditions.CheckAccountAsync(purchase.BuyerId, cancellationToken);
        if (account.Failure is { } accountFailure)
            return new Check(accountFailure.Status == AcceptTransactionStatus.BuyerNotFound
                // Suspended or closed after the entry looked.
                ? BuyerEntry.Suspended
                : new OrderRefusal(accountFailure.ErrorCode, accountFailure.Details));

        // ⚠ PARA — the address, its waiting time and its screening come from one read, and
        // that read is what the order stores.
        var payout = (await _sellers.ReadAddressesAsync(listing.SellerId, cancellationToken))
            .SingleOrDefault(a => a.Network == purchase.Network);
        if (payout is null || payout.IsSanctioned || SellerNetworks.IsWaiting(payout, terms))
            return Check.Refused(OrderCodes.ListingNotAvailable);

        if (string.IsNullOrWhiteSpace(account.Buyer!.SteamTradeUrl)) return Check.Refused(OrderCodes.TradeUrlMissing);
        // Read before the conditions ask for its waiting time: an address changed in between is refused.
        var refundAddress = await _db.Set<UserWalletAddress>().AsNoTracking()
            .Where(w => w.UserId == purchase.BuyerId && w.Network == purchase.Network && w.Type == WalletAddressType.REFUND)
            .Select(w => w.Address)
            .SingleOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(refundAddress))
            return new Check(new OrderRefusal(
                OrderCodes.RefundAddressMissing, new { network = purchase.Network.ToString() }));

        // The last ones: these may ask Steam.
        var result = await conditions.CheckAsync(
            account.Buyer,
            // The profile asked for the confirmation when the address was saved (T146).
            new BuyerConditionsRequest(
                purchase.Network, listing.Price, refundAddress, ConfirmLowercase: true, account.Buyer.SteamTradeUrl),
            cancellationToken);
        if (result.Failure is { } failure)
            return new Check(failure.Status switch
            {
                // Saved, but not the buyer's or no longer readable: a new one is needed all the same.
                AcceptTransactionStatus.InvalidTradeUrl => new OrderRefusal(OrderCodes.TradeUrlMissing),
                // Went down after the look at the sellable networks.
                AcceptTransactionStatus.NetworkUnavailable => new OrderRefusal(SellingCodes.NetworkNotSellable, new
                {
                    network = purchase.Network.ToString(),
                    sellableNetworks = sellable.Where(n => n != purchase.Network).Order().Select(n => n.ToString()).ToList(),
                }),
                _ => new OrderRefusal(failure.ErrorCode, failure.Details),
            });

        return new Check(null, new FixedTerms(
            quote, payout.Address, result.RefundAddress!, result.TradeUrl!.Normalized, result.CheckedAtUtc));
    }

    /// <summary>
    /// As it is now, not as the listing and the buyer were read a moment ago: the order that
    /// took the listing may have come in between (03 §13.5 step 6).
    /// </summary>
    private async Task<OrderRefusal> WhyNotOnSaleAsync(Purchase purchase, CancellationToken cancellationToken)
    {
        var status = await _db.Set<MarketplaceListing>()
            .Where(l => l.Id == purchase.ListingId)
            .Select(l => (MarketplaceListingStatus?)l.Status)
            .SingleOrDefaultAsync(cancellationToken);
        // Not "somebody else took it" to the one who did.
        var own = await _db.Set<MarketplaceOrder>()
            .Where(o => o.ListingId == purchase.ListingId && o.BuyerId == purchase.BuyerId
                && o.Status == MarketplaceOrderStatus.AWAITING_SELLER)
            .Select(o => new WaitingOrder(o.Id, o.SellerId, o.ListingId))
            .FirstOrDefaultAsync(cancellationToken);
        return own is not null ? BuyerStanding.PendingOrder(own)
            : new OrderRefusal(status == MarketplaceListingStatus.RESERVED
                ? OrderCodes.ListingTaken
                : OrderCodes.ListingNotAvailable);
    }

    private async Task<NextOfferDto?> FindNextOfferAsync(
        Purchase purchase, MarketplaceListing gone, CancellationToken cancellationToken)
    {
        // As it is now: the read may have hidden this seller, and seconds have passed.
        var terms = await _terms.GetAsync(cancellationToken);
        return await _buyers.ReadAsync(purchase.BuyerId, terms, cancellationToken) is { } buyer
            ? await _nextOffers.FindAsync(gone, buyer, purchase.Network, terms, cancellationToken)
            : null;
    }

    /// <summary>The order this request has already placed (05 §12.5 "Aynı isteğin tekrarı"). Nothing is checked again.</summary>
    /// <returns>Null when there is none.</returns>
    private Task<OrderAnswer<MarketOrderDto>?> RepeatAsync(Purchase purchase, CancellationToken cancellationToken) =>
        ReadAsync(ct => FindPlacedAsync(purchase, ct), cancellationToken);

    private async Task<OrderAnswer<MarketOrderDto>?> FindPlacedAsync(Purchase purchase, CancellationToken cancellationToken)
    {
        var placed = await _db.Set<MarketplaceOrder>().AsNoTracking()
            .Where(o => o.BuyerId == purchase.BuyerId && o.ClientRequestId == purchase.ClientRequestId)
            .Select(o => new { o.Id, o.ListingId, o.Network, o.Price, o.TotalAmount })
            .SingleOrDefaultAsync(cancellationToken);
        if (placed is null) return null;

        // ⚠ PARA — the same id for something else is not the same request: answering with the
        // old order would tell the buyer that the new terms, too, were accepted.
        return placed.ListingId == purchase.ListingId && placed.Network == purchase.Network
            && placed.Price == purchase.ExpectedPrice && placed.TotalAmount == purchase.ExpectedTotal
                ? OrderAnswer<MarketOrderDto>.Of(await _views.ForBuyerAsync(placed.Id, cancellationToken))
                : OrderAnswer<MarketOrderDto>.Refused(new OrderRefusal(OrderCodes.RequestIdReused));
    }

    /// <summary>
    /// Also a plain read waits for locks here, and is the first to be made the deadlock's
    /// victim (05 §12.5): the seller only has to change a price at that moment.
    /// </summary>
    private Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken) =>
        DeadlockRetry.RunAsync(read, cancellationToken, _db.ChangeTracker.Clear);

    private async Task<FoundListing?> FindAsync(Guid listingId, CancellationToken cancellationToken) =>
        await (
            from listing in _db.Set<MarketplaceListing>().AsNoTracking()
            join product in _db.Set<MarketplaceProduct>().AsNoTracking() on listing.ProductId equals product.Id
            where listing.Id == listingId
            select new FoundListing(listing, product)).SingleOrDefaultAsync(cancellationToken);

    private sealed record FoundListing(MarketplaceListing Listing, MarketplaceProduct Product);

    private sealed record FirstLook(FoundListing Found, PurchaseSteamCheck Steam, Check Check);

    /// <summary>A request that can be read.</summary>
    private sealed record Purchase(
        Guid BuyerId, Guid ClientRequestId, Guid ListingId, BlockchainNetwork Network,
        decimal ExpectedPrice, decimal ExpectedTotal)
    {
        public static Purchase? TryRead(Guid buyerId, PlaceOrderRequest? request)
        {
            if (request is not { ClientRequestId: { } requestId, ListingId: { } listingId } || requestId == Guid.Empty
                || !MarketPrice.TryParse(request.ExpectedPrice, out var price)
                || !MarketPrice.TryParse(request.ExpectedTotal, out var total))
                return null;
            // By name only: Enum.TryParse would also take a number.
            var networks = Enum.GetValues<BlockchainNetwork>().Where(n => n.ToString() == request.Network).ToList();
            return networks.Count == 0 ? null : new Purchase(buyerId, requestId, listingId, networks[0], price, total);
        }
    }

    /// <summary>What the order stores, as it was checked.</summary>
    private sealed record FixedTerms(
        OrderQuote Quote, string SellerPayoutAddress, string BuyerRefundAddress, string BuyerTradeUrl, DateTime At);

    private sealed record Check(OrderRefusal? Refusal, FixedTerms? Fixed = null)
    {
        public static Check Refused(string code) => new(new OrderRefusal(code));
    }

    /// <param name="Listing">What the refusal is about.</param>
    private sealed record Outcome(
        OrderRefusal? Refusal = null, Guid? OrderId = null, MarketplaceListing? Listing = null, bool AccountGone = false)
    {
        public static readonly Outcome Gone = new(AccountGone: true);

        public static Outcome Refused(string code, MarketplaceListing? listing = null) =>
            new(new OrderRefusal(code), Listing: listing);
    }
}
