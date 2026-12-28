using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// T176 (⚠ PARA) — which payment a refund returns
/// (<see cref="BlockchainTransaction.RefundSourcePaymentId"/>), as read by the
/// payment step, the buyer-refund consumer and the missing-payment alarm.
/// </summary>
public static class RefundSources
{
    /// <summary>
    /// A refund of a <c>BUYER_PAYMENT</c>. <c>WRONG_TOKEN_REFUND</c> is left out:
    /// it returns another token and says nothing about the transaction's payment.
    /// </summary>
    public static readonly Expression<Func<BlockchainTransaction, bool>> IsBuyerPaymentRefund = b =>
        b.Type == BlockchainTransactionType.BUYER_REFUND
        || b.Type == BlockchainTransactionType.EXCESS_REFUND
        || b.Type == BlockchainTransactionType.INCORRECT_AMOUNT_REFUND
        || b.Type == BlockchainTransactionType.LATE_PAYMENT_REFUND;

    /// <summary>The transaction's accepted payment row; null when it has none.</summary>
    public static Task<Guid?> FindAcceptedPaymentAsync(
        AppDbContext db, Guid transactionId, CancellationToken cancellationToken) =>
        db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .Where(b => b.TransactionId == transactionId && b.PaymentOutcome == PaymentOutcome.ACCEPTED)
            .OrderBy(b => b.CreatedAt).ThenBy(b => b.Id)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// True when a refund of the transaction could not be tied to one payment:
    /// what was already returned is not known, so nothing goes back on its own.
    /// </summary>
    public static Task<bool> HasUnknownSourceAsync(
        AppDbContext db, Guid transactionId, CancellationToken cancellationToken) =>
        db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .Where(b => b.TransactionId == transactionId && b.RefundSourcePaymentId == null)
            .Where(IsBuyerPaymentRefund)
            .AnyAsync(cancellationToken);

    /// <summary>The blocked decision raised for such a transaction.</summary>
    public static RefundDecision UnknownSource(decimal amount) =>
        new(RefundOutcome.Block, NetRefund: 0m, Threshold: 0m, GasFee: 0m,
            TotalPaid: amount, Reason: RefundBlockedReason.RefundSourceUnknown);
}
