using System.Globalization;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Listings;

public enum ProductSort
{
    PriceAscending,
    PriceDescending,
    NewestFirst,
}

public enum OfferSort
{
    Price,
    Wear,
    ApprovalTime,
}

/// <summary>07 §2.6 — always inside its limits; an unusable value reads as the default (§2.7).</summary>
public sealed record MarketPaging(int Page, int PageSize)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    /// <summary>Keeps <see cref="Offset"/> inside an int.</summary>
    public const int MaxPage = 1_000_000;

    public int Offset => (Page - 1) * PageSize;

    public static MarketPaging Parse(string? page, string? pageSize) =>
        new(Read(page, 1, MaxPage), Read(pageSize, DefaultPageSize, MaxPageSize));

    private static int Read(string? raw, int fallback, int max) =>
        long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            ? (int)Math.Clamp(value, 1, max)
            : fallback;
}

/// <summary>The query parameters of MK2 as they arrive.</summary>
public sealed record ProductListRequest
{
    public string? Q { get; init; }
    public string? Category { get; init; }
    public string? Weapon { get; init; }
    public string? Exterior { get; init; }
    public string? WearMin { get; init; }
    public string? WearMax { get; init; }
    public string? PriceMin { get; init; }
    public string? PriceMax { get; init; }
    public string? MinReputation { get; init; }
    public string? MaxApprovalMinutes { get; init; }
    public string? StatTrak { get; init; }
    public string? Souvenir { get; init; }
    public string? Network { get; init; }
    public string? SortBy { get; init; }
    public string? SortOrder { get; init; }
    public string? Page { get; init; }
    public string? PageSize { get; init; }
}

/// <summary>
/// T189 — MK2's checked filter (07 §13.4). Two requests asking for the same
/// thing give the same filter, so its text is also the cache key.
/// </summary>
public sealed record ProductListQuery
{
    public const int MinSearchLength = 2;
    public const int MaxSearchLength = 100;

    /// <summary>Each word is a separate comparison; more would only cost time.</summary>
    public const int MaxSearchWords = 10;

    private const int MaxWeaponLength = 60;
    private const decimal MaxPriceValue = 1_000_000_000m;
    private const int MaxApprovalMinutesValue = 1440;

    /// <summary>All of them must be in the item name, in any order.</summary>
    public IReadOnlyList<string> SearchWords { get; private init; } = [];
    public MarketplaceProductCategory? Category { get; private init; }
    public string? Weapon { get; private init; }

    /// <summary>In enum order, without repeats.</summary>
    public IReadOnlyList<MarketplaceItemExterior> Exteriors { get; private init; } = [];
    public decimal? WearMin { get; private init; }
    public decimal? WearMax { get; private init; }
    public decimal? PriceMin { get; private init; }
    public decimal? PriceMax { get; private init; }
    public decimal? MinReputation { get; private init; }
    public int? MaxApprovalMinutes { get; private init; }
    public bool StatTrakOnly { get; private init; }
    public bool SouvenirOnly { get; private init; }
    public BlockchainNetwork? Network { get; private init; }
    public ProductSort Sort { get; private init; }
    public MarketPaging Paging { get; private init; } = new(1, MarketPaging.DefaultPageSize);

