using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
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

    private readonly AppDbContext _db;
    private readonly SellerEntry _entry;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly ISellerConditions _conditions;
    private readonly SellerItems _items;
    private readonly IMarketplaceSteamReads _steam;
    private readonly IProductCatalog _catalog;
    private readonly IMarketplaceAccounts _accounts;
    private readonly ListingTransitions _listings;
    private readonly ListingReviewCheck _reviews;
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
        ListingReviewCheck reviews,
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
        _reviews = reviews;
        _clock = clock;
        _logger = logger;
    }

    public Task<SellingAnswer<PublishResultDto>> PublishAsync(
        Guid sellerId, PublishRequest? request, CancellationToken cancellationToken) =>
        SellerEntry.OrBusyAsync(() => PublishCoreAsync(sellerId, request, cancellationToken));

    private async Task<SellingAnswer<PublishResultDto>> PublishCoreAsync(
        Guid sellerId, PublishRequest? request, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken);
        if (entry.Ended<PublishResultDto>() is { } ended) return ended;
        var (terms, seller) = (entry.Terms, entry.Seller!);

        if (!TryRead(request, out var networks, out var wanted))
            return SellingAnswer<PublishResultDto>.Refused(TransactionErrorCodes.ValidationError);
        if (ClosedNetwork(networks, terms) is { } closed)
            return SellingAnswer<PublishResultDto>.Refused(closed);

        var now = terms.Now;
        var (open, addresses) = await DeadlockRetry.RunAsync(async ct => (
            await _items.OpenListingsAsync(sellerId, now, ct),
            await _conditions.ReadAddressesAsync(sellerId, ct)), cancellationToken);
        var blocker = FindBlocker(
            seller, terms, isRepeat: wanted.Any(w => open.ContainsKey(w.AssetId)),
            SellerNetworks.Blockers(terms, addresses, networks, allNeedAddress: true));
        blocker ??= await _conditions.CheckTradeAsync(seller, cancellationToken);
        if (blocker is not null) return SellingAnswer<PublishResultDto>.Refused(blocker);

        var read = await _steam.ReadForSellingAsync(sellerId, fresh: false, cancellationToken);
        if (InventoryAnswers.Refusal<PublishResultDto>(read) is { } unread) return unread;

        // Seconds may have passed.
        terms = await DeadlockRetry.RunAsync(_terms.GetAsync, cancellationToken);
        if (!terms.IsOpen) return SellingAnswer<PublishResultDto>.Refused(SellingCodes.Closed);
        closed = ClosedNetwork(networks, terms);
        if (closed is not null) return SellingAnswer<PublishResultDto>.Refused(closed);

        var inventory = read.Value.Items.DistinctBy(i => i.AssetId).ToDictionary(i => i.AssetId, StringComparer.Ordinal);
        now = terms.Now;
        (open, var inSale) = await DeadlockRetry.RunAsync(async ct => (
            await _items.OpenListingsAsync(sellerId, now, ct),
            await _items.InSaleAsync(sellerId, ct)), cancellationToken);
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

    public Task<SellingAnswer<ReopenResultDto>> ReopenAsync(
        Guid sellerId, ReopenRequest? request, CancellationToken cancellationToken) =>
        SellerEntry.OrBusyAsync(() => ReopenCoreAsync(sellerId, request, cancellationToken));

    private async Task<SellingAnswer<ReopenResultDto>> ReopenCoreAsync(
        Guid sellerId, ReopenRequest? request, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken);
        if (entry.Ended<ReopenResultDto>() is { } ended) return ended;
        var (terms, seller) = (entry.Terms, entry.Seller!);

        if (request?.ListingIds is not { Count: > 0 and <= MaxItems } ids)
            return SellingAnswer<ReopenResultDto>.Refused(TransactionErrorCodes.ValidationError);

        // Another seller's listing gets the same answer as one that does not exist.
        var now = terms.Now;
        var (wanted, open, addresses) = await DeadlockRetry.RunAsync(async ct => (
            await _db.Set<MarketplaceListing>().AsNoTracking()
                .Include(l => l.Networks)
                .Where(l => l.SellerId == sellerId && ids.Contains(l.Id))
                .ToDictionaryAsync(l => l.Id, ct),
            await _items.OpenListingsAsync(sellerId, now, ct),
            await _conditions.ReadAddressesAsync(sellerId, ct)), cancellationToken);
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

            terms = await DeadlockRetry.RunAsync(_terms.GetAsync, cancellationToken);
            if (!terms.IsOpen) return SellingAnswer<ReopenResultDto>.Refused(SellingCodes.Closed);

            var inventory = read.Value.Items.DistinctBy(i => i.AssetId).ToDictionary(i => i.AssetId, StringComparer.Ordinal);
            var inSale = await DeadlockRetry.RunAsync(ct => _items.InSaleAsync(sellerId, ct), cancellationToken);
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
        var reason =
            inSale.Contains(item.Source.AssetId) ? SellingCodes.InPrivateSale
            : item.Problem == ItemProblem.TradeLocked ? TransactionErrorCodes.ItemNotTradeable
            : item.Problem == ItemProblem.NotTraceable ? TransactionErrorCodes.ItemNotTraceable
            : ListingReviewCheck.PriceProblem(price, networks, terms);
        return reason is null
            ? (null, new Candidate(item, item.Listed!, price, networks, listingId))
            : (Placement.Refused(reason), null);
    }

    // ---------------- writing ----------------

    /// <summary>Fills the empty rows, one transaction each.</summary>
    /// <returns>Null when the rows are the answer. A refusal when nothing went on sale and the seller, not an item, is why.</returns>
    private async Task<SellerRowWriter.Stop?> PlaceAllAsync(
        Guid sellerId, Placement?[] rows, Candidate?[] candidates, IReadOnlyList<PayoutAddress> addresses,
        MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        if (candidates.All(c => c is null)) return null;
        // Before the first lock: products come before listings in the lock order.
        var items = candidates.OfType<Candidate>().Select(c => c.Item).ToList();
        var products = await DeadlockRetry.RunAsync(ct => _catalog.EnsureAsync(items, ct), cancellationToken);
        return await SellerRowWriter.WriteAsync(
            rows,
            (i, ct) => PlaceAsync(sellerId, candidates[i]!, products[candidates[i]!.Item.Name], addresses, terms, ct),
            (_, code) => Placement.Refused(code), row => row.Reason is null,
            _logger, sellerId, cancellationToken);
    }

    private async Task<(Placement? Row, SellerRowWriter.Stop? Stop)> PlaceAsync(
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
            return (null, SellerRowWriter.Stop.AccountGone);
        if (!await _terms.IsOpenAsync(cancellationToken))
            return (null, new SellerRowWriter.Stop(new SellerBlocker(SellingCodes.Closed)));
        if (seller.AccountBlockers(terms).FirstOrDefault() is { } blocker)
            return (null, new SellerRowWriter.Stop(blocker));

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

        var (review, checkedPrice) = await _reviews.ForPublishingAsync(
            seller, item.TraceKey, candidate.Item.Name, candidate.Price, closed, product, terms, now, cancellationToken);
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
}
