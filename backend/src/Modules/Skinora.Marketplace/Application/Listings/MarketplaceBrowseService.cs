using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Domain.Calculations;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Listings;

/// <summary>
/// T189 — what MK1–MK4 answer while the marketplace is open (07 §13.4). The
/// caller has already checked that it is open and that the visitor may see it.
/// </summary>
public interface IMarketplaceBrowseService
{
    Task<MarketStatusDto> GetStatusAsync(CancellationToken cancellationToken);

    Task<MarketProductListDto> ListProductsAsync(ProductListQuery query, CancellationToken cancellationToken);

    /// <summary>Null = no such product.</summary>
    Task<MarketProductPageDto?> GetProductAsync(
        string slug, ProductOffersQuery query, Guid? viewerId, CancellationToken cancellationToken);

    /// <summary>Null = deleted or closed account, unknown id, or someone who never opened a listing: all the same.</summary>
    Task<MarketSellerPageDto?> GetSellerAsync(
        Guid publicId, MarketPaging paging, Guid? viewerId, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IMarketplaceBrowseService"/>
public sealed class MarketplaceBrowseService : IMarketplaceBrowseService
{
    /// <summary>02 §24.3 — a seller's own measure is shown from this many samples.</summary>
    private const int MinSamples = 3;
    private const int MaxSlugLength = 220;

    private readonly AppDbContext _db;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly IListingPublication _publication;
    private readonly INetworkFeeQuoteService _networkFees;
    private readonly IBlockchainNetworkAvailability _networks;
    private readonly IReputationScoreCalculator _scores;
    private readonly IMarketplaceListQueryObserver _observer;
    private readonly TimeProvider _clock;

    public MarketplaceBrowseService(
        AppDbContext db,
        IMarketplaceTermsProvider terms,
        IListingPublication publication,
        INetworkFeeQuoteService networkFees,
        IBlockchainNetworkAvailability networks,
        IReputationScoreCalculator scores,
        IMarketplaceListQueryObserver observer,
        TimeProvider clock)
    {
        _db = db;
        _terms = terms;
        _publication = publication;
        _networkFees = networkFees;
        _networks = networks;
        _scores = scores;
        _observer = observer;
        _clock = clock;
    }

    public async Task<MarketStatusDto> GetStatusAsync(CancellationToken cancellationToken)
    {
        var terms = await _terms.GetAsync(cancellationToken);
        var networks = terms.Networks
            .Select(n => new MarketNetworkDto(
                n.Network.ToString(), n.HasRoom && _networks.IsOpenForNewTransactions(n.Network)))
            .ToList();

        return new MarketStatusDto(
            IsOpen: true,
            AcceptsNewOrders: networks.Any(n => n.AcceptsNewOrders),
            Networks: networks,
            CommissionRate: WithoutTrailingZeros(terms.CommissionRate),
            ApprovalTimeoutMinutes: terms.ApprovalTimeoutMinutes,
            PaymentTimeoutMinutes: terms.PaymentTimeoutMinutes,
            DeliveryTimeoutMinutes: terms.DeliveryTimeoutMinutes,
            ListingLifetimeDays: terms.ListingLifetimeDays,
            SettlementDays: terms.SettlementDays,
            MinPrice: Money(terms.MinPrice),
            MaxPrice: Money(terms.MaxPrice));
    }

    // ---------------- MK2 ----------------

    public Task<MarketProductListDto> ListProductsAsync(ProductListQuery query, CancellationToken cancellationToken) =>
        MeasuredAsync("products", async () =>
        {
            var terms = await _terms.GetAsync(cancellationToken);
            var matching =
                from offer in FilterOffers(terms, query)
                join product in FilterProducts(query) on offer.Listing.ProductId equals product.Id
                select new
                {
                    offer.Listing.ProductId,
                    offer.Listing.SellerId,
                    offer.Listing.Price,
                    offer.Listing.PublishedAt,
                    product.Exterior,
                };

            var exteriorCounts = await matching
                .GroupBy(o => o.Exterior)
                .Select(g => new { Exterior = g.Key, Products = g.Select(o => o.ProductId).Distinct().Count() })
                .ToListAsync(cancellationToken);

            if (query.Exteriors.Count > 0)
                matching = matching.Where(o => o.Exterior != null && query.Exteriors.Contains(o.Exterior.Value));
            // A product has one exterior, so the groups add up.
            var totalCount = exteriorCounts
                .Where(c => query.Exteriors.Count == 0 || c.Exterior is { } e && query.Exteriors.Contains(e))
                .Sum(c => c.Products);

            var items = new List<MarketProductCardDto>();
            if (query.Paging.Offset < totalCount)
            {
                var cards = matching
                    .GroupBy(o => o.ProductId)
                    .Select(g => new
                    {
                        ProductId = g.Key,
                        LowestPrice = g.Min(o => o.Price),
                        SellerCount = g.Select(o => o.SellerId).Distinct().Count(),
                        PublishedAt = g.Max(o => o.PublishedAt),
                    });
                var ordered = query.Sort switch
                {
                    ProductSort.PriceDescending => cards.OrderByDescending(c => c.LowestPrice),
                    ProductSort.NewestFirst => cards.OrderByDescending(c => c.PublishedAt),
                    _ => cards.OrderBy(c => c.LowestPrice),
                };
                var page = await ordered.ThenBy(c => c.ProductId)
                    .Skip(query.Paging.Offset).Take(query.Paging.PageSize)
                    .ToListAsync(cancellationToken);

                var ids = page.Select(c => c.ProductId).ToList();
                var products = await _db.Set<MarketplaceProduct>().AsNoTracking()
                    .Where(p => ids.Contains(p.Id))
                    .ToDictionaryAsync(p => p.Id, cancellationToken);
                items.AddRange(page.Select(c =>
                {
                    var product = products[c.ProductId];
                    return new MarketProductCardDto(
                        product.Slug, ItemName(product.MarketHashName, product.Exterior), product.Exterior?.ToString(),
                        product.IsStatTrak, product.IsSouvenir, product.Rarity, product.IconUrl,
                        Money(c.LowestPrice), c.SellerCount);
                }));
            }

            return new MarketProductListDto(
                items,
                exteriorCounts.Where(c => c.Exterior is not null).OrderBy(c => c.Exterior)
                    .ToDictionary(c => c.Exterior.ToString()!, c => c.Products),
                totalCount, query.Paging.Page, query.Paging.PageSize);
        });

    /// <summary>The filters that look at the item, except its exterior (<c>exteriorCounts</c> leaves it out).</summary>
    private IQueryable<MarketplaceProduct> FilterProducts(ProductListQuery query)
    {
        var products = _db.Set<MarketplaceProduct>().AsNoTracking();
        foreach (var word in query.SearchWords)
        {
            var pattern = $"%{SqlLikeEscaper.Escape(word)}%";
            products = products.Where(p => EF.Functions.Like(p.MarketHashName, pattern));
        }
        if (query.Category is { } category) products = products.Where(p => p.Category == category);
        if (query.Weapon is { } weapon) products = products.Where(p => p.Weapon == weapon);
        if (query.StatTrakOnly) products = products.Where(p => p.IsStatTrak);
        if (query.SouvenirOnly) products = products.Where(p => p.IsSouvenir);
        return products;
    }

    /// <summary>The filters that look at the offer and its seller.</summary>
    private IQueryable<PublishedListing> FilterOffers(MarketplaceTerms terms, ProductListQuery query)
    {
        var offers = _publication.PublishedListings(terms);
        if (query.PriceMin is { } priceMin) offers = offers.Where(o => o.Listing.Price >= priceMin);
        if (query.PriceMax is { } priceMax) offers = offers.Where(o => o.Listing.Price <= priceMax);
        if (query.WearMin is { } wearMin) offers = offers.Where(o => o.Listing.WearValue >= wearMin);
        if (query.WearMax is { } wearMax) offers = offers.Where(o => o.Listing.WearValue <= wearMax);
        if (query.MaxApprovalMinutes is { } minutes)
        {
            var seconds = minutes * 60;
            offers = offers.Where(o =>
                o.Account.ApprovalSampleCount >= MinSamples && o.Account.AverageApprovalSeconds <= seconds);
        }
        if (query.MinReputation is { } minReputation)
        {
            // The lowest rate that shows at least this score: 4.85 asks for 4.9, which starts at 0.98.
            var minRate = Math.Ceiling(minReputation * 10) / 50;
            offers = offers.Select(Scored(terms))
                .Where(o => o.ScoreTenths != null && o.Offer.Seller.SuccessfulTransactionRate >= minRate)
                .Select(o => o.Offer);
        }
        if (query.Network is { } network)
        {
            var sellable = _publication.SellableNetworks(terms).Where(n => n.Network == network);
            offers = offers.Where(o => sellable.Any(n => n.ListingId == o.Listing.Id));
        }
        return offers;
    }

    // ---------------- MK3 ----------------

    public Task<MarketProductPageDto?> GetProductAsync(
        string slug, ProductOffersQuery query, Guid? viewerId, CancellationToken cancellationToken) =>
        MeasuredAsync("product", async () =>
        {
            if (slug.Length > MaxSlugLength)
                return null;
            var product = await _db.Set<MarketplaceProduct>().AsNoTracking()
                .FirstOrDefaultAsync(p => p.Slug == slug, cancellationToken);
            if (product is null)
                return null;

            var terms = await _terms.GetAsync(cancellationToken);
            var offers = _publication.PublishedListings(terms).Where(o => o.Listing.ProductId == product.Id);
            var totals = await offers
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    Offers = g.Count(),
                    Sellers = g.Select(o => o.Listing.SellerId).Distinct().Count(),
                    WearMin = g.Min(o => o.Listing.WearValue),
                    WearMax = g.Max(o => o.Listing.WearValue),
                })
                .FirstOrDefaultAsync(cancellationToken);

            var scored = offers.Select(Scored(terms));
            var page = totals is null || query.Paging.Offset >= totals.Offers
                ? []
                : await Order(scored, query.Sort).Select(ToRow)
                    .Skip(query.Paging.Offset).Take(query.Paging.PageSize)
                    .ToListAsync(cancellationToken);
            var cheapest = query is { Sort: OfferSort.Price, Paging.Page: 1 }
                ? page.FirstOrDefault()
                : await Order(scored, OfferSort.Price).Select(ToRow).FirstOrDefaultAsync(cancellationToken);

            var networks = await NetworksAsync(
                terms, page.Select(o => o.Id).Append(cheapest?.Id ?? Guid.Empty), cancellationToken);

            return new MarketProductPageDto(
                new MarketProductDto(
                    product.Slug, ItemName(product.MarketHashName, product.Exterior), product.Category.ToString(),
                    product.Weapon, product.Exterior?.ToString(), product.IsStatTrak, product.IsSouvenir,
                    product.Rarity, product.IconUrl, totals?.Sellers ?? 0,
                    Normalized(totals?.WearMin), Normalized(totals?.WearMax)),
                await CheapestOfferAsync(cheapest, networks, terms, cancellationToken),
                new MarketPageDto<MarketOfferDto>(
                    page.Select(o => new MarketOfferDto(
                        o.Id, Money(o.Price), Summary(o), WithoutTrailingZeros(o.Wear), o.PaintSeed, o.Phase,
                        Stickers(o.Stickers), Names(networks[o.Id]),
                        IsCheapest: o.Id == cheapest?.Id, IsOwn: o.SellerUserId == viewerId)).ToList(),
                    totals?.Offers ?? 0, query.Paging.Page, query.Paging.PageSize));
        });

