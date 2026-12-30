using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Application.Settings;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.SteamMarket;
using Skinora.Transactions.Application.Settlement;

namespace Skinora.Marketplace.Application.Pricing;

/// <summary>
/// T188 (05 §12.8, 08 §11.9) — reads the missing and old Steam prices of the
/// marketplace's products, at most <see cref="SteamPriceRules.RequestsPerMinute"/> a
/// minute: first what a seller is looking at, then listings waiting for the price
/// check, then the product tried longest ago. T192 adds the check of the listings.
/// </summary>
/// <remarks>
/// <para>
/// Writes only <see cref="MarketplaceProduct"/>. <c>ItemPriceCache</c> is neither read
/// nor written: a price there would switch the P2P price check on (05 §12.2).
/// </para>
/// <para>
/// <b>State is in the database.</b> A product is stamped
/// (<see cref="MarketplaceProduct.SteamPriceAttemptedAt"/>) before its request
/// leaves, so a run that dies does not repeat it at once, and the stamps of the last
/// minute are the rate — also after a restart and for another instance. Runs do not
/// overlap (<see cref="SkipWhenRunningAttribute"/>); if two ever did, the conditional
/// stamp still keeps them off the same product.
/// </para>
/// <para>
/// A failed read leaves the old price and its date alone: it ages out by itself
/// (<see cref="SteamPriceRules.UsablePrice"/>).
/// </para>
/// </remarks>
public sealed class MarketplacePriceCheckJob
{
    public const string RecurringJobId = "marketplace-price-check";
    public const string Cron = "* * * * *";

    /// <summary>Name of the lock that keeps two runs apart, across instances.</summary>
    public const string ConcurrencyLockResource = "skinora:marketplace-price-check";

    /// <summary>
    /// Failures that end a run: when Steam is down, every request would only wait for
    /// its timeout and send one more product to the back of the queue.
    /// </summary>
    public const int FailuresPerRun = 3;

    private static readonly string[] SwitchKeys =
        [MarketplaceSettings.EnabledKey, MarketplaceSettings.SteamPriceEnabledKey];

    private readonly AppDbContext _db;
    private readonly ISteamMarketPriceClient _steam;
    private readonly SteamPriceGate _gate;
    private readonly ViewedProducts _viewed;
    private readonly TimeProvider _clock;
    private readonly ILogger<MarketplacePriceCheckJob> _logger;

    public MarketplacePriceCheckJob(
        AppDbContext db,
        [FromKeyedServices(PricingRegistration.SteamClientName)] ISteamMarketPriceClient steam,
        SteamPriceGate gate,
        ViewedProducts viewed,
        TimeProvider clock,
        ILogger<MarketplacePriceCheckJob> logger)
    {
        _db = db;
        _steam = steam;
        _gate = gate;
        _viewed = viewed;
        _clock = clock;
        _logger = logger;
    }

    // A run that finds the previous one still going ends at once; the next tick
    // is the retry.
    [SkipWhenRunning(ConcurrencyLockResource)]
    [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
    public void Execute() => ExecuteAsync().GetAwaiter().GetResult();

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var failures = 0;
        for (var sent = 0; sent < SteamPriceRules.RequestsPerMinute && failures < FailuresPerRun; sent++)
        {
            // Asked again before every request: switching the source off, a block and
            // a newly viewed product all take effect inside a run.
            if (await ClaimNextAsync(cancellationToken) is not { } product) return;
            if (!await ReadPriceAsync(product, cancellationToken)) failures++;
        }
    }

    /// <summary>The next product, already stamped; null when no request may leave now.</summary>
    private async Task<ProductToRead?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        while (await IsOnAsync(cancellationToken))
        {
            var now = UtcNow();
            var minuteAgo = now.AddMinutes(-1);
            var sentLastMinute = await _db.Set<MarketplaceProduct>()
                .CountAsync(p => p.SteamPriceAttemptedAt > minuteAgo, cancellationToken);
            if (sentLastMinute >= SteamPriceRules.RequestsPerMinute) return null;

            if (await FindNextAsync(now, cancellationToken) is not { } next) return null;
            if (!_gate.TryEnter()) return null;

            var stamped = await _db.Set<MarketplaceProduct>()
                .Where(p => p.Id == next.Id && p.SteamPriceAttemptedAt == next.AttemptedAt)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.SteamPriceAttemptedAt, now)
                    .SetProperty(p => p.UpdatedAt, now), cancellationToken);
            if (stamped == 1) return next;
        }
        return null;
    }

    private Task<ProductToRead?> FindNextAsync(DateTime now, CancellationToken cancellationToken)
    {
        var viewed = _viewed.Current();
        var oldPrice = now - SteamPriceRules.RefreshAfter;
        var retry = now - SteamPriceRules.RetryAfter;
        var retryViewed = now - SteamPriceRules.RetryViewedAfter;

        return _db.Set<MarketplaceProduct>()
            .AsNoTracking()
            .Where(p => p.SteamPriceFetchedAt == null || p.SteamPriceFetchedAt < oldPrice)
            .Where(p => p.SteamPriceAttemptedAt == null || p.SteamPriceAttemptedAt < retry
                || (viewed.Contains(p.Id) && p.SteamPriceAttemptedAt < retryViewed))
            .OrderBy(p => viewed.Contains(p.Id) ? 0
                : _db.Set<MarketplaceListing>().Any(l => l.ProductId == p.Id
                    && l.Status != MarketplaceListingStatus.CLOSED
                    && (l.PriceCheckedPrice == null || l.PriceCheckedPrice != l.Price)) ? 1 : 2)
            // Never tried comes first (NULL sorts lowest). The attempt, not the price's
            // date: a product Steam has no price for must not hold the front (06 §3.31).
            .ThenBy(p => p.SteamPriceAttemptedAt)
            .ThenBy(p => p.Id)
            .Select(p => new ProductToRead(p.Id, p.MarketHashName, p.SteamPriceAttemptedAt))
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>False when Steam did not give a usable answer.</summary>
    private async Task<bool> ReadPriceAsync(ProductToRead product, CancellationToken cancellationToken)
    {
        SteamMarketPriceQuote quote;
        try
        {
            quote = await _steam.GetPriceAsync(product.MarketHashName, cancellationToken);
        }
        catch (SteamMarketException ex)
        {
            _logger.LogWarning(ex, "The Steam price of marketplace product {ProductId} could not be read.", product.Id);
            return false;
        }

        _gate.Answered();
        // No price is an answer too: the item is not sold on Steam right now.
        if (quote.EffectivePrice is not > 0m) return true;

        var now = UtcNow();
        await _db.Set<MarketplaceProduct>()
            .Where(p => p.Id == product.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.SteamPrice, quote.EffectivePrice)
                .SetProperty(p => p.SteamPriceFetchedAt, now)
                .SetProperty(p => p.UpdatedAt, now), cancellationToken);
        return true;
    }

    /// <summary>Both switches: the job also stops while the marketplace is closed (05 §12.13).</summary>
    private async Task<bool> IsOnAsync(CancellationToken cancellationToken)
    {
        var stored = await _db.Set<SystemSetting>()
            .AsNoTracking()
            .Where(s => SwitchKeys.Contains(s.Key) && s.IsConfigured)
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
        return SwitchKeys.All(key => MarketplaceSettings.ReadFlag(stored, key));
    }

    private DateTime UtcNow() => _clock.GetUtcNow().UtcDateTime;

    private sealed record ProductToRead(Guid Id, string MarketHashName, DateTime? AttemptedAt);
}
