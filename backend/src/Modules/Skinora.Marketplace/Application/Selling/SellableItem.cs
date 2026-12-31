using Skinora.Shared.Steam;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>What a listing keeps of the item (06 §3.32). Asset id and certificate never leave the server.</summary>
public sealed record ListedItem(
    string AssetId, string ClassId, string? InstanceId, string Certificate, string TraceKey, decimal Wear, int PaintSeed);

public enum ItemProblem
{
    None,

    /// <summary>Steam does not let it be traded now.</summary>
    TradeLocked,

    /// <summary>No usable trace: case, sticker, agent… (02 §9.2). Its delivery could not be proven.</summary>
    NotTraceable,
}

/// <summary>
/// T190 — an inventory item seen as something to sell (02 §24.2 "Hangi eşya"). The
/// trace is P2P's own (<see cref="InventoryItemTrace"/>); a second rule is not written.
/// </summary>
/// <param name="Listed">Set whenever the item has a trace, also while it is trade locked.</param>
public sealed record SellableItem(InventoryItemSnapshot Source, ItemProblem Problem, ListedItem? Listed)
{
    private const int MaxIdLength = 20;
    private const int MaxNameLength = 200;

    public string Name => Source.MarketHashName;

    public static SellableItem Of(InventoryItemSnapshot item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var listed = Read(item);
        return new SellableItem(
            item,
            !item.IsTradeable ? ItemProblem.TradeLocked : listed is null ? ItemProblem.NotTraceable : ItemProblem.None,
            listed);
    }

    /// <summary>Null when a field the listing must hold is missing or could not be stored as it is.</summary>
    private static ListedItem? Read(InventoryItemSnapshot item)
    {
        var trace = InventoryItemTrace.Of(item);
        if (trace.Status != ItemTraceStatus.Traced
            || string.IsNullOrWhiteSpace(item.MarketHashName) || item.MarketHashName.Length > MaxNameLength
            || item.AssetId.Length > MaxIdLength
            || string.IsNullOrEmpty(item.ClassId) || item.ClassId.Length > MaxIdLength
            || item.InstanceId?.Length > MaxIdLength)
            return null;

        // A traced certificate always has both fields.
        var look = ItemCertificateDecoder.Decode(trace.CertificateHex).Data!;
        var wear = BitConverter.UInt32BitsToSingle(look.PaintWearBits!.Value);
        if (wear is not (>= 0f and <= 1f) || look.PaintSeed!.Value > int.MaxValue)
            return null;

        return new ListedItem(
            item.AssetId, item.ClassId, item.InstanceId, trace.CertificateHex!, trace.Key!,
            Math.Round((decimal)(double)wear, 9), (int)look.PaintSeed.Value);
    }
}
