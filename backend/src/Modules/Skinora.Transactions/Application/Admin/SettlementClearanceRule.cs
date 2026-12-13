using System.Linq.Expressions;
using Skinora.Shared.Enums;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Admin;

/// <summary>
/// T172l — the AD32 precondition (07 §9.22b) as one predicate, so the admin
/// detail (AD7 <c>adminActions.canClearSettlement</c>) offers the "close in the
/// seller's favour" button exactly when
/// <see cref="AdminTransactionService.ClearSettlementAsync"/> would accept it.
/// </summary>
/// <remarks>
/// <para>
/// The service keeps its own ordered checks because each refusal carries its
/// own error code and HTTP status; this predicate is the conjunction of the
/// same checks. <c>SettlementClearanceRuleParityTests</c> runs every row of the
/// visibility table through both and fails if they ever disagree — a button
/// that shows where the server refuses is a dead click, one that hides where
/// the server accepts sends the admin back to SQL.
/// </para>
/// <para>
/// Not a security boundary: the endpoint re-checks everything and the
/// <c>MANAGE_DISPUTES</c> policy is enforced server-side.
/// </para>
/// </remarks>
public static class SettlementClearanceRule
{
    /// <summary>True when AD32 would clear this transaction's settlement.</summary>
    public static bool CanClear(Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.Status == TransactionStatus.ITEM_DELIVERED
            && !transaction.IsOnHold
            && !transaction.HasActiveDispute
            && transaction.SettlementVerifiedAt is null
            && transaction.DeliveryReversedAt is null
            && transaction.SettlementEscalatedAt is not null;
    }

    /// <summary>
    /// True when an escalated settlement is still open — the admin owes a
    /// decision, whether or not AD32 can take it right now (a hold or an active
    /// dispute blocks the button but not the need). Drives the AD6
    /// <c>SETTLEMENT_REVIEW</c> filter and list badge.
    /// </summary>
    /// <remarks>
    /// Restricted to <c>ITEM_DELIVERED</c>: an escalation is only ever raised in
    /// that state, and a buyer-favour ruling (AD29) moves the row to
    /// <c>REFUNDED</c> without writing <c>DeliveryReversedAt</c> — without the
    /// status term such a row would read "awaiting admin" forever.
    /// </remarks>
    public static bool AwaitsAdmin(Transaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return AwaitsAdmin(
            transaction.Status,
            transaction.SettlementEscalatedAt,
            transaction.SettlementVerifiedAt,
            transaction.DeliveryReversedAt);
    }

    /// <summary>
    /// Column form of <see cref="AwaitsAdmin(Transaction)"/> for list rows that
    /// project only the columns they show.
    /// </summary>
    public static bool AwaitsAdmin(
        TransactionStatus status,
        DateTime? escalatedAt,
        DateTime? verifiedAt,
        DateTime? reversedAt)
        => status == TransactionStatus.ITEM_DELIVERED
            && escalatedAt is not null
            && verifiedAt is null
            && reversedAt is null;

    /// <summary>
    /// The same rule as a translatable expression for the AD6
    /// <c>SETTLEMENT_REVIEW</c> filter. Kept beside the method it mirrors; the
    /// AD6 list test checks: filter rows == badge rows.
    /// </summary>
    public static readonly Expression<Func<Transaction, bool>> AwaitsAdminExpression =
        t => t.Status == TransactionStatus.ITEM_DELIVERED
            && t.SettlementEscalatedAt != null
            && t.SettlementVerifiedAt == null
            && t.DeliveryReversedAt == null;
}
