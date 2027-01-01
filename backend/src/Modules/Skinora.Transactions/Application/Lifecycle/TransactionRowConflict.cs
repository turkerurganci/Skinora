using Microsoft.EntityFrameworkCore;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Lifecycle;

/// <summary>
/// T231 — did a save fail only because somebody else changed the transaction row?
/// A conflict on any other row has another cause and must stay visible as an error.
/// </summary>
internal static class TransactionRowConflict
{
    public static bool Is(DbUpdateConcurrencyException error) =>
        error.Entries.Count > 0 && error.Entries.All(e => e.Entity is Transaction);
}
