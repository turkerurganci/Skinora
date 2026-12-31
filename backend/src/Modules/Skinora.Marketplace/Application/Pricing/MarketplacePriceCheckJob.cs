using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Application.Settings;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.SteamMarket;
using Skinora.Transactions.Application.Settlement;

namespace Skinora.Marketplace.Application.Pricing;

/// <summary>
/// T188 (05 §12.8, 08 §11.9) — reads the missing and old Steam prices of the
/// marketplace's products, at most <see cref="SteamPriceRules.RequestsPerMinute"/> a
/// minute: first what a seller is looking at, then listings waiting for the price
/// check, then the product tried longest ago. The last two use at most
/// <see cref="SteamPriceRules.UnviewedRequestsPerMinute"/> of it. After every second
/// block one request ignores this order (<see cref="SteamPriceGate.LongestUntriedFirst"/>).
/// Then it compares the waiting listings with the prices there are
/// (<see cref="IListingPriceCheck"/>, T192).
/// </summary>
/// <remarks>
/// <para>
/// The reading writes only <see cref="MarketplaceProduct"/>. <c>ItemPriceCache</c> is neither read
/// nor written: a price there would switch the P2P price check on (05 §12.2).
/// </para>
/// <para>
/// <b>State is in the database.</b> A product is stamped
/// (<see cref="MarketplaceProduct.SteamPriceAttemptedAt"/>) before its request
/// leaves, so a run that dies does not repeat it at once, and the stamps of the last
/// minute are the rate — also after a restart and for another instance. Runs do not
/// overlap (<see cref="SkipWhenRunningAttribute"/>); if two ever did, the conditional
/// stamp still keeps them off the same product, and the count after the stamp keeps
/// them together within the rate.
/// </para>
/// <para>
/// A failed read leaves the old price and its date alone: it ages out by itself
/// (<see cref="SteamPriceRules.UsablePrice"/>). A 429 says nothing about the product,
/// so it gets its turn back (<see cref="SteamPriceTurns.Return"/>), once.
/// </para>
/// </remarks>
public sealed class MarketplacePriceCheckJob
{
    public const string RecurringJobId = "marketplace-price-check";

    /// <summary>
    /// Six times a minute: a run sends what the last 60 seconds leave room for. With
    /// one run a minute, a tick that came a few seconds early found the previous
    /// requests still counted and sent nothing for a whole minute.
    /// </summary>
    public const string Cron = "*/10 * * * * *";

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
    private readonly SteamPriceTurns _turns;
    private readonly ISteamMarketPriceClient _steam;
    private readonly SteamPriceGate _gate;
    private readonly ViewedProducts _viewed;
    private readonly IBackgroundJobScheduler _scheduler;
    private readonly IListingPriceCheck _listings;
    private readonly TimeProvider _clock;
    private readonly ILogger<MarketplacePriceCheckJob> _logger;

    public MarketplacePriceCheckJob(
        AppDbContext db,
        SteamPriceTurns turns,
        [FromKeyedServices(PricingRegistration.SteamClientName)] ISteamMarketPriceClient steam,
        SteamPriceGate gate,
        ViewedProducts viewed,
        IBackgroundJobScheduler scheduler,
        IListingPriceCheck listings,
        TimeProvider clock,
        ILogger<MarketplacePriceCheckJob> logger)
    {
        _db = db;
        _turns = turns;
        _steam = steam;
        _gate = gate;
        _viewed = viewed;
        _scheduler = scheduler;
        _listings = listings;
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
        await ReadPricesAsync(cancellationToken);
        // Every run, not only one that read a price: a listing may wait for a price that
        // was already there, and one that could not be checked gets its next turn here.
        if (await IsOnAsync(cancellationToken)) await _listings.RunAsync(cancellationToken);
    }

    private async Task ReadPricesAsync(CancellationToken cancellationToken)
    {
        var failures = 0;
        for (var sent = 0; sent < SteamPriceRules.RequestsPerMinute && failures < FailuresPerRun; sent++)
        {
            // Asked again before every request: switching the source off, a block and
            // a newly viewed product all take effect inside a run.
            if (await ClaimNextAsync(cancellationToken) is not { } product) return;
            if (await ReadPriceAsync(product, cancellationToken)) continue;
            failures++;
            _gate.Failed();
        }
    }