    /// <summary>The network with the lowest total (07 §13.4).</summary>
    private async Task<MarketCheapestOfferDto?> CheapestOfferAsync(
        OfferRow? offer, ILookup<Guid, BlockchainNetwork> networks, MarketplaceTerms terms,
        CancellationToken cancellationToken)
    {
        if (offer is null)
            return null;

        var commission = FinancialCalculator.CalculateCommission(offer.Price, terms.CommissionRate);
        MarketCheapestOfferDto? best = null;
        var bestTotal = decimal.MaxValue;
        foreach (var network in networks[offer.Id])
        {
            var fee = await _networkFees.GetBuyerNetworkFeeAsync(network, StablecoinType.USDT, cancellationToken);
            var total = FinancialCalculator.CalculateTotal(offer.Price, commission, fee.Amount);
            if (total >= bestTotal)
                continue;
            bestTotal = total;
            best = new MarketCheapestOfferDto(
                offer.Id, Money(offer.Price), Money(commission), network.ToString(), Money(fee.Amount), Money(total),
                Summary(offer));
        }
        return best;
    }

    /// <summary>
    /// 05 §12.11: price, then the score as shown, sellers without one after them,
    /// then the older listing. The other orders fall back to it when equal.
    /// </summary>
    private static IOrderedQueryable<ScoredOffer> Order(IQueryable<ScoredOffer> offers, OfferSort sort)
    {
        var ordered = sort switch
        {
            OfferSort.Wear => offers.OrderBy(o => o.Offer.Listing.WearValue).ThenBy(o => o.Offer.Listing.Price),
            OfferSort.ApprovalTime => offers
                .OrderBy(o => o.Offer.Account.ApprovalSampleCount < MinSamples || o.Offer.Account.AverageApprovalSeconds == null)
                .ThenBy(o => o.Offer.Account.AverageApprovalSeconds)
                .ThenBy(o => o.Offer.Listing.Price),
            _ => offers.OrderBy(o => o.Offer.Listing.Price),
        };
        return ordered
            .ThenBy(o => o.ScoreTenths == null)
            .ThenByDescending(o => o.ScoreTenths)
            .ThenBy(o => o.Offer.Listing.PublishedAt)
            .ThenBy(o => o.Offer.Listing.Id);
    }

