using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Pricing;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T190 — what a seller may look at while pricing (07 MK7): the cheapest offer of
/// anybody else, and Steam's price.
/// </summary>
/// <remarks>
/// ⚠ GÜVENLİK — only for the seller's own items and listings; anything else has no row,
/// and the answer does not say why. Never waits for Steam.
/// </remarks>
public interface IPriceHintService
{
    Task<SellingAnswer<PriceHintsDto>> GetAsync(
        Guid sellerId, PriceHintsRequest? request, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IPriceHintService"/>
public sealed class PriceHintService : IPriceHintService
{
    /// <summary>A price that has just been asked for may still be on its way.</summary>
    private static readonly TimeSpan BeingRead = TimeSpan.FromSeconds(20);

    private readonly AppDbContext _db;
    private readonly SellerEntry _entry;
    private readonly IListingPublication _publication;
    private readonly IMarketplaceReadMemory _memory;
    private readonly IProductCatalog _catalog;
    private readonly PriceRequestShare _share;
    private readonly ISteamPriceRequests _prices;

    public PriceHintService(
        AppDbContext db,
        SellerEntry entry,
        IListingPublication publication,
        IMarketplaceReadMemory memory,
        IProductCatalog catalog,
        PriceRequestShare share,
        ISteamPriceRequests prices)
    {
        _db = db;
        _entry = entry;
        _publication = publication;
        _memory = memory;
        _catalog = catalog;
        _share = share;
        _prices = prices;
    }

    public Task<SellingAnswer<PriceHintsDto>> GetAsync(
        Guid sellerId, PriceHintsRequest? request, CancellationToken cancellationToken) =>
        SellerEntry.OrBusyAsync(() => GetCoreAsync(sellerId, request, cancellationToken));

    private async Task<SellingAnswer<PriceHintsDto>> GetCoreAsync(
        Guid sellerId, PriceHintsRequest? request, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken);
        if (entry.Ended<PriceHintsDto>() is { } ended) return ended;
        var terms = entry.Terms;

        List<Asked> asked;
        switch (request)
        {
            case { AssetIds: { Count: > 0 and <= ListingPublisher.MaxItems } assetIds, ListingIds: null }:
                asked = await FindItemsAsync(sellerId, assetIds, cancellationToken);
                break;
            case { ListingIds: { Count: > 0 and <= ListingPublisher.MaxItems } listingIds, AssetIds: null }:
                asked = await DeadlockRetry.RunAsync(
                    ct => FindListingsAsync(sellerId, listingIds, ct), cancellationToken);
                break;
            default:
                return SellingAnswer<PriceHintsDto>.Refused(TransactionErrorCodes.ValidationError);
        }

        var names = asked.Select(a => a.MarketHashName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var products = await DeadlockRetry.RunAsync(ct => _db.Set<MarketplaceProduct>().AsNoTracking()
            .Where(p => names.Contains(p.MarketHashName))
            .ToDictionaryAsync(p => p.MarketHashName, StringComparer.OrdinalIgnoreCase, ct), cancellationToken);
        if (terms.ReadsSteamPrices)
            await AskForPricesAsync(sellerId, asked, products, terms.Now, cancellationToken);

        var productIds = products.Values.Select(p => p.Id).ToList();
        var cheapest = await DeadlockRetry.RunAsync(
            ct => _publication.CheapestByOthersAsync(terms, sellerId, productIds, ct), cancellationToken);

        return SellingAnswer<PriceHintsDto>.Of(new PriceHintsDto(asked.Select(a =>
        {
            var product = products.GetValueOrDefault(a.MarketHashName);
            var steamPrice = product is null ? null : SteamPriceRules.UsablePrice(product, terms.Now);
            return new PriceHintDto(
                a.AssetId, a.ListingId,
                product is not null && cheapest.TryGetValue(product.Id, out var price) ? MarketPrice.Format(price) : null,
                steamPrice is { } steam ? MarketPrice.Format(steam) : null,
                steamPrice is not null ? "READY"
                : terms.ReadsSteamPrices && (product is null ? a.Item is not null : IsExpected(product, terms.Now)) ? "PENDING"
                : "UNAVAILABLE");
        }).ToList()));
    }

    private async Task<List<Asked>> FindItemsAsync(
        Guid sellerId, IReadOnlyList<string?> assetIds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stored = await _memory.GetInventoryAsync(sellerId);
        if (stored is null) return [];
        var inventory = stored.Items.DistinctBy(i => i.AssetId).ToDictionary(i => i.AssetId, StringComparer.Ordinal);
        return assetIds.OfType<string>().Distinct(StringComparer.Ordinal)
            .Where(inventory.ContainsKey)
            .Select(id =>
            {
                var item = SellableItem.Of(inventory[id]);
                return new Asked(id, null, item.Name, item.Problem == ItemProblem.None ? item : null);
            }).ToList();
    }

    private async Task<List<Asked>> FindListingsAsync(
        Guid sellerId, IReadOnlyList<Guid> listingIds, CancellationToken cancellationToken)
    {
        var own = await (
            from listing in _db.Set<MarketplaceListing>().AsNoTracking()
            join product in _db.Set<MarketplaceProduct>() on listing.ProductId equals product.Id
            where listing.SellerId == sellerId && listingIds.Contains(listing.Id)
            select new { listing.Id, product.MarketHashName })
            .ToDictionaryAsync(l => l.Id, l => l.MarketHashName, cancellationToken);
        return listingIds.Distinct().Where(own.ContainsKey).Select(id => new Asked(null, id, own[id], null)).ToList();
    }

    /// <summary>
    /// Puts the prices that are missing or old in front, in the order they were asked for
    /// and within the seller's share. A product nobody has offered yet gets its row here:
    /// without one its price cannot be asked for.
    /// </summary>
    private async Task AskForPricesAsync(
        Guid sellerId, List<Asked> asked, Dictionary<string, MarketplaceProduct> products, DateTime now,
        CancellationToken cancellationToken)
    {
        var wanted = asked
            .Where(a => products.TryGetValue(a.MarketHashName, out var product)
                ? (product.SteamPriceFetchedAt is not { } fetchedAt || now - fetchedAt > SteamPriceRules.RefreshAfter)
                    && IsExpected(product, now)
                : a.Item is not null)
            .DistinctBy(a => a.MarketHashName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var allowed = _share.Take(sellerId, wanted.Select(a => a.MarketHashName).ToList());
        wanted.RemoveAll(a => !allowed.Contains(a.MarketHashName));
        if (wanted.Count == 0) return;

        var missing = wanted.Where(a => !products.ContainsKey(a.MarketHashName)).Select(a => a.Item!).ToList();
        if (missing.Count > 0)
        {
            var opened = await DeadlockRetry.RunAsync(ct => _catalog.EnsureAsync(missing, ct), cancellationToken);
            foreach (var (name, product) in opened)
                products[name] = product;
        }
        _prices.Request(wanted.Select(a => products[a.MarketHashName].Id).ToList());
    }

    /// <summary>False when Steam was asked in the last hour and had no price: nobody asks again before it is over.</summary>
    private static bool IsExpected(MarketplaceProduct product, DateTime now) =>
        product.SteamPriceAttemptedAt is not { } attemptedAt
        || now - attemptedAt < BeingRead
        || now - attemptedAt >= SteamPriceRules.RetryViewedAfter;

    /// <param name="Item">Set for an inventory item that can be sold.</param>
    private sealed record Asked(string? AssetId, Guid? ListingId, string MarketHashName, SellableItem? Item);
}
