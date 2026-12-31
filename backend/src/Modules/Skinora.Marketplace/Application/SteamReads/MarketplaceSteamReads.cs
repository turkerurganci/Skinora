using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Application.Settings;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Persistence;
using Skinora.Shared.Steam;
using Skinora.Transactions.Application.Steam;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.SteamReads;

/// <inheritdoc cref="IMarketplaceSteamReads"/>
public sealed class MarketplaceSteamReads : IMarketplaceSteamReads
{
    /// <summary>Clean samples that make "may trade" (08 §2.2a).</summary>
    public const int RequiredSamples = 3;

    private const string ReadsPerMinuteKey = "marketplace.steam_inventory_reads_per_minute";

    /// <summary>The samples just read hold their places in the queue this long.</summary>
    private const int QueueWindowSeconds = 60;

    /// <summary>Places nobody used come free this long after they were reserved (08 §11.2).</summary>
    private const int ReservationSeconds = 20;

    /// <summary>
    /// Another request is reading the same buyer right now, or the record that made
    /// samples unnecessary has just ended: the next try can go on at once.
    /// </summary>
    private const int NothingReadRetrySeconds = 5;

    private readonly AppDbContext _db;
    private readonly IReservedSteamReads _steam;
    private readonly IMarketplaceReadMemory _memory;
    private readonly SellerInventoryRefresh _refresh;
    private readonly IMarketplaceSteamReadObserver _observer;
    private readonly TimeProvider _clock;

    public MarketplaceSteamReads(
        AppDbContext db,
        IReservedSteamReads steam,
        IMarketplaceReadMemory memory,
        SellerInventoryRefresh refresh,
        IMarketplaceSteamReadObserver observer,
        TimeProvider clock)
    {
        _db = db;
        _steam = steam;
        _memory = memory;
        _refresh = refresh;
        _observer = observer;
        _clock = clock;
    }

