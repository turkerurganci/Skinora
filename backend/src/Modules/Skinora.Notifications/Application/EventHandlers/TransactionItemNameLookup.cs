using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T172i (doğrulama tur 2 S4-2) — the item name a notification body shows in
/// place of the raw transaction GUID, for consumers whose event does not carry
/// it. One read-only <see cref="Transaction"/> lookup; the outbox dispatches
/// after the producing unit of work commits, so the row exists. If it somehow
/// does not (or the name is blank), the transaction id stands in, so the
/// template never renders an empty slot.
/// </summary>
internal static class TransactionItemNameLookup
{
    public static async Task<string> ResolveAsync(
        AppDbContext dbContext,
        Guid transactionId,
        CancellationToken cancellationToken)
    {
        var itemName = await dbContext.Set<Transaction>()
            .Where(t => t.Id == transactionId)
            .Select(t => t.ItemName)
            .FirstOrDefaultAsync(cancellationToken);

        return string.IsNullOrWhiteSpace(itemName) ? transactionId.ToString("D") : itemName;
    }
}
