using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Application.Pricing;

/// <summary>
/// 08 §11.9 — the stamp <see cref="MarketplaceProduct.SteamPriceAttemptedAt"/>: the
/// product's turn in the queue and, for a minute, the count of the request that was sent.
/// </summary>
public sealed class SteamPriceTurns
{
    /// <summary>Longer than the minute the stamp is counted in, shorter than the shortest block.</summary>
    public static readonly TimeSpan ReturnsAfter = TimeSpan.FromMinutes(2);

    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;

    public SteamPriceTurns(AppDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    /// <summary>False when the stamp was not <paramref name="from"/> any more.</summary>
    public async Task<bool> StampAsync(
        Guid productId, DateTime? from, DateTime? to, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        return await _db.Set<MarketplaceProduct>()
            .Where(p => p.Id == productId && p.SteamPriceAttemptedAt == from)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.SteamPriceAttemptedAt, to)
                .SetProperty(p => p.UpdatedAt, now), cancellationToken) == 1;
    }

    /// <summary>
    /// Delayed job after a 429: puts the product back where it stood in the queue. Not
    /// at once, because the request that was sent must stay counted. It is a job of its
    /// own so that a restart does not lose it.
    /// </summary>
    /// <param name="stampTicks">The stamp of that request; a later one is left alone.</param>
    /// <param name="turnTicks">The stamp to go back to; null for a product never tried.</param>
    public void Return(Guid productId, long stampTicks, long? turnTicks) =>
        StampAsync(
            productId, new DateTime(stampTicks, DateTimeKind.Utc),
            turnTicks is { } ticks ? new DateTime(ticks, DateTimeKind.Utc) : null,
            CancellationToken.None).GetAwaiter().GetResult();
}