    public Task<MarketRead<SellerInventory>> ReadForSellingAsync(
        Guid sellerId, bool fresh, CancellationToken cancellationToken) =>
        ObservedAsync("publish", async () =>
        {
            if (await GetLimitPerMinuteAsync(cancellationToken) is not { } limit)
                return MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.Closed);

            if (!fresh && await _memory.GetInventoryAsync(sellerId) is { } stored)
                return MarketRead<SellerInventory>.Of(
                    SellerInventory.Read(stored.Items, stored.ReadAt, stored.IsComplete));

            return await ReadSellerAsync(
                sellerId, SteamReadClass.MARKET_PUBLISH, limit, counted: true, cancellationToken);
        });

    public Task<MarketRead<SellerInventory>> ReadForScanAsync(Guid sellerId, CancellationToken cancellationToken) =>
        ObservedAsync("scan", async () =>
            await GetLimitPerMinuteAsync(cancellationToken) is { } limit
                ? await ReadSellerAsync(
                    sellerId, SteamReadClass.MARKET_BACKGROUND, limit, counted: false, cancellationToken)
                : MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.Closed));

    public Task<MarketRead<OrderReads>> ReadForPurchaseAsync(
        Guid buyerId, Guid sellerId, CancellationToken cancellationToken) =>
        ObservedAsync("buy", () => ReadOrderAsync(isApproval: false, buyerId, sellerId, cancellationToken));

    public Task<MarketRead<OrderReads>> ReadForApprovalAsync(
        Guid sellerId, Guid buyerId, CancellationToken cancellationToken) =>
        ObservedAsync("approve", () => ReadOrderAsync(isApproval: true, buyerId, sellerId, cancellationToken));

    /// <summary>One read of the seller's inventory, for the seller or the scan.</summary>
    private async Task<MarketRead<SellerInventory>> ReadSellerAsync(
        Guid sellerId, SteamReadClass readClass, int limitPerMinute, bool counted, CancellationToken cancellationToken)
    {
        if (await GetSteamIdAsync(sellerId, cancellationToken) is not { } steamId)
            return MarketRead<SellerInventory>.Of(SellerInventory.Unavailable);

        var allowance = counted
            ? await _memory.TryStartReadsAsync(sellerId, 1, selling: true)
            : ReadAllowance.Uncounted;
        if (!allowance.Allowed)
            return MarketRead<SellerInventory>.Refused(
                MarketReadRefusalReason.LimitReached, allowance.RetryAfterSeconds);

        var place = await ReserveAsync(
            new SteamReadReservationRequest(readClass, steamId, null, 0, limitPerMinute), allowance, cancellationToken);
        return place.Status switch
        {
            SteamReadReservationStatus.Granted => MarketRead<SellerInventory>.Of(
                await RefreshAsync(
                    sellerId, await ReadInventoryAsync(steamId, place.Id, cancellationToken), cancellationToken)),
            SteamReadReservationStatus.Busy =>
                MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.Busy, place.RetryAfterSeconds),
            _ => MarketRead<SellerInventory>.Of(NotRead(place)),
        };
    }

    /// <summary>The buyer's trade check and the seller's inventory, in one reservation (08 §11.2).</summary>
    private async Task<MarketRead<OrderReads>> ReadOrderAsync(
        bool isApproval, Guid buyerId, Guid sellerId, CancellationToken cancellationToken)
    {
        if (await GetLimitPerMinuteAsync(cancellationToken) is not { } limit)
            return MarketRead<OrderReads>.Refused(MarketReadRefusalReason.Closed);
        if (await GetSteamIdAsync(buyerId, cancellationToken) is not { } buyerSteamId
            || await GetSteamIdAsync(sellerId, cancellationToken) is not { } sellerSteamId)
            return Result(SteamAccountLimitedProbeResult.Unavailable, SellerInventory.Unavailable);

        var known = await _memory.GetBuyerTradeAsync(buyerId);
        if (known.IsRestricted)
            return Result(SteamAccountLimitedProbeResult.Limited, SellerInventory.Unavailable);
        var missing = known.IsClear ? 0 : Math.Max(0, RequiredSamples - known.CleanSamples);

        // The seller's own approval is not counted (07 §13.1). A purchase takes
        // what is left of the buyer's six: samples without the inventory still
        // open the order, and one read is enough for a buyer the service knows.
        var allowance = isApproval
            ? ReadAllowance.Uncounted
            : await _memory.TryStartReadsAsync(buyerId, missing + 1, selling: false);
        if (!allowance.Allowed)
            return MarketRead<OrderReads>.Refused(
                MarketReadRefusalReason.LimitReached, allowance.RetryAfterSeconds);

        var mayRead = allowance.Of(missing + 1);

        // Taken before the request, so the record is never trusted too long.
        var askedAt = _clock.GetTimestamp();
        var place = await ReserveAsync(
            new SteamReadReservationRequest(
                isApproval ? SteamReadClass.MARKET_APPROVE : SteamReadClass.MARKET_BUY,
                sellerSteamId, missing > 0 ? buyerSteamId : null, missing, limit,
                isApproval ? null : mayRead),
            allowance, cancellationToken);

        // ⚠ PARA — without samples the buyer is clear only by a record that still
        // holds at the moment it is used.
        bool KnownClear() => missing == 0
            || _clock.GetElapsedTime(askedAt) < TimeSpan.FromSeconds(place.CleanForSeconds);
        int SecondsUntil(int seconds) =>
            Math.Max(1, seconds - (int)_clock.GetElapsedTime(askedAt).TotalSeconds);

        if (place.Status != SteamReadReservationStatus.Granted)
        {
            // Only the inventory had no place: the order may open without it, an
            // approval may not (08 §11.2 "Satın al"ın yeri, "Onayın yeri").
            var clear = KnownClear();
            if (place.Status == SteamReadReservationStatus.Busy && (isApproval || !clear))
                return MarketRead<OrderReads>.Refused(MarketReadRefusalReason.Busy, place.RetryAfterSeconds);
            return Result(
                clear ? SteamAccountLimitedProbeResult.Clear : SteamAccountLimitedProbeResult.Unavailable,
                NotRead(place));
        }

        var reading = place.Inventory
            ? ReadInventoryAsync(sellerSteamId, place.Id, cancellationToken)
            : Task.FromResult(SellerInventory.Unavailable);
        var checking = place.TradeSamples > 0
            ? CheckBuyerAsync(buyerId, buyerSteamId, place, known.CleanSamples, allowance, cancellationToken)
            : Task.FromResult<BuyerCheck?>(null);
        await Task.WhenAll(reading, checking);

        var inventory = await RefreshAsync(sellerId, await reading, cancellationToken);
        var buyer = await checking
            ?? new BuyerCheck(KnownClear() ? SteamAccountLimitedProbeResult.Clear : null, StartedReads: false);
        if (buyer.Trade is null)
        {
            // Every sample the person may still read was read; the queue had room.
            if (buyer.StartedReads && mayRead < missing && place.TradeSamples == mayRead)
                return MarketRead<OrderReads>.Refused(
                    MarketReadRefusalReason.LimitReached, allowance.RetryAfterSeconds);
            return MarketRead<OrderReads>.Refused(
                MarketReadRefusalReason.Busy,
                buyer.StartedReads ? SecondsUntil(QueueWindowSeconds) : NothingReadRetrySeconds);
        }
        if (isApproval && !place.Inventory && buyer.Trade == SteamAccountLimitedProbeResult.Clear)
            return MarketRead<OrderReads>.Refused(
                MarketReadRefusalReason.Busy,
                SecondsUntil(buyer.StartedReads ? QueueWindowSeconds : ReservationSeconds));
        return Result(buyer.Trade, inventory);
    }

    /// <summary>
    /// Takes the places and gives back every counted read that got none. A request
    /// cancelled up to here has read nothing, so all of them go back; cancelled
    /// later, Steam may have been asked and what was counted stays.
    /// </summary>
    private async Task<SteamReadReservation> ReserveAsync(
        SteamReadReservationRequest request, ReadAllowance allowance, CancellationToken cancellationToken)
    {
        try
        {
            var place = await _steam.ReserveAsync(request, cancellationToken);
            // From the end; samples that turn out not to be read go back from the start.
            await _memory.ReturnReadsAsync(allowance, (place.TradeSamples + (place.Inventory ? 1 : 0))..);
            cancellationToken.ThrowIfCancellationRequested();
            return place;
        }
        catch (OperationCanceledException)
        {
            await _memory.ReturnReadsAsync(allowance, ..);
            throw;
        }
    }

    /// <param name="Trade">Null while samples are still missing.</param>
    /// <param name="StartedReads">Samples were read for this request, so their places stay used.</param>
    private sealed record BuyerCheck(SteamAccountLimitedProbeResult? Trade, bool StartedReads);

    /// <summary>
    /// ⚠ PARA — "clear" needs three samples that were each really read. The
    /// samples are stored as soon as they are here, whatever happens to the rest
    /// of the request.
    /// </summary>
    private async Task<BuyerCheck?> CheckBuyerAsync(
        Guid buyerId, string buyerSteamId, SteamReadReservation place, int knownSamples,
        ReadAllowance allowance, CancellationToken cancellationToken)
    {
        var check = await _steam.ReadTradeSamplesAsync(
            buyerSteamId, place.Id, place.TradeSamples, cancellationToken);
        await _memory.ReturnReadsAsync(
            allowance, ..(check.StartedReads ? check.UnreadSamples : place.TradeSamples));

        if (check.Status == ReservedTradeCheckStatus.Restricted)
        {
            await _memory.RememberRestrictedAsync(buyerId);
            return new BuyerCheck(SteamAccountLimitedProbeResult.Limited, check.StartedReads);
        }

        // The Steam service keeps that record itself; storing it again would
        // stretch its 24 hours.
        if (check.KnownClean)
            return new BuyerCheck(SteamAccountLimitedProbeResult.Clear, check.StartedReads);

        // Also asked with 0 new samples: the request this one joined may have
        // stored its own by now.
        var samples = await _memory.AddCleanSamplesAsync(buyerId, check.CleanSamples)
            ?? knownSamples + check.CleanSamples;
        if (samples >= RequiredSamples)
        {
            await _memory.RememberClearAsync(buyerId);
            return new BuyerCheck(SteamAccountLimitedProbeResult.Clear, check.StartedReads);
        }
        return new BuyerCheck(
            check.Status == ReservedTradeCheckStatus.Clean ? null : SteamAccountLimitedProbeResult.Unavailable,
            check.StartedReads);
    }

    private async Task<SellerInventory> ReadInventoryAsync(
        string steamId, Guid reservationId, CancellationToken cancellationToken)
    {
        var readAt = _clock.GetUtcNow().UtcDateTime;
        var read = await _steam.ReadInventoryAsync(steamId, reservationId, cancellationToken);
        return read.Status switch
        {
            ReservedInventoryStatus.Read => SellerInventory.Read(read.Items, readAt, read.IsComplete),
            ReservedInventoryStatus.Private => SellerInventory.Private(readAt),
            ReservedInventoryStatus.NoInventory => SellerInventory.NoInventory(readAt),
            ReservedInventoryStatus.Blocked => SellerInventory.Blocked(read.RetryAfterSeconds),
            _ => SellerInventory.Unavailable,
        };
    }

    /// <summary>A definite answer reaches the listings and the stored read; any other changes nothing.</summary>
    private async Task<SellerInventory> RefreshAsync(
        Guid sellerId, SellerInventory inventory, CancellationToken cancellationToken)
    {
        if (inventory.ReadAt is not { } readAt
            || !await _refresh.ApplyAsync(sellerId, inventory, cancellationToken))
            return inventory;

        if (inventory.Status == SellerInventoryStatus.Read)
            await _memory.StoreInventoryAsync(
                sellerId, new StoredInventory(readAt, inventory.Items, inventory.IsComplete));
        else
            await _memory.ForgetInventoryAsync(sellerId, readAt);
        return inventory;
    }

    private static SellerInventory NotRead(SteamReadReservation place) =>
        place.Status == SteamReadReservationStatus.Blocked
            ? SellerInventory.Blocked(place.RetryAfterSeconds)
            : SellerInventory.Unavailable;

    private static MarketRead<OrderReads> Result(SteamAccountLimitedProbeResult trade, SellerInventory inventory) =>
        MarketRead<OrderReads>.Of(new OrderReads(trade, inventory));

    /// <summary>The marketplace's Steam limit; null while the marketplace is closed.</summary>
    private async Task<int?> GetLimitPerMinuteAsync(CancellationToken cancellationToken)
    {
        if (_db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Steam is read before the database transaction opens (05 §12.4).");

        var stored = await _db.Set<SystemSetting>()
            .AsNoTracking()
            .Where(s => s.IsConfigured && (s.Key == MarketplaceSettings.EnabledKey || s.Key == ReadsPerMinuteKey))
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
        return MarketplaceSettings.ReadFlag(stored, MarketplaceSettings.EnabledKey)
            ? MarketplaceSettings.ReadInt(stored, ReadsPerMinuteKey)
            : null;
    }

    private async Task<string?> GetSteamIdAsync(Guid userId, CancellationToken cancellationToken)
    {
        var steamId = await _db.Set<User>()
            .Where(u => u.Id == userId)
            .Select(u => u.SteamId)
            .FirstOrDefaultAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(steamId) ? null : steamId;
    }

    private async Task<MarketRead<T>> ObservedAsync<T>(string operation, Func<Task<MarketRead<T>>> run) where T : class
    {
        var read = await run();
        _observer.Observed(operation, read.Refusal is { } refusal
            ? refusal.Reason switch
            {
                MarketReadRefusalReason.Closed => "closed",
                MarketReadRefusalReason.Busy => "busy",
                _ => "limit_reached",
            }
            : read.Value switch
            {
                OrderReads { BuyerTrade.Available: false } => "buyer_unavailable",
                OrderReads { BuyerTrade.IsLimited: true } => "buyer_restricted",
                OrderReads order => Word(order.Inventory),
                SellerInventory inventory => Word(inventory),
                _ => "unknown",
            });
        return read;

        static string Word(SellerInventory inventory) => inventory.Status switch
        {
            SellerInventoryStatus.Read => inventory.IsComplete ? "read" : "read_not_complete",
            SellerInventoryStatus.Private => "private",
            SellerInventoryStatus.NoInventory => "no_inventory",
            _ => "unavailable",
        };
    }
}
