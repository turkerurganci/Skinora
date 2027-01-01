using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Application.Settings;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Calculations;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Marketplace.Application.Administration;

/// <summary>
/// T192 — too much sold in a short time (02 §24.4, 06 §9.10). "Buy" asks before it
/// writes an order; the seller, not a listing, then goes to review.
/// </summary>
public interface ISellerVolumeRule
{
    /// <summary>
    /// Counts both channels and, over a threshold, opens the seller review: the listings
    /// are hidden and the events are staged in the caller's transaction. The caller holds
    /// the seller's account lock (05 §12.5), writes no order when the answer is true, and
    /// <b>commits</b> all the same: the review is in that transaction.
    /// </summary>
    /// <returns>True when the seller is under review, also when an earlier review is why.</returns>
    /// <remarks>The orders that wait for the seller close in the same transaction (<c>SELLER_UNDER_REVIEW</c>, T194).</remarks>
    Task<bool> StopSellerOverLimitAsync(Guid sellerId, DateTime nowUtc, CancellationToken cancellationToken);

    /// <summary>The thresholds and the period, from the settings.</summary>
    Task<VolumeLimits> ReadLimitsAsync(CancellationToken cancellationToken);

    /// <summary>What the seller sold from <paramref name="since"/> on, both ends included.</summary>
    /// <param name="until">Null = no end.</param>
    Task<SellerVolume> MeasureAsync(
        Guid sellerId, DateTime since, DateTime? until, CancellationToken cancellationToken);
}

/// <param name="PeriodHours">Also how long an approved seller is not asked again.</param>
public sealed record VolumeLimits(int Count, decimal Amount, int PeriodHours);

public sealed record SellerVolume(int P2PCount, decimal P2PAmount, int MarketCount, decimal MarketAmount)
{
    public int Count => P2PCount + MarketCount;
    public decimal Amount => P2PAmount + MarketAmount;
}

/// <inheritdoc cref="ISellerVolumeRule"/>
public sealed class SellerVolumeRule : ISellerVolumeRule
{
    private const string CountKey = "marketplace.high_volume_order_count";
    private const string AmountKey = "marketplace.high_volume_amount_usdt";
    private const string PeriodKey = "marketplace.high_volume_period_hours";
    private static readonly string[] Keys = [CountKey, AmountKey, PeriodKey];

    private readonly AppDbContext _db;
    private readonly IOutboxService _outbox;
    private readonly ListingsHiddenNotices _notices;
    private readonly OrderClosings _closings;

    public SellerVolumeRule(
        AppDbContext db, IOutboxService outbox, ListingsHiddenNotices notices, OrderClosings closings)
    {
        _db = db;
        _outbox = outbox;
        _notices = notices;
        _closings = closings;
    }

    public async Task<bool> StopSellerOverLimitAsync(
        Guid sellerId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The volume rule runs inside the transaction that holds the account lock.");

        var account = await _db.Set<MarketplaceAccount>().AsNoTracking()
            .Where(a => a.UserId == sellerId)
            .Select(a => new { a.ActiveSellerReviewId, a.VolumeRuleExemptUntil })
            .SingleAsync(cancellationToken);
        if (account.ActiveSellerReviewId is not null) return true;
        if (account.VolumeRuleExemptUntil > nowUtc) return false;

        var limits = await ReadLimitsAsync(cancellationToken);
        var volume = await MeasureAsync(sellerId, nowUtc.AddHours(-limits.PeriodHours), null, cancellationToken);
        // P2P's rule: over the threshold, not on it; the sale being made is not counted.
        if (!FraudDetectionCalculator.IsHighVolume(volume.Count, volume.Amount, limits.Count, limits.Amount))
            return false;

        var review = new MarketplaceReview
        {
            Id = Guid.NewGuid(),
            SellerId = sellerId,
            Reasons = MarketplaceReviewReason.HIGH_VOLUME,
            Status = MarketplaceReviewStatus.PENDING,
            VolumeCountAtOpen = volume.Count,
            VolumeAmountAtOpen = volume.Amount,
        };
        _db.Set<MarketplaceReview>().Add(review);
        await _outbox.PublishAsync(
            new MarketplaceReviewOpenedEvent(
                Guid.NewGuid(), review.Id, null, sellerId, null, review.Reasons, nowUtc),
            cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        await _db.Set<MarketplaceAccount>()
            .Where(a => a.UserId == sellerId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.ActiveSellerReviewId, review.Id)
                .SetProperty(a => a.UpdatedAt, nowUtc), cancellationToken);
        // The stamp is written: their listings come back hidden. The seller is told after
        // that, also when all the listings were reserved.
        await _closings.CloseAllOfSellerAsync(
            sellerId, MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW, nowUtc, cancellationToken);
        await _notices.AnnounceAsync(
            sellerId, MarketplaceListingsHiddenReason.SELLER_REVIEW, null, nowUtc, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<VolumeLimits> ReadLimitsAsync(CancellationToken cancellationToken)
    {
        var stored = await _db.Set<SystemSetting>().AsNoTracking()
            .Where(s => Keys.Contains(s.Key) && s.IsConfigured)
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
        return new VolumeLimits(
            MarketplaceSettings.ReadInt(stored, CountKey),
            MarketplaceSettings.ReadNumber(stored, AmountKey),
            MarketplaceSettings.ReadInt(stored, PeriodKey));
    }

    public async Task<SellerVolume> MeasureAsync(
        Guid sellerId, DateTime since, DateTime? until, CancellationToken cancellationToken)
    {
        // 06 §9.10 — P2P as FraudPreCheckService counts it: every transaction opened in the
        // window. From the marketplace only what was paid in it, so strangers who do not pay
        // cannot send a seller to review. Never a copy of the P2P decision (05 §12.2 row 6).
        var channels = await _db.Set<Transaction>().AsNoTracking()
            .Where(t => t.SellerId == sellerId && !t.IsDeleted
                && (t.Channel == TransactionChannel.P2P
                        && t.CreatedAt >= since && (until == null || t.CreatedAt <= until)
                    || t.Channel == TransactionChannel.MARKETPLACE
                        && t.PaymentReceivedAt >= since && (until == null || t.PaymentReceivedAt <= until)))
            .GroupBy(t => t.Channel)
            .Select(g => new { Channel = g.Key, Count = g.Count(), Amount = g.Sum(t => t.TotalAmount) })
            .ToListAsync(cancellationToken);
        var p2p = channels.SingleOrDefault(c => c.Channel == TransactionChannel.P2P);
        var market = channels.SingleOrDefault(c => c.Channel == TransactionChannel.MARKETPLACE);
        return new SellerVolume(p2p?.Count ?? 0, p2p?.Amount ?? 0m, market?.Count ?? 0, market?.Amount ?? 0m);
    }
}