    // ---------------- MK4 ----------------

    public Task<MarketSellerPageDto?> GetSellerAsync(
        Guid publicId, MarketPaging paging, Guid? viewerId, CancellationToken cancellationToken) =>
        MeasuredAsync("seller", async () =>
        {
            var found = await (
                from account in _db.Set<MarketplaceAccount>().AsNoTracking()
                join user in _db.Set<User>().AsNoTracking() on account.UserId equals user.Id
                where account.PublicId == publicId
                    && !user.IsDeactivated
                    && _db.Set<MarketplaceListing>().Any(l => l.SellerId == user.Id)
                select new { Account = account, User = user })
                .FirstOrDefaultAsync(cancellationToken);
            if (found is null)
                return null;
            var (seller, profile) = (found.User, found.Account);

            var terms = await _terms.GetAsync(cancellationToken);
            var offers = _publication.PublishedListings(terms).Where(o => o.Listing.SellerId == seller.Id);
            var totalCount = await offers.CountAsync(cancellationToken);
            var page = paging.Offset >= totalCount
                ? []
                : await (
                    from offer in offers
                    join product in _db.Set<MarketplaceProduct>().AsNoTracking() on offer.Listing.ProductId equals product.Id
                    orderby offer.Listing.Price, offer.Listing.PublishedAt, offer.Listing.Id
                    select new
                    {
                        offer.Listing.Id,
                        offer.Listing.Price,
                        offer.Listing.WearValue,
                        product.Slug,
                        product.MarketHashName,
                        product.Exterior,
                        product.IconUrl,
                    })
                    .Skip(paging.Offset).Take(paging.PageSize)
                    .ToListAsync(cancellationToken);
            var networks = await NetworksAsync(terms, page.Select(l => l.Id), cancellationToken);

            var score = await _scores.ComputeAsync(
                seller.CompletedTransactionCount, seller.SuccessfulTransactionRate, seller.CreatedAt, terms.Now,
                cancellationToken);
            var labels = new List<string> { "STEAM_SIGN_IN" };
            if (seller.MobileAuthenticatorVerified) labels.Add("MOBILE_AUTHENTICATOR");
            if (totalCount > 0) labels.Add("SELLING_NOW");

            return new MarketSellerPageDto(
                Summary(
                    profile.PublicId, seller.SteamDisplayName, score, profile.CompletedSaleCount,
                    profile.ApprovalSampleCount, profile.AverageApprovalSeconds,
                    profile.DeliverySampleCount, profile.DeliveryRate),
                // Month and year only: the exact day would help confirm a guess (07 §13.4).
                seller.CreatedAt.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                labels,
                IsOwn: seller.Id == viewerId,
                new MarketPageDto<MarketSellerListingDto>(
                    page.Select(l => new MarketSellerListingDto(
                        l.Id, l.Slug, ItemName(l.MarketHashName, l.Exterior), l.Exterior?.ToString(), l.IconUrl,
                        Money(l.Price), WithoutTrailingZeros(l.WearValue), Names(networks[l.Id]))).ToList(),
                    totalCount, paging.Page, paging.PageSize));
        });

