using Skinora.Shared.Steam;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Marketplace.Application.SteamReads;

/// <summary>
/// T186 — every Steam read the marketplace makes for a user (05 §12.9): the place
/// is taken before the read, one person's reads are limited, and each inventory
/// read refreshes all of the seller's listings.
/// </summary>
/// <remarks>
/// <para>
/// Call it <b>before</b> opening a database transaction: it takes seconds, and it
/// writes the listings in a transaction of its own (it throws when one is open).
/// Read listings and accounts after it, not before.
/// </para>
/// <para>
/// Check <see cref="MarketRead{T}.Refusal"/> first; the value is there only
/// without one. While the marketplace is closed nothing is read.
/// </para>
/// </remarks>
public interface IMarketplaceSteamReads
{
    /// <summary>
    /// Publish, reopen and the seller's own inventory page (MK6, MK8, MK12, MK18).
    /// A read of the last 5 minutes is used if there is one.
    /// </summary>
    /// <param name="fresh">Skips the stored read (MK6 <c>refresh=true</c>, MK18).</param>
    Task<MarketRead<SellerInventory>> ReadForSellingAsync(
        Guid sellerId, bool fresh, CancellationToken cancellationToken);

    /// <summary>
    /// "Buy" (MK19): the buyer's trade restriction and the seller's inventory,
    /// always live. A refusal, or a <see cref="OrderReads.BuyerTrade"/> that is
    /// not clear, opens no order. An inventory that is
    /// <see cref="SellerInventoryStatus.Unavailable"/> does not stop it: approval
    /// reads it again (02 §24.7).
    /// </summary>
    Task<MarketRead<OrderReads>> ReadForPurchaseAsync(
        Guid buyerId, Guid sellerId, CancellationToken cancellationToken);

    /// <summary>
    /// The seller's approval (MK22), always live and outside the per-person limit.
    /// Here the inventory must have been read: no place for it is
    /// <see cref="MarketReadRefusalReason.Busy"/>. The 60 seconds between two
    /// tries on one order are the caller's to keep.
    /// </summary>
    Task<MarketRead<OrderReads>> ReadForApprovalAsync(
        Guid sellerId, Guid buyerId, CancellationToken cancellationToken);

    /// <summary>The background scan of one seller. "Busy" means: skip this round.</summary>
    Task<MarketRead<SellerInventory>> ReadForScanAsync(Guid sellerId, CancellationToken cancellationToken);
}

/// <summary>Either <see cref="Refusal"/> or <see cref="Value"/>.</summary>
public sealed record MarketRead<T> where T : class
{
    private readonly T? _value;

    private MarketRead(MarketReadRefusal? refusal, T? value)
    {
        Refusal = refusal;
        _value = value;
    }

    public MarketReadRefusal? Refusal { get; }

    /// <exception cref="InvalidOperationException">The read was refused.</exception>
    public T Value => _value ?? throw new InvalidOperationException("The read was refused; there is no value.");

    public static MarketRead<T> Of(T value) => new(null, value);

    public static MarketRead<T> Refused(MarketReadRefusalReason reason, int retryAfterSeconds = 0) =>
        new(new MarketReadRefusal(reason, retryAfterSeconds), null);
}

/// <param name="RetryAfterSeconds">0 for <see cref="MarketReadRefusalReason.Closed"/>.</param>
public sealed record MarketReadRefusal(MarketReadRefusalReason Reason, int RetryAfterSeconds);

public enum MarketReadRefusalReason
{
    /// <summary>503 <c>MARKETPLACE_CLOSED</c>.</summary>
    Closed,

    /// <summary>503 <c>MARKET_BUSY</c>: no place for the reads now. Not a failed attempt of the user.</summary>
    Busy,

    /// <summary>429 <c>RATE_LIMIT_EXCEEDED</c>: this person started too many reads.</summary>
    LimitReached,
}

/// <param name="BuyerTrade">
/// The buyer's trade restriction. Clear only after three clean samples
/// (08 §2.2a); hand it to <c>SteamTradeEligibilityChecker</c>, which adds the
/// account's age.
/// </param>
public sealed record OrderReads(SteamAccountLimitedProbeResult BuyerTrade, SellerInventory Inventory);

public enum SellerInventoryStatus
{
    /// <summary>
    /// The list was read. An item in it is there; one that is not in it is gone only
    /// when the list <see cref="SellerInventory.IsComplete"/>. Ask
    /// <see cref="SellerInventory.Find"/>, which keeps the two apart.
    /// </summary>
    Read,

    /// <summary>Private; the seller's listings are hidden until the seller reopens them.</summary>
    Private,

    /// <summary>
    /// The account has no CS2 inventory (Steam's 401). Listings stay as they are:
    /// as in P2P, this proves nothing about an item.
    /// </summary>
    NoInventory,

    /// <summary>Not read. Says nothing about the item or the inventory; nothing was changed.</summary>
    Unavailable,
}

/// <summary>A seller's public inventory as the marketplace last saw it.</summary>
public sealed record SellerInventory
{
    private SellerInventory(SellerInventoryStatus status) => Status = status;

    public SellerInventoryStatus Status { get; }

    /// <summary>Filled only for <see cref="SellerInventoryStatus.Read"/>.</summary>
    public IReadOnlyList<InventoryItemSnapshot> Items { get; private init; } = [];

    /// <summary>
    /// False for a list that is shorter than the number of items Steam states
    /// (08 §11.2). Such a list closes no listing.
    /// </summary>
    public bool IsComplete { get; private init; }

    /// <summary>When it was asked for (UTC); null when it was not read.</summary>
    public DateTime? ReadAt { get; private init; }

    /// <summary>Steam blocks reads (429): how long the block window still runs. The scan waits for it.</summary>
    public int? BlockedForSeconds { get; private init; }

    /// <summary>
    /// One item, in the form the shared conditions take (<c>HandoverConditions</c>).
    /// ⚠ PARA — an item missing from a list that is not complete is "not read".
    /// </summary>
    public InventoryLookupResult Find(string itemAssetId) => Status switch
    {
        SellerInventoryStatus.Read =>
            Items.FirstOrDefault(i => string.Equals(i.AssetId, itemAssetId, StringComparison.Ordinal)) is { } item
                ? InventoryLookupResult.Found(item)
                : IsComplete ? InventoryLookupResult.NotFound : InventoryLookupResult.Unavailable,
        SellerInventoryStatus.Private => InventoryLookupResult.Private,
        SellerInventoryStatus.NoInventory => InventoryLookupResult.NoInventory,
        _ => InventoryLookupResult.Unavailable,
    };

    /// <summary>A complete list.</summary>
    public static SellerInventory Read(IReadOnlyList<InventoryItemSnapshot> items, DateTime readAt) =>
        Read(items, readAt, isComplete: true);

    public static SellerInventory Read(
        IReadOnlyList<InventoryItemSnapshot> items, DateTime readAt, bool isComplete) =>
        new(SellerInventoryStatus.Read) { Items = items, ReadAt = readAt, IsComplete = isComplete };

    public static SellerInventory Private(DateTime readAt) =>
        new(SellerInventoryStatus.Private) { ReadAt = readAt };

    public static SellerInventory NoInventory(DateTime readAt) =>
        new(SellerInventoryStatus.NoInventory) { ReadAt = readAt };

    public static SellerInventory Blocked(int seconds) =>
        new(SellerInventoryStatus.Unavailable) { BlockedForSeconds = seconds };

    public static SellerInventory Unavailable { get; } = new(SellerInventoryStatus.Unavailable);
}
