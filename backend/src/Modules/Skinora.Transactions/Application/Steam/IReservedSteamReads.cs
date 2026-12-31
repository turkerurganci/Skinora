namespace Skinora.Transactions.Application.Steam;

/// <summary>
/// T186 — Steam reads whose place in the anonymous queue is taken before they
/// start (08 §11.2). P2P does not use it: its reads carry no class and wait in
/// the queue (<see cref="ISteamInventoryReader"/>). Implemented in Skinora.Steam.
/// </summary>
/// <remarks>
/// Never throws for a bad answer: whatever cannot be recognised exactly is
/// "unavailable", so a passing fault is never taken for "item gone" or
/// "inventory private". Throws only when the caller cancels.
/// </remarks>
public interface IReservedSteamReads
{
    Task<SteamReadReservation> ReserveAsync(
        SteamReadReservationRequest request, CancellationToken cancellationToken);

    /// <summary>The public inventory, always live.</summary>
    Task<ReservedInventoryRead> ReadInventoryAsync(
        string steamId64, Guid reservationId, CancellationToken cancellationToken);

    /// <summary>The account's trade restriction, sampled as often as the reservation granted.</summary>
    /// <param name="grantedSamples"><see cref="SteamReadReservation.TradeSamples"/>.</param>
    Task<ReservedTradeCheck> ReadTradeSamplesAsync(
        string steamId64, Guid reservationId, int grantedSamples, CancellationToken cancellationToken);
}

/// <summary>Who reads; the Steam service orders and limits by it. Named as on the wire.</summary>
public enum SteamReadClass
{
    MARKET_APPROVE,
    MARKET_BUY,
    MARKET_PUBLISH,
    MARKET_BACKGROUND,
}

/// <param name="InventorySteamId">Whose inventory will be read; null for none.</param>
/// <param name="TradeCheckSteamId">Whose trade restriction will be sampled; null for none.</param>
/// <param name="TradeSamples">0–3.</param>
/// <param name="MarketLimitPerMinute">The admin setting; the service keeps no copy of it.</param>
/// <param name="MaxReads">The most that may be read, samples and inventory together (samples first); null for no such limit.</param>
public sealed record SteamReadReservationRequest(
    SteamReadClass Class,
    string? InventorySteamId,
    string? TradeCheckSteamId,
    int TradeSamples,
    int MarketLimitPerMinute,
    int? MaxReads = null);

public enum SteamReadReservationStatus
{
    /// <summary>At least a part was granted.</summary>
    Granted,

    /// <summary>No place right now. Steam was not asked.</summary>
    Busy,

    /// <summary>Steam has blocked reads (429); the block window is running.</summary>
    Blocked,

    /// <summary>The Steam service gave no usable answer.</summary>
    Unavailable,
}

/// <param name="RetryAfterSeconds">Set for <c>Busy</c> and <c>Blocked</c>; otherwise 0.</param>
/// <param name="CleanForSeconds">
/// ⚠ PARA — above 0: the service's 24-hour record says the trade-check account is
/// clean, so it was given no samples. The record holds this much longer, counted
/// from the request; after that it says nothing. Set for <c>Granted</c>,
/// <c>Busy</c> and <c>Blocked</c>.
/// </param>
public sealed record SteamReadReservation(
    SteamReadReservationStatus Status,
    Guid Id,
    bool Inventory,
    int TradeSamples,
    int RetryAfterSeconds,
    int CleanForSeconds = 0)
{
    public static readonly SteamReadReservation Unavailable = Refused(SteamReadReservationStatus.Unavailable, 0);

    public static SteamReadReservation Refused(
        SteamReadReservationStatus status, int retryAfterSeconds, int cleanForSeconds = 0) =>
        new(status, Guid.Empty, false, 0, retryAfterSeconds, cleanForSeconds);
}

public enum ReservedInventoryStatus
{
    /// <summary>
    /// A list. Only a <see cref="ReservedInventoryRead.IsComplete"/> one (it may be
    /// empty) shows that an item is missing.
    /// </summary>
    Read,
    Private,

    /// <summary>The account has no CS2 inventory (Steam's 401).</summary>
    NoInventory,

    /// <summary>Not read, because Steam blocks reads (429).</summary>
    Blocked,

    /// <summary>Not read; says nothing about the inventory.</summary>
    Unavailable,
}

/// <param name="RetryAfterSeconds">Set for <c>Blocked</c>; otherwise 0.</param>
/// <param name="IsComplete">
/// The Steam service said that the list is whole. False also when it did not say:
/// Steam states more items than it sends for some inventories (08 §11.2).
/// </param>
public sealed record ReservedInventoryRead(
    ReservedInventoryStatus Status, IReadOnlyList<InventoryItemSnapshot> Items, int RetryAfterSeconds,
    bool IsComplete = false)
{
    public static readonly ReservedInventoryRead Private = new(ReservedInventoryStatus.Private, [], 0);
    public static readonly ReservedInventoryRead NoInventory = new(ReservedInventoryStatus.NoInventory, [], 0);
    public static readonly ReservedInventoryRead Unavailable = new(ReservedInventoryStatus.Unavailable, [], 0);
}

public enum ReservedTradeCheckStatus
{
    /// <summary>No restriction seen in <see cref="ReservedTradeCheck.CleanSamples"/> samples.</summary>
    Clean,

    /// <summary>The account cannot trade. One sample is enough for this answer.</summary>
    Restricted,
    Blocked,
    Unavailable,
}

/// <param name="CleanSamples">
/// ⚠ PARA — clean samples THIS call read. "Clean" means "may trade" only when
/// three of them are together; adding them up is the caller's job. A failed
/// check still carries the samples read before the failure.
/// </param>
/// <param name="KnownClean">The Steam service has a complete check from the last 24 hours.</param>
/// <param name="StartedReads">False when no request was made for this call: it joined another's, or was answered from the record.</param>
/// <param name="RetryAfterSeconds">Set for <c>Blocked</c>; otherwise 0.</param>
/// <param name="UnreadSamples">
/// Granted samples that surely never went out because this call's check stopped at
/// a failure before them. 0 when the answer does not say how far it came.
/// </param>
public sealed record ReservedTradeCheck(
    ReservedTradeCheckStatus Status, int CleanSamples, bool KnownClean, bool StartedReads, int RetryAfterSeconds,
    int UnreadSamples = 0)
{
    public static readonly ReservedTradeCheck Unavailable =
        new(ReservedTradeCheckStatus.Unavailable, 0, false, true, 0);
}
