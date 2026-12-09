using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Steam;

/// <summary>
/// T172g — the bookkeeping every partner-inventory read shares: the append-only
/// observation row (06 §3.5c) and, on an invalid trade link, the buyer stamp
/// and the throttled notification (kabul kriteri 7). Callers save.
/// </summary>
public static class PartnerTraceRecording
{
    /// <summary>One reminder per transaction per this interval.</summary>
    public static readonly TimeSpan InvalidLinkReminderInterval = TimeSpan.FromHours(24);

    /// <summary>Append the observation row for one read.</summary>
    public static PartnerInventoryObservation RecordObservation(
        AppDbContext db,
        Transaction transaction,
        string phase,
        PartnerTraceReadResult read,
        string traceKey,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(read);

        var isRead = read.Outcome == PartnerTraceReadOutcome.Read;
        var matched = isRead
            ? read.Context16Matches.Concat(read.Context2Matches).FirstOrDefault()
            : null;
        var row = new PartnerInventoryObservation
        {
            TransactionId = transaction.Id,
            Phase = phase,
            ObservedAt = nowUtc,
            Outcome = read.Outcome switch
            {
                PartnerTraceReadOutcome.Read => "READ",
                PartnerTraceReadOutcome.InvalidLink => "INVALID_LINK",
                _ => "UNREADABLE",
            },
            Context16MatchCount = isRead ? read.Context16Matches.Count : null,
            Context2MatchCount = isRead ? read.Context2Matches.Count : null,
            MatchedAssetId = matched,
            TraceKey = traceKey,
            Detail = Truncate(read.Detail, 500),
            CreatedAt = nowUtc,
        };
        db.Set<PartnerInventoryObservation>().Add(row);
        return row;
    }

    /// <summary>
    /// Stamp <see cref="Transaction.BuyerTradeUrlInvalidSince"/> (first time
    /// only) and notify the buyer at most once per
    /// <see cref="InvalidLinkReminderInterval"/>. Returns whether a
    /// notification was published.
    /// </summary>
    public static async Task<bool> MarkBuyerTradeUrlInvalidAsync(
        IOutboxService outbox,
        Transaction transaction,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(transaction);

        transaction.BuyerTradeUrlInvalidSince ??= nowUtc;

        if (transaction.BuyerId is not { } buyerId) return false;
        if (transaction.BuyerTradeUrlInvalidNotifiedAt is { } last
            && nowUtc - last < InvalidLinkReminderInterval)
            return false;

        transaction.BuyerTradeUrlInvalidNotifiedAt = nowUtc;
        await outbox.PublishAsync(
            new BuyerTradeUrlInvalidEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                BuyerId: buyerId,
                ItemName: transaction.ItemName,
                OccurredAt: nowUtc),
            cancellationToken);
        return true;
    }

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}
