using Microsoft.Extensions.Logging;
using Skinora.Shared.BackgroundJobs;

namespace Skinora.Marketplace.Application.Pricing;

/// <summary>T188 — puts the products a seller is looking at first in the price queue (08 §11.9).</summary>
public interface ISteamPriceRequests
{
    /// <summary>
    /// Call with the products shown to the seller whose price is missing or old.
    /// Never waits for Steam. A product asked for the first time starts a run at
    /// once: the price guide gives up after 15 seconds (07 MK7).
    /// </summary>
    void Request(IReadOnlyCollection<Guid> productIds);
}

/// <summary>
/// The products being looked at, in memory: a lost entry only means the product
/// waits for its normal turn.
/// </summary>
public sealed class ViewedProducts
{
    /// <summary>How long one look counts.</summary>
    public static readonly TimeSpan ViewLasts = TimeSpan.FromMinutes(5);

    /// <summary>
    /// A bound for the query that reads the list: 1,000 made it take a second. At most
    /// 50 can be read while a look counts anyway; the rest keep their normal turn.
    /// </summary>
    public const int Capacity = 200;

    private readonly TimeProvider _clock;
    private readonly Dictionary<Guid, DateTimeOffset> _seenAt = [];

    public ViewedProducts(TimeProvider clock) => _clock = clock;

    /// <summary>True when at least one product was not on the list yet.</summary>
    public bool Add(IReadOnlyCollection<Guid> productIds)
    {
        var added = false;
        lock (_seenAt)
        {
            RemoveOld();
            foreach (var id in productIds)
            {
                if (!_seenAt.ContainsKey(id))
                {
                    if (_seenAt.Count >= Capacity) continue;
                    added = true;
                }
                Keep(id, _clock.GetUtcNow());
            }
        }
        return added;
    }

    /// <summary>
    /// Steam blocked the request for this product: the look counts from the end of
    /// the block, so that the product is still first then.
    /// </summary>
    public void KeepUntil(Guid productId, DateTimeOffset blockEnds)
    {
        lock (_seenAt)
        {
            RemoveOld();
            if (_seenAt.ContainsKey(productId)) Keep(productId, blockEnds);
        }
    }

    private void Keep(Guid id, DateTimeOffset at)
    {
        if (!_seenAt.TryGetValue(id, out var seenAt) || seenAt < at) _seenAt[id] = at;
    }

    public List<Guid> Current()
    {
        lock (_seenAt)
        {
            RemoveOld();
            return [.. _seenAt.Keys];
        }
    }

    private void RemoveOld()
    {
        var oldest = _clock.GetUtcNow() - ViewLasts;
        foreach (var (id, seenAt) in _seenAt)
        {
            if (seenAt < oldest) _seenAt.Remove(id);
        }
    }
}

/// <inheritdoc cref="ISteamPriceRequests"/>
public sealed class SteamPriceRequests : ISteamPriceRequests
{
    private readonly ViewedProducts _viewed;
    private readonly IBackgroundJobScheduler _scheduler;
    private readonly ILogger<SteamPriceRequests> _logger;

    public SteamPriceRequests(
        ViewedProducts viewed, IBackgroundJobScheduler scheduler, ILogger<SteamPriceRequests> logger)
    {
        _viewed = viewed;
        _scheduler = scheduler;
        _logger = logger;
    }

    public void Request(IReadOnlyCollection<Guid> productIds)
    {
        if (!_viewed.Add(productIds)) return;
        try
        {
            _scheduler.Enqueue<MarketplacePriceCheckJob>(job => job.Execute());
        }
        catch (Exception ex)
        {
            // The next regular run reads them; the seller's page must not fail over a price.
            _logger.LogWarning(ex, "The marketplace price run could not be queued; the next regular run reads the prices.");
        }
    }
}
