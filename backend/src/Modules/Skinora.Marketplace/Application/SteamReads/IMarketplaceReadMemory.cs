using Skinora.Transactions.Application.Steam;

namespace Skinora.Marketplace.Application.SteamReads;

/// <summary>
/// T186 — what the marketplace remembers between Steam reads (06 §9.7 "Redis").
/// All of it only saves Steam requests: when it cannot be reached every method
/// answers "nothing known" and the operation goes on with live reads. P2P never
/// looks here (05 §12.9).
/// </summary>
public interface IMarketplaceReadMemory
{
    /// <summary>
    /// Counts reads for the person: <paramref name="reads"/>, or as many as are
    /// left. Not allowed when none is.
    /// </summary>
    /// <param name="selling">Also counts towards the smaller share of publishing and inventory pages.</param>
    Task<ReadAllowance> TryStartReadsAsync(Guid userId, int reads, bool selling);

    /// <summary>
    /// Takes back reads that were counted but never made. Two returns of one
    /// allowance must name different entries: an entry goes back only once.
    /// </summary>
    Task ReturnReadsAsync(ReadAllowance allowance, Range entries);

    Task<BuyerTradeMemory> GetBuyerTradeAsync(Guid buyerId);

    /// <returns>Clean samples of the last 10 minutes, these included; null when they could not be stored.</returns>
    Task<int?> AddCleanSamplesAsync(Guid buyerId, int samples);

    /// <summary>Three samples were clean: kept for 24 hours, unless the account was found restricted meanwhile.</summary>
    Task RememberClearAsync(Guid buyerId);

    /// <summary>The account cannot trade: kept for 10 minutes.</summary>
    Task RememberRestrictedAsync(Guid buyerId);

    /// <summary>The seller's last read that gave a list, at most 5 minutes old.</summary>
    Task<StoredInventory?> GetInventoryAsync(Guid sellerId);

    /// <summary>Keeps the read unless a later one has been stored or has given no list.</summary>
    Task StoreInventoryAsync(Guid sellerId, StoredInventory inventory);

    /// <summary>
    /// A read made at <paramref name="readAt"/> gave no list: an earlier one no
    /// longer holds, also when it is stored only after this.
    /// </summary>
    Task ForgetInventoryAsync(Guid sellerId, DateTime readAt);
}

/// <param name="Allowed">Also true when nothing could be counted.</param>
/// <param name="RetryAfterSeconds">Until one more read is free; set when fewer were left than asked for.</param>
/// <param name="Entries">The counted reads, for <see cref="IMarketplaceReadMemory.ReturnReadsAsync"/>.</param>
public sealed record ReadAllowance(bool Allowed, int RetryAfterSeconds, Guid UserId, IReadOnlyList<string> Entries)
{
    /// <summary>Not counted: no limit applies, or the count could not be reached.</summary>
    public static readonly ReadAllowance Uncounted = new(true, 0, Guid.Empty, []);

    /// <summary>How many of the <paramref name="asked"/> reads may be made.</summary>
    public int Of(int asked) => Entries.Count > 0 ? Entries.Count : asked;
}

/// <param name="CleanSamples">Clean samples of the last 10 minutes, for a check that was cut short.</param>
public sealed record BuyerTradeMemory(bool IsRestricted, bool IsClear, int CleanSamples)
{
    public static readonly BuyerTradeMemory Nothing = new(false, false, 0);
}

/// <param name="IsComplete"><see cref="SellerInventory.IsComplete"/>.</param>
public sealed record StoredInventory(DateTime ReadAt, IReadOnlyList<InventoryItemSnapshot> Items, bool IsComplete);