    /// <summary>
    /// Returns false with a reason that names the parameter but never repeats
    /// its value: the answer is not a place to echo the visitor's text.
    /// </summary>
    public static bool TryParse(ProductListRequest request, out ProductListQuery query, out string error)
    {
        query = new ProductListQuery();
        error = string.Empty;

        if (!TrySearch(request.Q, out var words, out error)) return false;

        var category = default(MarketplaceProductCategory?);
        if (Text(request.Category) is { } rawCategory)
        {
            // OTHER is where unrecognised items go, not a filter (07 §13.4).
            if (!TryName<MarketplaceProductCategory>(rawCategory, out var parsed) || parsed == MarketplaceProductCategory.OTHER)
                return Fail("category has an unknown value.", out error);
            category = parsed;
        }

        var weapon = Text(request.Weapon);
        if (weapon is { Length: > MaxWeaponLength }) return Fail("weapon is too long.", out error);

        var exteriors = new SortedSet<MarketplaceItemExterior>();
        if (Text(request.Exterior) is { } rawExteriors)
        {
            foreach (var part in rawExteriors.Split(','))
            {
                if (!TryName<MarketplaceItemExterior>(part.Trim(), out var exterior))
                    return Fail("exterior has an unknown value.", out error);
                exteriors.Add(exterior);
            }
        }

        if (!TryNumber(request.WearMin, 0, 1, out var wearMin)) return Fail("wearMin must be between 0 and 1.", out error);
        if (!TryNumber(request.WearMax, 0, 1, out var wearMax)) return Fail("wearMax must be between 0 and 1.", out error);
        if (wearMin > wearMax) return Fail("wearMin may not be greater than wearMax.", out error);
        if (!TryNumber(request.PriceMin, 0, MaxPriceValue, out var priceMin)) return Fail("priceMin must be a positive number.", out error);
        if (!TryNumber(request.PriceMax, 0, MaxPriceValue, out var priceMax)) return Fail("priceMax must be a positive number.", out error);
        if (priceMin > priceMax) return Fail("priceMin may not be greater than priceMax.", out error);
        if (!TryNumber(request.MinReputation, 0, 5, out var minReputation))
            return Fail("minReputation must be between 0 and 5.", out error);
        if (!TryNumber(request.MaxApprovalMinutes, 1, MaxApprovalMinutesValue, out var maxApproval) ||
            maxApproval is { } minutes && decimal.Truncate(minutes) != minutes)
            return Fail($"maxApprovalMinutes must be a whole number from 1 to {MaxApprovalMinutesValue}.", out error);

        if (!TryFlag(request.StatTrak, out var statTrak)) return Fail("statTrak must be true or false.", out error);
        if (!TryFlag(request.Souvenir, out var souvenir)) return Fail("souvenir must be true or false.", out error);

        var network = default(BlockchainNetwork?);
        if (Text(request.Network) is { } rawNetwork)
        {
            if (!TransactionNetworks.TryParse(rawNetwork, out var parsed)) return Fail("network has an unknown value.", out error);
            network = parsed;
        }

        query = new ProductListQuery
        {
            SearchWords = words,
            Category = category,
            Weapon = weapon,
            Exteriors = [.. exteriors],
            WearMin = wearMin,
            WearMax = wearMax,
            PriceMin = priceMin,
            PriceMax = priceMax,
            MinReputation = minReputation,
            MaxApprovalMinutes = (int?)maxApproval,
            StatTrakOnly = statTrak,
            SouvenirOnly = souvenir,
            Network = network,
            Sort = ParseSort(request.SortBy, request.SortOrder),
            Paging = MarketPaging.Parse(request.Page, request.PageSize),
        };
        return true;
    }

    /// <summary>An unknown order is not an error: the default is used (07 §2.7).</summary>
    private static ProductSort ParseSort(string? sortBy, string? sortOrder) => (sortBy, sortOrder) switch
    {
        ("publishedAt", null or "" or "desc") => ProductSort.NewestFirst,
        ("price", "desc") => ProductSort.PriceDescending,
        _ => ProductSort.PriceAscending,
    };

    private static bool TrySearch(string? raw, out IReadOnlyList<string> words, out string error)
    {
        words = [];
        error = string.Empty;
        if (Text(raw) is not { } text) return true;
        if (text.Length is < MinSearchLength or > MaxSearchLength)
            return Fail($"q must be {MinSearchLength} to {MaxSearchLength} characters long.", out error);

        // The bar only separates weapon and skin in Steam's names.
        words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w != "|")
            .Distinct(StringComparer.Ordinal).ToList();
        return words.Count is > 0 and <= MaxSearchWords
            || Fail($"q must have 1 to {MaxSearchWords} words.", out error);
    }

    private static string? Text(string? raw) => string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

    /// <summary>Exact names only: <c>Enum.TryParse</c> would also take numbers.</summary>
    private static bool TryName<T>(string raw, out T value) where T : struct, Enum
    {
        value = default;
        return Enum.GetNames<T>().Contains(raw, StringComparer.Ordinal) && Enum.TryParse(raw, out value);
    }

    private static bool TryNumber(string? raw, decimal min, decimal max, out decimal? value)
    {
        value = null;
        if (Text(raw) is not { } text) return true;
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) ||
            parsed < min || parsed > max)
            return false;
        value = parsed;
        return true;
    }

    private static bool TryFlag(string? raw, out bool value)
    {
        value = false;
        return Text(raw) is not { } text || bool.TryParse(text, out value);
    }

    private static bool Fail(string reason, out string error)
    {
        error = reason;
        return false;
    }
}

/// <summary>MK3's order and page.</summary>
public sealed record ProductOffersQuery(OfferSort Sort, MarketPaging Paging)
{
    public static ProductOffersQuery Parse(string? sortBy, string? page, string? pageSize) => new(
        sortBy switch
        {
            "wear" => OfferSort.Wear,
            "approvalTime" => OfferSort.ApprovalTime,
            _ => OfferSort.Price,
        },
        MarketPaging.Parse(page, pageSize));
}
