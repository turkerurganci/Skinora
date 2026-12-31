using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Pricing;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>T190 (⚠ PARA) — putting items on sale (MK8) and opening closed listings again (MK12).</summary>
/// <remarks>
/// <para>
/// Something wrong with the seller stops the whole request; something wrong with an
/// item stops only its row (07 §13.5). Each item is written in a transaction of its own,
/// so a row that fails takes nothing back from the others.
/// </para>
/// <para>
/// Steam is read before any of those transactions. Under the account lock (05 §12.5)
/// everything that may have changed meanwhile is asked again.
/// </para>
/// </remarks>
public interface IListingPublisher
{
    Task<SellingAnswer<PublishResultDto>> PublishAsync(
        Guid sellerId, PublishRequest? request, CancellationToken cancellationToken);

    Task<SellingAnswer<ReopenResultDto>> ReopenAsync(
        Guid sellerId, ReopenRequest? request, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IListingPublisher"/>
public sealed class ListingPublisher : IListingPublisher
{
    public const int MaxItems = 100;

    /// <summary>
    /// After this many unexpected errors in a row the rest is not tried: with the
    /// database gone, a hundred items would each wait for their own timeout.
    /// </summary>
    private const int MaxFailuresInARow = 3;

    private readonly AppDbContext _db;
    private readonly SellerEntry _entry;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly ISellerConditions _conditions;
    private readonly SellerItems _items;
    private readonly IMarketplaceSteamReads _steam;
    private readonly IProductCatalog _catalog;
    private readonly IMarketplaceAccounts _accounts;
    private readonly ListingTransitions _listings;
    private readonly TimeProvider _clock;
    private readonly ILogger<ListingPublisher> _logger;

    public ListingPublisher(
        AppDbContext db,
        SellerEntry entry,
        IMarketplaceTermsProvider terms,
        ISellerConditions conditions,
        SellerItems items,
        IMarketplaceSteamReads steam,
        IProductCatalog catalog,
        IMarketplaceAccounts accounts,
        ListingTransitions listings,
        TimeProvider clock,
        ILogger<ListingPublisher> logger)
    {
        _db = db;
        _entry = entry;
        _terms = terms;
        _conditions = conditions;
        _items = items;
        _steam = steam;
        _catalog = catalog;
        _accounts = accounts;
        _listings = listings;
        _clock = clock;
        _logger = logger;
    }

    public async Task<SellingAnswer<PublishResultDto>> PublishAsync(
        Guid sellerId, PublishRequest? request, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken);
        if (entry.Ended<PublishResultDto>() is { } ended) return ended;
        var (terms, seller) = (entry.Terms, entry.Seller!);

        if (!TryRead(request, out var networks, out var wanted))
            return SellingAnswer<PublishResultDto>.Refused(TransactionErrorCodes.ValidationError);
        if (ClosedNetwork(networks, terms) is { } closed)
            return SellingAnswer<PublishResultDto>.Refused(closed);

        var open = await _items.OpenListingsAsync(sellerId, terms.Now, cancellationToken);
        var addresses = await _conditions.ReadAddressesAsync(sellerId, cancellationToken);
        var blocker = FindBlocker(
            seller, terms, isRepeat: wanted.Any(w => open.ContainsKey(w.AssetId)),
            SellerNetworks.Blockers(terms, addresses, networks, allNeedAddress: true));
        blocker ??= await _conditions.CheckTradeAsync(seller, cancellationToken);
        if (blocker is not null) return SellingAnswer<PublishResultDto>.Refused(blocker);

        var read = await _steam.ReadForSellingAsync(sellerId, fresh: false, cancellationToken);
        if (InventoryAnswers.Refusal<PublishResultDto>(read) is { } unread) return unread;

        // Seconds may have passed.
        terms = await _terms.GetAsync(cancellationToken);
        if (!terms.IsOpen) return SellingAnswer<PublishResultDto>.Refused(SellingCodes.Closed);
        closed = ClosedNetwork(networks, terms);
        if (closed is not null) return SellingAnswer<PublishResultDto>.Refused(closed);

        var inventory = read.Value.Items.DistinctBy(i => i.AssetId).ToDictionary(i => i.AssetId, StringComparer.Ordinal);
        open = await _items.OpenListingsAsync(sellerId, terms.Now, cancellationToken);
        var inSale = await _items.InSaleAsync(sellerId, cancellationToken);
        var repeated = wanted.GroupBy(w => w.AssetId, StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

        var rows = new Placement?[wanted.Count];
        var candidates = new Candidate?[wanted.Count];
        for (var i = 0; i < wanted.Count; i++)
        {
            var (assetId, price) = wanted[i];
            var snapshot = inventory.GetValueOrDefault(assetId);
            // Which of the two prices would be meant? Neither is guessed.
            if (repeated.Contains(assetId))
                rows[i] = Placement.Refused(SellingCodes.DuplicateItem);
            // Not in a list that may be short, but on sale: that is what the seller must hear.
            else if (snapshot is null && (read.Value.IsComplete || !open.ContainsKey(assetId)))
                rows[i] = NotSeen(read.Value);
            else if (open.TryGetValue(assetId, out var listingId))
                rows[i] = Placement.AlreadyListed(listingId);
            else
                (rows[i], candidates[i]) = Consider(
                    SellableItem.Of(snapshot!), price, networks, listingId: null, inSale, terms);
        }

        var refused = await PlaceAllAsync(sellerId, rows, candidates, addresses, terms, cancellationToken);
        if (refused is not null) return refused.To<PublishResultDto>();
        return SellingAnswer<PublishResultDto>.Of(new PublishResultDto(rows.Select((row, i) => new PublishRowDto(
            wanted[i].AssetId, row!.Outcome, row.ListingId, row.HiddenReasons, row.ReviewReasons, row.Reason)).ToList()));
    }

    public async Task<SellingAnswer<ReopenResultDto>> ReopenAsync(
        Guid sellerId, ReopenRequest? request, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken);
        if (entry.Ended<ReopenResultDto>() is { } ended) return ended;
        var (terms, seller) = (entry.Terms, entry.Seller!);

        if (request?.ListingIds is not { Count: > 0 and <= MaxItems } ids)
            return SellingAnswer<ReopenResultDto>.Refused(TransactionErrorCodes.ValidationError);

        // Another seller's listing gets the same answer as one that does not exist.
        var wanted = await _db.Set<MarketplaceListing>().AsNoTracking()
            .Include(l => l.Networks)
            .Where(l => l.SellerId == sellerId && ids.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, cancellationToken);
        var open = await _items.OpenListingsAsync(sellerId, terms.Now, cancellationToken);
        var addresses = await _conditions.ReadAddressesAsync(sellerId, cancellationToken);
        var blocker = FindBlocker(
            seller, terms, isRepeat: wanted.Values.Any(l => open.ContainsKey(l.ItemAssetId)),
            SellerNetworks.Blockers(
                terms, addresses, terms.Networks.Select(n => n.Network).ToList(), allNeedAddress: false));
        if (blocker is not null) return SellingAnswer<ReopenResultDto>.Refused(blocker);

        var rows = new Placement?[ids.Count];
        for (var i = 0; i < ids.Count; i++)
        {
            var id = ids[i];
            if (ids.Count(other => other == id) > 1)
                rows[i] = Placement.Refused(SellingCodes.DuplicateItem);
            else if (!wanted.TryGetValue(id, out var listing))
                rows[i] = Placement.Refused(SellingCodes.NotFound);
            else if (open.TryGetValue(listing.ItemAssetId, out var openId))
                rows[i] = Placement.AlreadyListed(openId);
            else if (listing.CloseReason is { } reason && ListingTransitions.NotReopenable.Contains(reason))
                rows[i] = Placement.Refused(SellingCodes.NotReopenable);
        }

        var candidates = new Candidate?[ids.Count];
        if (rows.Any(r => r is null))
        {
            // Only now is there something to ask Steam for.
            blocker = await _conditions.CheckTradeAsync(seller, cancellationToken);
            if (blocker is not null) return SellingAnswer<ReopenResultDto>.Refused(blocker);
            var read = await _steam.ReadForSellingAsync(sellerId, fresh: false, cancellationToken);
            if (InventoryAnswers.Refusal<ReopenResultDto>(read) is { } unread) return unread;

            terms = await _terms.GetAsync(cancellationToken);
            if (!terms.IsOpen) return SellingAnswer<ReopenResultDto>.Refused(SellingCodes.Closed);

            var inventory = read.Value.Items.DistinctBy(i => i.AssetId).ToDictionary(i => i.AssetId, StringComparer.Ordinal);
            var inSale = await _items.InSaleAsync(sellerId, cancellationToken);
            for (var i = 0; i < ids.Count; i++)
            {
                if (rows[i] is not null) continue;
                var listing = wanted[ids[i]];
                if (!inventory.TryGetValue(listing.ItemAssetId, out var snapshot))
                    rows[i] = NotSeen(read.Value);
                else
                    (rows[i], candidates[i]) = Consider(
                        SellableItem.Of(snapshot), listing.Price, listing.Networks.Select(n => n.Network).ToList(),
                        listing.Id, inSale, terms);
            }
        }

        var refused = await PlaceAllAsync(sellerId, rows, candidates, addresses, terms, cancellationToken);
        if (refused is not null) return refused.To<ReopenResultDto>();
        return SellingAnswer<ReopenResultDto>.Of(new ReopenResultDto(rows.Select((row, i) => new ReopenRowDto(
            ids[i], row!.Outcome, row.HiddenReasons, row.ReviewReasons, row.Reason)).ToList()));
    }

    // ---------------- the request ----------------

    private static bool TryRead(
        PublishRequest? request, out IReadOnlyList<BlockchainNetwork> networks,
        out IReadOnlyList<(string AssetId, decimal Price)> items)
    {
        var readNetworks = new List<BlockchainNetwork>();
        var readItems = new List<(string, decimal)>();
        (networks, items) = (readNetworks, readItems);
        if (request?.Networks is not { Count: > 0 } || request.Items is not { Count: > 0 and <= MaxItems })
            return false;

        foreach (var name in request.Networks)
        {
            // By name only: Enum.TryParse would also take a number.
            var known = Enum.GetValues<BlockchainNetwork>().Where(n => n.ToString() == name).ToList();
            if (known.Count == 0 || readNetworks.Contains(known[0])) return false;
            readNetworks.Add(known[0]);
        }
        foreach (var item in request.Items)
        {
            if (item?.AssetId is not { Length: > 0 and <= 20 } assetId || !assetId.All(char.IsAsciiDigit)
                || !MarketPrice.TryParse(item.Price, out var price))
                return false;
            readItems.Add((assetId, price));
        }
        return true;
    }

    private static SellerBlocker? ClosedNetwork(IReadOnlyList<BlockchainNetwork> networks, MarketplaceTerms terms) =>
        networks.Where(n => terms.Networks.All(open => open.Network != n))
            .Select(n => new SellerBlocker(SellingCodes.NetworkNotSellable, new { network = n.ToString() }))
            .FirstOrDefault();

    /// <param name="isRepeat">
    /// One of the items is on sale already. A request sent again after a lost answer must
    /// hear that, also when it is the one that used up the limit.
    /// </param>
    private static SellerBlocker? FindBlocker(
        SellerState seller, MarketplaceTerms terms, bool isRepeat, IEnumerable<SellerBlocker> networkBlockers) =>
        seller.AccountBlockers(terms).FirstOrDefault()
        ?? (isRepeat || seller.HasRoom(terms) ? null : seller.LimitBlocker(terms))
        ?? networkBlockers.FirstOrDefault();

    /// <summary>The item is not in the list: gone, or unknown when the list may be short (05 §12.9).</summary>
    private static Placement NotSeen(SellerInventory inventory) => Placement.Refused(
        inventory.IsComplete ? TransactionErrorCodes.ItemNotInInventory : TransactionErrorCodes.SteamUnavailable);

    /// <summary>What can be said about one item without the lock.</summary>
    private static (Placement? Refused, Candidate? Candidate) Consider(
        SellableItem item, decimal price, IReadOnlyCollection<BlockchainNetwork> networks, Guid? listingId,
        IReadOnlySet<string> inSale, MarketplaceTerms terms)
    {
        // Only a listing opened again can accept no network that is still open here. It
        // goes back hidden, and appears when the network opens.
        var minimums = terms.Networks.Where(n => networks.Contains(n.Network)).Select(n => n.MinPrice).ToList();
        var reason =
            inSale.Contains(item.Source.AssetId) ? SellingCodes.InPrivateSale
            : item.Problem == ItemProblem.TradeLocked ? TransactionErrorCodes.ItemNotTradeable
            : item.Problem == ItemProblem.NotTraceable ? TransactionErrorCodes.ItemNotTraceable
            : price < terms.MinPrice || price > terms.MaxPrice ? TransactionErrorCodes.PriceOutOfRange
            : minimums.Count > 0 && minimums.All(minimum => price < minimum) ? TransactionErrorCodes.NetworkMinAmountNotMet
            : null;
        return reason is null
            ? (null, new Candidate(item, item.Listed!, price, networks, listingId))
            : (Placement.Refused(reason), null);
    }

    // ---------------- writing ----------------

    /// <summary>Fills the empty rows, one transaction each.</summary>
    /// <returns>Null when the rows are the answer. A refusal when nothing went on sale and the seller, not an item, is why.</returns>
    private async Task<Stop?> PlaceAllAsync(
        Guid sellerId, Placement?[] rows, Candidate?[] candidates, IReadOnlyList<PayoutAddress> addresses,
        MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        if (candidates.All(c => c is null)) return null;
        // Before the first lock: products come before listings in the lock order.
        var products = await _catalog.EnsureAsync(
            candidates.OfType<Candidate>().Select(c => c.Item).ToList(), cancellationToken);

        Stop? stop = null;
        var placed = false;
        var failures = 0;
        for (var i = 0; i < rows.Length; i++)
        {
            if (candidates[i] is not { } candidate) continue;
            if (stop is null)
            {
                try
                {
                    (rows[i], stop) = await DeadlockRetry.RunAsync(
                        ct => PlaceAsync(sellerId, candidate, products[candidate.Item.Name], addresses, terms, ct),
                        cancellationToken);
                    failures = 0;
                    placed |= rows[i]?.Reason is null && stop is null;
                }
                catch (Exception ex) when (DeadlockRetry.IsDeadlockVictim(ex))
                {
                    stop = new Stop(new SellerBlocker(SellingCodes.Busy), SellerEntry.BusyRetrySeconds);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Only the type: SQL Server repeats the item's number in its messages.
                    _logger.LogError(
                        "An item could not be put on sale for user {UserId}: {ErrorType}.", sellerId, ex.GetType().Name);
                    rows[i] = Placement.Refused(SellingCodes.UnexpectedError);
                    if (++failures == MaxFailuresInARow)
                    {
                        // Not a refusal of the seller: every row says so itself.
                        for (var rest = i + 1; rest < rows.Length; rest++)
                            rows[rest] ??= Placement.Refused(SellingCodes.UnexpectedError);
                        return null;
                    }
                }
            }
            if (stop is null) continue;
            if (stop.Reason is null || !placed) return stop;
            rows[i] = Placement.Refused(stop.Reason.Code);
        }
        return null;
    }

    private async Task<(Placement? Row, Stop? Stop)> PlaceAsync(
        Guid sellerId, Candidate candidate, MarketplaceProduct product, IReadOnlyList<PayoutAddress> addresses,
        MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        // What a failed item, or a failed attempt, left in memory is not this one's.
        _db.ChangeTracker.Clear();
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        await _accounts.LockAsync([sellerId], cancellationToken);

        var item = candidate.Listed;
        var now = _clock.GetUtcNow().UtcDateTime;
        if (await _conditions.ReadAsync(sellerId, terms, cancellationToken) is not { } seller)
            return (null, Stop.AccountGone);
        if (!await _terms.IsOpenAsync(cancellationToken))
            return (null, new Stop(new SellerBlocker(SellingCodes.Closed)));
        if (seller.AccountBlockers(terms).FirstOrDefault() is { } blocker)
            return (null, new Stop(blocker));

        // The job that ends listings by time may be late; the row would hold the item.
        var expired = await _db.Set<MarketplaceListing>()
            .Where(l => l.SellerId == sellerId && l.ItemAssetId == item.AssetId
                && l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt <= now)
            .Select(l => (Guid?)l.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (expired is { } expiredId)
            await _listings.ExpireAsync(expiredId, now, cancellationToken);

        if ((await _items.OpenListingsAsync(sellerId, now, cancellationToken)).TryGetValue(item.AssetId, out var openId))
            return (Placement.AlreadyListed(openId), null);
        if ((await _items.InSaleAsync(sellerId, cancellationToken)).Contains(item.AssetId))
            return (Placement.Refused(SellingCodes.InPrivateSale), null);
        if (!seller.HasRoom(terms))
            return (Placement.Refused(SellingCodes.ListingLimitReached), null);

        MarketplaceListing? closed = null;
        if (candidate.ListingId is { } listingId)
        {
            closed = await _db.Set<MarketplaceListing>().AsNoTracking()
                .SingleOrDefaultAsync(l => l.Id == listingId && l.SellerId == sellerId, cancellationToken);
            if (closed is null) return (Placement.Refused(SellingCodes.NotFound), null);
        }

        var (review, checkedPrice) = await CheckAsync(seller, candidate, closed, product, terms, now, cancellationToken);
        var expiresAt = now.AddDays(terms.ListingLifetimeDays);
        var id = closed?.Id ?? Guid.NewGuid();
        if (closed is null)
        {
            await _listings.PublishAsync(
                new MarketplaceListing
                {
                    Id = id,
                    SellerId = sellerId,
                    ProductId = product.Id,
                    Price = candidate.Price,
                    PriceCheckedPrice = checkedPrice,
                    ItemAssetId = item.AssetId,
                    ItemClassId = item.ClassId,
                    ItemInstanceId = item.InstanceId,
                    ItemCertificate = item.Certificate,
                    ItemTraceKey = item.TraceKey,
                    WearValue = item.Wear,
                    PaintSeed = item.PaintSeed,
                    Networks = candidate.Networks
                        .Select(n => new MarketplaceListingNetwork { ListingId = id, Network = n }).ToList(),
                },
                review, expiresAt, now, cancellationToken);
        }
        else if (!await _listings.ReopenAsync(
            sellerId, id, item, checkedPrice, review, expiresAt, now, cancellationToken))
        {
            return (Placement.Refused(SellingCodes.NotReopenable), null);
        }
        await transaction.CommitAsync(cancellationToken);

        return (review is not null
            ? Placement.InReview(id, ListingReviewRules.ForSeller(review.Reasons))
            : Placement.Published(id, HiddenReasons.Of(seller, addresses, candidate.Price, candidate.Networks, terms)), null);
    }

    /// <summary>⚠ PARA — whether an admin must look first (02 §24.2, §24.8).</summary>
    /// <returns>The review with all of its reasons, or the price that passed the Steam check; null when it could not be made yet.</returns>
    private async Task<(ListingReviewRequest? Review, decimal? CheckedPrice)> CheckAsync(
        SellerState seller, Candidate candidate, MarketplaceListing? closed, MarketplaceProduct product,
        MarketplaceTerms terms, DateTime now, CancellationToken cancellationToken)
    {
        var price = candidate.Price;
        var steamPrice = SteamPriceRules.UsablePrice(product, now);
        var approved = closed?.ApprovedReasons ?? 0;

        var removedAt = await _db.Set<MarketplaceListing>()
            .Where(l => l.SellerId == seller.User.Id
                && l.CloseReason == MarketplaceListingCloseReason.ADMIN_REMOVED
                && l.ItemTraceKey == candidate.Listed.TraceKey)
            .MaxAsync(l => l.ClosedAt, cancellationToken);
        // An approval covers the removals before it, not one made since.
        if (closed?.PublishedAt is not { } publishedAt || removedAt > publishedAt)
            approved &= ~MarketplaceReviewReason.PREVIOUSLY_REMOVED;

        var reasons = ListingReviewRules.WithoutApproved(
            ListingReviewRules.PriceReasons(price, steamPrice, terms)
            | ListingReviewRules.DormantReason(price, seller.User.CompletedTransactionCount, seller.User.CreatedAt, terms)
            | (removedAt is null ? 0 : MarketplaceReviewReason.PREVIOUSLY_REMOVED),
            price, approved, closed?.ApprovedPriceCeiling);

        const MarketplaceReviewReason aboutPrice = MarketplaceReviewReason.PRICE_ABOVE | MarketplaceReviewReason.PRICE_BELOW;
        return (
            reasons == 0 ? null : new ListingReviewRequest(reasons, price, steamPrice, candidate.Item.Name),
            steamPrice is not null && (reasons & aboutPrice) == 0 ? price : null);
    }

    /// <param name="ListingId">The closed listing to open again; null for a new one.</param>
    private sealed record Candidate(
        SellableItem Item, ListedItem Listed, decimal Price, IReadOnlyCollection<BlockchainNetwork> Networks, Guid? ListingId);

    /// <summary>One row of the answer.</summary>
    private sealed record Placement(
        string Outcome, Guid? ListingId, IReadOnlyList<string> HiddenReasons, IReadOnlyList<string> ReviewReasons, string? Reason)
    {
        public static Placement Published(Guid listingId, IReadOnlyList<string> hidden) =>
            new(hidden.Count == 0 ? "PUBLISHED" : "PUBLISHED_HIDDEN", listingId, hidden, [], null);

        public static Placement InReview(Guid listingId, IReadOnlyList<string> reasons) =>
            new("IN_REVIEW", listingId, [], reasons, null);

        public static Placement Refused(string reason) => new("NOT_PUBLISHED", null, [], [], reason);

        public static Placement AlreadyListed(Guid listingId) =>
            new("NOT_PUBLISHED", listingId, [], [], TransactionErrorCodes.ItemAlreadyListed);
    }

    /// <summary>Why no further item is tried.</summary>
    /// <param name="Reason">Null when the account itself is gone.</param>
    private sealed record Stop(SellerBlocker? Reason, int RetryAfterSeconds = 0)
    {
        public static readonly Stop AccountGone = new((SellerBlocker?)null);

        public SellingAnswer<T> To<T>() where T : class =>
            Reason is null ? SellingAnswer<T>.Gone : SellingAnswer<T>.Refused(Reason, RetryAfterSeconds);
    }
}
