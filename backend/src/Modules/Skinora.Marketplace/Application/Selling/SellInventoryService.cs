using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>T190 — the seller's own inventory, seen as things to sell (07 MK6, 04 §7.12).</summary>
public interface ISellInventoryService
{
    /// <param name="refresh">Reads Steam even when a read of the last 5 minutes is stored.</param>
    Task<SellingAnswer<SellInventoryDto>> GetAsync(Guid sellerId, bool refresh, CancellationToken cancellationToken);
}

/// <inheritdoc cref="ISellInventoryService"/>
public sealed class SellInventoryService : ISellInventoryService
{
    private readonly AppDbContext _db;
    private readonly SellerEntry _entry;
    private readonly ISellerConditions _conditions;
    private readonly SellerItems _items;
    private readonly IMarketplaceSteamReads _steam;

    public SellInventoryService(
        AppDbContext db, SellerEntry entry, ISellerConditions conditions, SellerItems items, IMarketplaceSteamReads steam)
    {
        _db = db;
        _entry = entry;
        _conditions = conditions;
        _items = items;
        _steam = steam;
    }

    public Task<SellingAnswer<SellInventoryDto>> GetAsync(
        Guid sellerId, bool refresh, CancellationToken cancellationToken) =>
        SellerEntry.OrBusyAsync(() => GetCoreAsync(sellerId, refresh, cancellationToken));

    private async Task<SellingAnswer<SellInventoryDto>> GetCoreAsync(
        Guid sellerId, bool refresh, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken);
        if (entry.Ended<SellInventoryDto>() is { } ended) return ended;

        var read = await _steam.ReadForSellingAsync(sellerId, refresh, cancellationToken);
        if (InventoryAnswers.Refusal<SellInventoryDto>(read) is { } unread) return unread;
        var trade = await _conditions.CheckTradeAsync(entry.Seller!, cancellationToken);
        return await DeadlockRetry.RunAsync(
            ct => DescribeAsync(sellerId, read.Value, trade, entry.Terms, ct), cancellationToken);
    }

    /// <summary>The page, once Steam has been asked. Only reads.</summary>
    private async Task<SellingAnswer<SellInventoryDto>> DescribeAsync(
        Guid sellerId, SellerInventory inventory, SellerBlocker? trade, MarketplaceTerms terms,
        CancellationToken cancellationToken)
    {
        // Read again: the inventory read may have closed listings whose item is gone.
        if (await _conditions.ReadAsync(sellerId, terms, cancellationToken) is not { } current)
            return SellingAnswer<SellInventoryDto>.Gone;
        var addresses = await _conditions.ReadAddressesAsync(sellerId, cancellationToken);
        var open = await _items.OpenListingsAsync(sellerId, terms.Now, cancellationToken);
        var inSale = await _items.InSaleAsync(sellerId, cancellationToken);
        var names = inventory.Items.Select(i => i.MarketHashName).Distinct().ToList();
        var slugs = await _db.Set<MarketplaceProduct>().AsNoTracking()
            .Where(p => names.Contains(p.MarketHashName))
            .ToDictionaryAsync(p => p.MarketHashName, p => p.Slug, StringComparer.OrdinalIgnoreCase, cancellationToken);

        // All of them: the page shows the seller everything there is to put right.
        var blockers = current.AccountBlockers(terms).ToList();
        if (!current.HasRoom(terms)) blockers.Add(current.LimitBlocker(terms));
        blockers.AddRange(SellerNetworks.Blockers(
            terms, addresses, terms.Networks.Select(n => n.Network).ToList(), allNeedAddress: false));
        if (trade is not null) blockers.Add(trade);

        return SellingAnswer<SellInventoryDto>.Of(new SellInventoryDto(
            blockers.Select(b => new SellerBlockerDto(b.Code, b.Details)).ToList(),
            terms.Networks.Select(n => Describe(n, addresses, terms)).ToList(),
            Math.Max(0, current.ListingLimit(terms) - current.OpenListings),
            inventory.IsComplete,
            inventory.Items.Select(i => Describe(
                SellableItem.Of(i), slugs.GetValueOrDefault(i.MarketHashName), open, inSale)).ToList()));
    }

    private static SellNetworkDto Describe(
        MarketplaceNetworkTerms network, IReadOnlyList<PayoutAddress> addresses, MarketplaceTerms terms)
    {
        var address = addresses.FirstOrDefault(a => a.Network == network.Network);
        // An address added to a second network waits too; the page says so before it is saved.
        var waitHours = (int)Math.Round((terms.Now - terms.PayoutAddressUsableSince).TotalHours);
        return new SellNetworkDto(
            network.Network.ToString(),
            network.HasRoom,
            address?.Address,
            address is null ? null : SellerNetworks.AvailableAt(address, terms),
            address is null && addresses.Count > 0 && waitHours > 0 ? waitHours : null,
            MarketPrice.Format(Math.Max(terms.MinPrice, network.MinPrice)));
    }

    private static SellItemDto Describe(
        SellableItem item, string? slug, IReadOnlyDictionary<string, Guid> open, IReadOnlySet<string> inSale)
    {
        var source = item.Source;
        var exterior = ProductNames.ExteriorOf(item.Name);
        Guid? listingId = open.TryGetValue(source.AssetId, out var id) ? id : null;
        var reason =
            listingId is not null ? "ALREADY_LISTED"
            : inSale.Contains(source.AssetId) ? "IN_PRIVATE_SALE"
            : item.Problem switch
            {
                ItemProblem.TradeLocked => "TRADE_LOCKED",
                ItemProblem.NotTraceable => "NOT_TRACEABLE",
                _ => null,
            };
        return new SellItemDto(
            source.AssetId, slug, ProductNames.ItemName(item.Name, exterior), exterior?.ToString(), source.IconUrl,
            item.Listed?.Wear, item.Listed?.PaintSeed, Phase: null, Stickers: [], reason, listingId);
    }
}