    // ---------------- shared ----------------

    private sealed class ScoredOffer
    {
        public required PublishedListing Offer { get; init; }

        /// <summary>The shown score × 10; null = no score yet.</summary>
        public required decimal? ScoreTenths { get; init; }
    }

    private sealed class OfferRow
    {
        public required Guid Id { get; init; }
        public required Guid SellerUserId { get; init; }
        public required decimal Price { get; init; }
        public required decimal Wear { get; init; }
        public required int PaintSeed { get; init; }
        public required string? Phase { get; init; }
        public required string? Stickers { get; init; }
        public required Guid SellerPublicId { get; init; }
        public required string SellerSteamName { get; init; }
        public required decimal? ScoreTenths { get; init; }
        public required int CompletedSaleCount { get; init; }
        public required int ApprovalSampleCount { get; init; }
        public required int? AverageApprovalSeconds { get; init; }
        public required int DeliverySampleCount { get; init; }
        public required decimal? DeliveryRate { get; init; }
    }

    /// <summary>
    /// <see cref="ReputationScoreCalculator"/> as SQL, so the list can sort and
    /// filter by the score a buyer sees. A test holds the two together.
    /// </summary>
    private static Expression<Func<PublishedListing, ScoredOffer>> Scored(MarketplaceTerms terms) => o => new ScoredOffer
    {
        Offer = o,
        ScoreTenths = o.Seller.CreatedAt <= terms.ScoredAccountsOpenedUntil
            && o.Seller.CompletedTransactionCount >= terms.ScoredFromCompletedTransactions
            && o.Seller.SuccessfulTransactionRate != null
                ? Math.Truncate(o.Seller.SuccessfulTransactionRate.Value * 50m)
                : null,
    };