    /// <summary>The next product, already stamped; null when no request may leave now.</summary>
    private async Task<ProductToRead?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        while (await IsOnAsync(cancellationToken))
        {
            var now = UtcNow();
            var viewed = _viewed.Current();
            var sent = await CountSentAsync(now, cancellationToken);
            var viewedOnly = sent >= SteamPriceRules.UnviewedRequestsPerMinute || _gate.IsResting;
            if (sent >= SteamPriceRules.RequestsPerMinute || (viewedOnly && viewed.Count == 0)) return null;

            var longestUntried = !viewedOnly && _gate.LongestUntriedFirst;
            if (await FindNextAsync(now, viewed, viewedOnly, longestUntried, cancellationToken) is not { } next)
                return null;
            if (!_gate.TryEnter()) return null;
            if (!await _turns.StampAsync(next.Id, next.AttemptedAt, now, cancellationToken)) continue;

            // Counted again with the own stamp in: of two runs that got here together,
            // the one that goes over the limit sees both.
            var limit = viewed.Contains(next.Id)
                ? SteamPriceRules.RequestsPerMinute
                : SteamPriceRules.UnviewedRequestsPerMinute;
            if (await CountSentAsync(now, cancellationToken) <= limit)
                return next with { StampedAt = now, IsLongestUntried = longestUntried };
            await _turns.StampAsync(next.Id, now, next.AttemptedAt, cancellationToken);
            return null;
        }
        return null;
    }

    /// <summary>Requests of the last 60 seconds, by every instance.</summary>
    private Task<int> CountSentAsync(DateTime now, CancellationToken cancellationToken)
    {
        var minuteAgo = now.AddMinutes(-1);
        return _db.Set<MarketplaceProduct>().CountAsync(p => p.SteamPriceAttemptedAt > minuteAgo, cancellationToken);
    }

    private Task<ProductToRead?> FindNextAsync(
        DateTime now, List<Guid> viewed, bool viewedOnly, bool longestUntried, CancellationToken cancellationToken)
    {
        var oldPrice = now - SteamPriceRules.RefreshAfter;
        var retry = now - SteamPriceRules.RetryAfter;
        var retryViewed = now - SteamPriceRules.RetryViewedAfter;

        var askable = _db.Set<MarketplaceProduct>()
            .AsNoTracking()
            .Where(p => !viewedOnly || viewed.Contains(p.Id))
            .Where(p => p.SteamPriceFetchedAt == null || p.SteamPriceFetchedAt < oldPrice)
            .Where(p => p.SteamPriceAttemptedAt == null || p.SteamPriceAttemptedAt < retry
                || (viewed.Contains(p.Id) && p.SteamPriceAttemptedAt < retryViewed));

        // A name that has just met a 429 and stands in its old place is no way out of the block.
        var refused = longestUntried ? _gate.TurnGivenBack : [];
        var ordered = longestUntried
            ? askable.OrderBy(p => refused.Contains(p.Id) ? 1 : 0)
            : askable.OrderBy(p => viewed.Contains(p.Id) ? 0
                : _db.Set<MarketplaceListing>().Any(l => l.ProductId == p.Id
                    && l.Status != MarketplaceListingStatus.CLOSED
                    && (l.PriceCheckedPrice == null || l.PriceCheckedPrice != l.Price)) ? 1 : 2);

        return ordered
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
            if (ex is SteamMarketRateLimitedException) ReturnTurn(product);
            else if (product.IsLongestUntried) _gate.LongestUntriedAsked();
            return false;
        }

        _gate.Answered(product.Id);
        if (product.IsLongestUntried) _gate.LongestUntriedAsked();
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

    /// <summary>
    /// The first 429 costs the product nothing: once the block is over it stands where it
    /// stood, and is still "viewed" if a seller was looking. At the second one it keeps
    /// the stamp and steps aside like any product without a price
    /// (<see cref="SteamPriceRules.RetryAfter"/>): a name that Steam always refuses must
    /// not stop all prices.
    /// </summary>
    private void ReturnTurn(ProductToRead product)
    {
        if (!_gate.GivesTurnBack(product.Id)) return;
        _viewed.KeepUntil(product.Id, _gate.BlockedUntil);

        var (id, stampTicks, turnTicks) = (product.Id, product.StampedAt.Ticks, product.AttemptedAt?.Ticks);
        try
        {
            _scheduler.Schedule<SteamPriceTurns>(
                turns => turns.Return(id, stampTicks, turnTicks), SteamPriceTurns.ReturnsAfter);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Marketplace product {ProductId} keeps the stamp of a blocked request.", id);
        }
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

    /// <param name="AttemptedAt">The stamp before this request.</param>
    private sealed record ProductToRead(Guid Id, string MarketHashName, DateTime? AttemptedAt)
    {
        /// <summary>The stamp of this request.</summary>
        public DateTime StampedAt { get; init; }

        /// <summary>Chosen by <see cref="SteamPriceGate.LongestUntriedFirst"/>.</summary>
        public bool IsLongestUntried { get; init; }
    }
}
