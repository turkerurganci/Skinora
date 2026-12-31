using Skinora.Marketplace.Application.SteamReads;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>T190 — the answer when the seller's inventory could not be read (07 §13.1, §13.5).</summary>
internal static class InventoryAnswers
{
    /// <summary>Null when the inventory was read. Nothing goes on sale without it.</summary>
    public static SellingAnswer<T>? Refusal<T>(MarketRead<SellerInventory> read) where T : class
    {
        if (read.Refusal is { } refusal)
        {
            var code = refusal.Reason switch
            {
                MarketReadRefusalReason.Closed => SellingCodes.Closed,
                MarketReadRefusalReason.LimitReached => SellingCodes.ReadLimit,
                _ => SellingCodes.Busy,
            };
            return SellingAnswer<T>.Refused(new SellerBlocker(code), refusal.RetryAfterSeconds);
        }
        return read.Value.Status switch
        {
            SellerInventoryStatus.Read => null,
            SellerInventoryStatus.Private => SellingAnswer<T>.Refused(TransactionErrorCodes.InventoryPrivate),
            SellerInventoryStatus.NoInventory => SellingAnswer<T>.Refused(TransactionErrorCodes.InventoryNotFound),
            _ => SellingAnswer<T>.Refused(TransactionErrorCodes.SteamUnavailable),
        };
    }
}
