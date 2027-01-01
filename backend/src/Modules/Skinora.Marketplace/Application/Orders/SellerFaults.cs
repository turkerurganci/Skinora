using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Application.Settings;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 (⚠ GÜVENLİK) — the seller's events and the sales ban they add up to (02 §24.6,
/// 06 §9.10). Called by <see cref="OrderClosings"/>, which does what follows from a ban.
/// </summary>
/// <remarks>
/// Runs in the caller's transaction, with the seller's account row locked: two closings at
/// once cannot both miss the event that completes the count.
/// </remarks>
public sealed class SellerFaults
{
    private const string WindowKey = "marketplace.seller_ban_window_days";
    private const string EventsKey = "marketplace.seller_ban_event_count";
    private const string BuyersKey = "marketplace.seller_ban_distinct_buyers";
    private const string HoursKey = "marketplace.seller_ban_hours";
    private static readonly string[] Keys = [WindowKey, EventsKey, BuyersKey, HoursKey];

    private readonly AppDbContext _db;

    public SellerFaults(AppDbContext db) => _db = db;

    /// <summary>
    /// Decides, without writing anything, what the event does: nothing when it belongs to a
    /// period that has one already (one absence, and one time of having a private inventory,
    /// count once however many orders they end); otherwise it counts and may start a ban.
    /// </summary>
    public async Task<Plan> PlanAsync(
        Guid sellerId, Guid buyerId, Guid orderId, MarketplaceSellerFaultKind kind, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var account = await Account(sellerId).AsNoTracking()
            .Select(a => new
            {
                a.NoResponseSince,
                a.NoResponsePeriodId,
                a.InventoryPrivateSince,
                a.InventoryPrivatePeriodId,
                a.SalesFaultsCountedFrom,
            })
            .SingleAsync(cancellationToken);
        // A private inventory's period may have been opened already by the read that found it (T191).
        var running = kind switch
        {
            MarketplaceSellerFaultKind.NO_RESPONSE when account.NoResponseSince is not null => account.NoResponsePeriodId,
            MarketplaceSellerFaultKind.INVENTORY_PRIVATE when account.InventoryPrivateSince is not null =>
                account.InventoryPrivatePeriodId,
            _ => null,
        };
        var plan = new Plan(sellerId, buyerId, orderId, kind, nowUtc, running, PeriodBegins: false, Counts: false, null);
        if (running is null && plan.HasPeriod) plan = plan with { PeriodId = Guid.NewGuid(), PeriodBegins = true };
        else if (running is not null && await _db.Set<MarketplaceSellerFault>().AnyAsync(
                     f => f.SellerId == sellerId && f.PeriodId == running, cancellationToken))
            return plan;

        return plan with
        {
            Counts = true,
            BannedUntil = await FindBanAsync(sellerId, buyerId, account.SalesFaultsCountedFrom, nowUtc, cancellationToken),
        };
    }

    /// <summary>Writes what <see cref="PlanAsync"/> decided in the same transaction.</summary>
    public async Task WriteAsync(Plan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.PeriodBegins && plan.Kind == MarketplaceSellerFaultKind.NO_RESPONSE)
            await Account(plan.SellerId).ExecuteUpdateAsync(s => s
                .SetProperty(a => a.NoResponseSince, plan.At)
                .SetProperty(a => a.NoResponsePeriodId, plan.PeriodId)
                .SetProperty(a => a.UpdatedAt, plan.At), cancellationToken);
        else if (plan.PeriodBegins)
            await Account(plan.SellerId).ExecuteUpdateAsync(s => s
                .SetProperty(a => a.InventoryPrivateSince, plan.At)
                .SetProperty(a => a.InventoryPrivatePeriodId, plan.PeriodId)
                .SetProperty(a => a.UpdatedAt, plan.At), cancellationToken);
        if (!plan.Counts) return;

        _db.Set<MarketplaceSellerFault>().Add(new MarketplaceSellerFault
        {
            Id = Guid.NewGuid(),
            SellerId = plan.SellerId,
            BuyerId = plan.BuyerId,
            OrderId = plan.OrderId,
            Kind = plan.Kind,
            PeriodId = plan.PeriodId,
            OccurredAt = plan.At,
        });
        await _db.SaveChangesAsync(cancellationToken);
        if (plan.BannedUntil is { } until)
            await Account(plan.SellerId).ExecuteUpdateAsync(s => s
                .SetProperty(a => a.SalesBannedUntil, until)
                .SetProperty(a => a.SalesFaultsCountedFrom, until)
                .SetProperty(a => a.UpdatedAt, plan.At), cancellationToken);
    }

    /// <returns>The end of the ban that begins with one more event now; otherwise null.</returns>
    private async Task<DateTime?> FindBanAsync(
        Guid sellerId, Guid buyerId, DateTime? countedFrom, DateTime nowUtc, CancellationToken cancellationToken)
    {
        // 06 §3.36. While a ban runs countedFrom is its end, so nothing counts, not even this
        // event, and the ban is not made longer; after it the count starts from zero.
        if (countedFrom >= nowUtc) return null;
        var stored = await _db.Set<SystemSetting>().AsNoTracking()
            .Where(s => Keys.Contains(s.Key) && s.IsConfigured)
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
        var since = nowUtc.AddDays(-MarketplaceSettings.ReadInt(stored, WindowKey));
        if (countedFrom > since) since = countedFrom.Value;
        var buyers = await _db.Set<MarketplaceSellerFault>().AsNoTracking()
            .Where(f => f.SellerId == sellerId && f.OccurredAt > since)
            .Select(f => f.BuyerId)
            .ToListAsync(cancellationToken);
        buyers.Add(buyerId);
        return buyers.Count < MarketplaceSettings.ReadInt(stored, EventsKey)
            || buyers.Distinct().Count() < MarketplaceSettings.ReadInt(stored, BuyersKey)
                ? null
                : nowUtc.AddHours(MarketplaceSettings.ReadInt(stored, HoursKey));
    }

    private IQueryable<MarketplaceAccount> Account(Guid sellerId) =>
        _db.Set<MarketplaceAccount>().Where(a => a.UserId == sellerId);

    /// <param name="PeriodBegins">The seller's listings are hidden by this event's period from now on.</param>
    /// <param name="Counts">False: the period has its event already.</param>
    /// <param name="BannedUntil">Set when this event starts a sales ban.</param>
    public sealed record Plan(
        Guid SellerId, Guid BuyerId, Guid OrderId, MarketplaceSellerFaultKind Kind, DateTime At,
        Guid? PeriodId, bool PeriodBegins, bool Counts, DateTime? BannedUntil)
    {
        internal bool HasPeriod =>
            Kind is MarketplaceSellerFaultKind.NO_RESPONSE or MarketplaceSellerFaultKind.INVENTORY_PRIVATE;

        /// <summary>Nothing of the seller's can be ordered afterwards.</summary>
        public bool HidesSeller => HasPeriod || BannedUntil is not null;
    }
}