    private static readonly Expression<Func<ScoredOffer, OfferRow>> ToRow = o => new OfferRow
    {
        Id = o.Offer.Listing.Id,
        SellerUserId = o.Offer.Listing.SellerId,
        Price = o.Offer.Listing.Price,
        Wear = o.Offer.Listing.WearValue,
        PaintSeed = o.Offer.Listing.PaintSeed,
        Phase = o.Offer.Listing.PhaseName,
        Stickers = o.Offer.Listing.Stickers,
        SellerPublicId = o.Offer.Account.PublicId,
        SellerSteamName = o.Offer.Seller.SteamDisplayName,
        ScoreTenths = o.ScoreTenths,
        CompletedSaleCount = o.Offer.Account.CompletedSaleCount,
        ApprovalSampleCount = o.Offer.Account.ApprovalSampleCount,
        AverageApprovalSeconds = o.Offer.Account.AverageApprovalSeconds,
        DeliverySampleCount = o.Offer.Account.DeliverySampleCount,
        DeliveryRate = o.Offer.Account.DeliveryRate,
    };

    private async Task<ILookup<Guid, BlockchainNetwork>> NetworksAsync(
        MarketplaceTerms terms, IEnumerable<Guid> listingIds, CancellationToken cancellationToken)
    {
        var ids = listingIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (ids.Count == 0)
            return Array.Empty<SellableNetwork>().ToLookup(n => n.ListingId, n => n.Network);
        var rows = await _publication.SellableNetworks(terms)
            .Where(n => ids.Contains(n.ListingId))
            .ToListAsync(cancellationToken);
        return rows.OrderBy(n => n.Network).ToLookup(n => n.ListingId, n => n.Network);
    }

    private static SellerSummaryDto Summary(OfferRow o) => Summary(
        o.SellerPublicId, o.SellerSteamName, o.ScoreTenths / 10m, o.CompletedSaleCount,
        o.ApprovalSampleCount, o.AverageApprovalSeconds, o.DeliverySampleCount, o.DeliveryRate);

    private static SellerSummaryDto Summary(
        Guid publicId, string steamName, decimal? score, int completedSales,
        int approvalSamples, int? averageApprovalSeconds, int deliverySamples, decimal? deliveryRate)
    {
        var displayName = SellerDisplayName.Filter(steamName);
        return new SellerSummaryDto(
            publicId, displayName, SellerDisplayName.Initial(displayName), Normalized(score), completedSales,
            approvalSamples < MinSamples ? null : averageApprovalSeconds,
            deliverySamples < MinSamples ? null : Normalized(deliveryRate));
    }

    /// <summary>Steam's market name without the exterior, which is its own field.</summary>
    private static string ItemName(string marketHashName, MarketplaceItemExterior? exterior)
    {
        var bracket = exterior is null || !marketHashName.EndsWith(')')
            ? -1
            : marketHashName.LastIndexOf(" (", StringComparison.Ordinal);
        return bracket > 0 ? marketHashName[..bracket] : marketHashName;
    }

    private static IReadOnlyList<MarketStickerDto> Stickers(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<MarketStickerDto>>(json, JsonSerializerOptions.Web) ?? [];
        }
        catch (JsonException)
        {
            // Decoration only: an unreadable list must not take the page down.
            return [];
        }
    }

    private static List<string> Names(IEnumerable<BlockchainNetwork> networks) =>
        networks.Select(n => n.ToString()).ToList();

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static decimal? Normalized(decimal? value) => value is { } v ? WithoutTrailingZeros(v) : null;

    /// <summary>0.980000 → 0.98: the column's scale is not part of the value.</summary>
    private static decimal WithoutTrailingZeros(decimal value) => value / 1.0000000000000000000000000000m;

    private async Task<T> MeasuredAsync<T>(string endpoint, Func<Task<T>> run)
    {
        var started = _clock.GetTimestamp();
        var result = await run();
        _observer.Observed(endpoint, _clock.GetElapsedTime(started));
        return result;
    }
}
