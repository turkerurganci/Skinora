using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Domain.Entities;

namespace Skinora.Transactions.Application.Reputation;

/// <summary>
/// Counts a user's responsible cancellations inside the rolling window and
/// stamps <c>User.CooldownExpiresAt</c> when the limit is exceeded
/// (02 §14.2). "Responsible" mirrors the reputation aggregator definition:
/// CANCELLED_SELLER for seller, CANCELLED_BUYER for buyer, and
/// CANCELLED_TIMEOUT only for the party at fault per 06 §3.1.
/// </summary>
/// <remarks>
/// T131 (validation finding B1) — a CANCELLED_TIMEOUT released by an admin's
/// dispute ruling (<c>TimeoutReleasedByAdminRulingAt</c> set) is not anyone's
/// fault and never counts, mirroring the same exclusion in
/// <see cref="ReputationAggregator"/>. Both consumers must agree: this one
/// stamps <c>User.CooldownExpiresAt</c>, which blocks the seller from trading
/// at all, so a divergence here would be the heavier half of the same mistake.
/// <para>
/// T181 (05 §12.2 row 5) — this is P2P's limit and ban: only P2P transactions
/// count. Callers also skip it when a marketplace transaction ends, because a
/// user already over the limit gets a new expiry from every call.
/// </para>
/// </remarks>
public sealed class CancelCooldownEvaluator : IUserCancelCooldownEvaluator
{
    private readonly AppDbContext _db;
    private readonly ICancelCooldownThresholdsProvider _thresholds;
    private readonly TimeProvider _clock;

    public CancelCooldownEvaluator(
        AppDbContext db,
        ICancelCooldownThresholdsProvider thresholds,
        TimeProvider clock)
    {
        _db = db;
        _thresholds = thresholds;
        _clock = clock;
    }

    public async Task<CooldownEvaluationResult> EvaluateAsync(Guid userId, CancellationToken cancellationToken)
    {
        var thresholds = await _thresholds.GetAsync(cancellationToken);

        // Any unconfigured threshold disables the rule — callers can rely on a
        // partial-bootstrap environment not nuking everyone into cooldown.
        if (thresholds.LimitCount <= 0 || thresholds.WindowHours <= 0 || thresholds.CooldownHours <= 0)
            return new CooldownEvaluationResult(0, thresholds.LimitCount, thresholds.WindowHours, null);

        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var windowStart = nowUtc - TimeSpan.FromHours(thresholds.WindowHours);

        var cancellations = await _db.Set<Transaction>()
            .AsNoTracking()
            .Where(t => (t.SellerId == userId || t.BuyerId == userId)
                        && t.Channel == TransactionChannel.P2P
                        && t.CancelledAt != null
                        && t.CancelledAt >= windowStart
                        && (t.Status == TransactionStatus.CANCELLED_SELLER
                            || t.Status == TransactionStatus.CANCELLED_BUYER
                            // T131 (finding B1) — the admin-released kind of
                            // CANCELLED_TIMEOUT is not a responsible
                            // cancellation for either party.
                            // 08 §2.2a — nor is the kind the counterparty's Steam
                            // account made impossible.
                            || (t.Status == TransactionStatus.CANCELLED_TIMEOUT
                                && t.TimeoutReleasedByAdminRulingAt == null
                                && t.TimeoutBlockedByCounterpartyAt == null)))
            .Select(t => new
            {
                t.Id,
                t.Status,
                t.SellerId,
                t.BuyerId,
                t.CancelledAt,
                t.TimeoutReleasedByAdminRulingAt,
                t.TimeoutBlockedByCounterpartyAt
            })
            .ToListAsync(cancellationToken);

        var timeoutIds = cancellations
            .Where(c => c.Status == TransactionStatus.CANCELLED_TIMEOUT)
            .Select(c => c.Id)
            .ToList();

        var previousStatusByTx = timeoutIds.Count == 0
            ? new Dictionary<Guid, TransactionStatus>()
            : await _db.Set<TransactionHistory>()
                .AsNoTracking()
                .Where(h => timeoutIds.Contains(h.TransactionId)
                            && h.NewStatus == TransactionStatus.CANCELLED_TIMEOUT
                            && h.PreviousStatus != null)
                .GroupBy(h => h.TransactionId)
                .Select(g => new
                {
                    TxId = g.Key,
                    PreviousStatus = g.OrderByDescending(h => h.CreatedAt).First().PreviousStatus!.Value
                })
                .ToDictionaryAsync(x => x.TxId, x => x.PreviousStatus, cancellationToken);

        var responsibleCount = cancellations.Count(c => IsResponsibleFor(
            c.Status, c.SellerId, c.BuyerId, c.Id, c.TimeoutReleasedByAdminRulingAt,
            c.TimeoutBlockedByCounterpartyAt, userId, previousStatusByTx));

        if (responsibleCount <= thresholds.LimitCount)
            return new CooldownEvaluationResult(responsibleCount, thresholds.LimitCount, thresholds.WindowHours, null);

        var user = await _db.Set<User>()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new InvalidOperationException($"User {userId} not found.");

        var newExpiry = nowUtc + TimeSpan.FromHours(thresholds.CooldownHours);
        user.CooldownExpiresAt = newExpiry;

        return new CooldownEvaluationResult(responsibleCount, thresholds.LimitCount, thresholds.WindowHours, newExpiry);
    }

    private static bool IsResponsibleFor(
        TransactionStatus status,
        Guid sellerId,
        Guid? buyerId,
        Guid txId,
        DateTime? timeoutReleasedByAdminRulingAt,
        DateTime? timeoutBlockedByCounterpartyAt,
        Guid userId,
        IReadOnlyDictionary<Guid, TransactionStatus> previousStatusByTx)
    {
        var isSeller = sellerId == userId;
        var isBuyer = buyerId == userId;

        return status switch
        {
            TransactionStatus.CANCELLED_SELLER => isSeller,
            TransactionStatus.CANCELLED_BUYER => isBuyer,
            // T131 (finding B1) — restated here as well as in the query, so a
            // later widening of the query cannot silently push a seller the
            // admin cleared over the cooldown limit.
            TransactionStatus.CANCELLED_TIMEOUT when timeoutReleasedByAdminRulingAt is not null => false,
            // 08 §2.2a — restated here for the same reason as the line above: a
            // seller who could not send because the buyer's Steam account
            // forbade the trade must not be pushed toward a cooldown for it.
            TransactionStatus.CANCELLED_TIMEOUT when timeoutBlockedByCounterpartyAt is not null => false,
            TransactionStatus.CANCELLED_TIMEOUT when previousStatusByTx.TryGetValue(txId, out var prev) =>
                prev switch
                {
                    // v3.0 — PAYMENT_RECEIVED moved to the seller side: the
                    // delivery window is theirs now (02 §3.1).
                    TransactionStatus.ACCEPTED or TransactionStatus.PAYMENT_RECEIVED => isSeller,
                    TransactionStatus.CREATED or TransactionStatus.SELLER_CONFIRMED => isBuyer,
                    _ => false
                },
            _ => false
        };
    }
}
