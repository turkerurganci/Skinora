using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Infrastructure.Persistence;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>T190 — the product row of an item (06 §3.31), opened when its first seller needs it.</summary>
public interface IProductCatalog
{
    /// <summary>The products these items belong to, by Steam market name; a missing one is opened.</summary>
    /// <remarks>
    /// Commits on a connection of its own. Call it before the account lock: products come
    /// before listings in the lock order (05 §12.5), and two sellers may open the same one.
    /// </remarks>
    Task<IReadOnlyDictionary<string, MarketplaceProduct>> EnsureAsync(
        IReadOnlyCollection<SellableItem> items, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IProductCatalog"/>
public sealed class ProductCatalog : IProductCatalog
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ProductCatalog> _logger;

    public ProductCatalog(IServiceScopeFactory scopes, ILogger<ProductCatalog> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    public async Task<IReadOnlyDictionary<string, MarketplaceProduct>> EnsureAsync(
        IReadOnlyCollection<SellableItem> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var names = items.Select(i => i.Name).Distinct(StringComparer.Ordinal).ToList();
        var products = (await db.Set<MarketplaceProduct>().AsNoTracking()
                .Where(p => names.Contains(p.MarketHashName)).ToListAsync(cancellationToken))
            // By what the index calls equal, so that a row is not opened again for its other spelling.
            .ToDictionary(p => p.MarketHashName, StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (!products.ContainsKey(item.Name))
                products[item.Name] = await OpenAsync(db, item.Source, cancellationToken);
        }
        return products;
    }

    private async Task<MarketplaceProduct> OpenAsync(
        AppDbContext db, InventoryItemSnapshot item, CancellationToken cancellationToken)
    {
        var product = ProductNames.Describe(item);
        if (product.Category == MarketplaceProductCategory.OTHER)
            _logger.LogWarning("Marketplace category not recognised for {MarketHashName}.", item.MarketHashName);

        // Twice at most: another seller may take the name, another name the slug.
        for (var attempt = 0; ; attempt++)
        {
            db.Set<MarketplaceProduct>().Add(product);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return product;
            }
            catch (DbUpdateException ex) when (attempt == 0 && DbConstraintViolations.IsUnique(ex))
            {
                db.ChangeTracker.Clear();
                if (await db.Set<MarketplaceProduct>().AsNoTracking()
                        .SingleOrDefaultAsync(p => p.MarketHashName == item.MarketHashName, cancellationToken)
                    is { } opened)
                    return opened;
                product.Slug = ProductNames.SlugWithSuffix(product.Slug, item.MarketHashName);
            }
        }
    }
}

/// <summary>Reads a product's fields out of Steam's English names (06 §2.43, §2.44, §3.31).</summary>
public static class ProductNames
{
    private const int MaxSlugLength = 200;
    private const int MaxWeaponLength = 60;
    private const int MaxIconLength = 500;

    private static readonly (string Name, MarketplaceItemExterior Exterior)[] Exteriors =
    [
        ("Factory New", MarketplaceItemExterior.FACTORY_NEW),
        ("Minimal Wear", MarketplaceItemExterior.MINIMAL_WEAR),
        ("Field-Tested", MarketplaceItemExterior.FIELD_TESTED),
        ("Well-Worn", MarketplaceItemExterior.WELL_WORN),
        ("Battle-Scarred", MarketplaceItemExterior.BATTLE_SCARRED),
    ];

    // The end of Steam's type text ("StatTrak™ Classified Sniper Rifle"); the longer one first.
    private static readonly (string TypeEnd, MarketplaceProductCategory Category)[] Categories =
    [
        ("Sniper Rifle", MarketplaceProductCategory.SNIPER_RIFLE),
        ("Rifle", MarketplaceProductCategory.RIFLE),
        ("Pistol", MarketplaceProductCategory.PISTOL),
        ("SMG", MarketplaceProductCategory.SMG),
        ("Shotgun", MarketplaceProductCategory.HEAVY),
        ("Machinegun", MarketplaceProductCategory.HEAVY),
        ("Knife", MarketplaceProductCategory.KNIFE),
        ("Gloves", MarketplaceProductCategory.GLOVES),
    ];

    private static readonly string[] Rarities =
    [
        "Consumer Grade", "Industrial Grade", "Mil-Spec Grade", "Restricted", "Classified", "Covert",
        "Extraordinary", "Contraband",
    ];

    public static MarketplaceProduct Describe(InventoryItemSnapshot item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var name = item.MarketHashName;
        var type = item.Type?.Trim() ?? string.Empty;
        return new MarketplaceProduct
        {
            Id = Guid.NewGuid(),
            MarketHashName = name,
            Slug = Slug(name),
            Category = Categories.FirstOrDefault(
                c => type.EndsWith(c.TypeEnd, StringComparison.OrdinalIgnoreCase),
                (TypeEnd: string.Empty, Category: MarketplaceProductCategory.OTHER)).Category,
            Weapon = Weapon(name),
            Exterior = ExteriorOf(name),
            IsStatTrak = name.Contains("StatTrak", StringComparison.Ordinal),
            IsSouvenir = name.StartsWith("Souvenir ", StringComparison.Ordinal),
            Rarity = Rarities.FirstOrDefault(r => type.Contains(r, StringComparison.OrdinalIgnoreCase)),
            IconUrl = item.IconUrl?.Length is > 0 and <= MaxIconLength ? item.IconUrl : null,
        };
    }

    public static MarketplaceItemExterior? ExteriorOf(string marketHashName)
    {
        foreach (var (name, exterior) in Exteriors)
        {
            if (marketHashName.EndsWith($" ({name})", StringComparison.Ordinal)) return exterior;
        }
        return null;
    }

    /// <summary>Steam's market name without the exterior, which is its own field.</summary>
    public static string ItemName(string marketHashName, MarketplaceItemExterior? exterior)
    {
        ArgumentNullException.ThrowIfNull(marketHashName);
        var bracket = exterior is null || !marketHashName.EndsWith(')')
            ? -1
            : marketHashName.LastIndexOf(" (", StringComparison.Ordinal);
        return bracket > 0 ? marketHashName[..bracket] : marketHashName;
    }

    /// <summary>The part before " | " without the marks in front of it; the whole name for a plain knife.</summary>
    private static string? Weapon(string marketHashName)
    {
        var weapon = ItemName(marketHashName, ExteriorOf(marketHashName)).Split(" | ")[0]
            .Replace("★", string.Empty, StringComparison.Ordinal)
            .Replace("StatTrak™", string.Empty, StringComparison.Ordinal);
        weapon = weapon.Trim();
        if (weapon.StartsWith("Souvenir ", StringComparison.Ordinal))
            weapon = weapon["Souvenir ".Length..].Trim();
        return weapon.Length is > 0 and <= MaxWeaponLength ? weapon : null;
    }

    public static string Slug(string marketHashName)
    {
        ArgumentNullException.ThrowIfNull(marketHashName);
        var slug = new StringBuilder(marketHashName.Length);
        foreach (var c in marketHashName.Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
                slug.Append(char.ToLowerInvariant(c));
            else if (CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.OtherSymbol)
                && slug.Length > 0 && slug[^1] != '-')
                slug.Append('-');
        }
        var text = slug.ToString().Trim('-');
        if (text.Length > MaxSlugLength) text = text[..MaxSlugLength].TrimEnd('-');
        return text.Length > 0 ? text : "item";
    }

    /// <summary>The same name always gets the same suffix.</summary>
    public static string SlugWithSuffix(string slug, string marketHashName) =>
        $"{slug}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(marketHashName)))[..8]}";
}
