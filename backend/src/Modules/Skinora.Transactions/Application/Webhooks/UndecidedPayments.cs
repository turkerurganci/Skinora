using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Webhooks;

/// <summary>
/// T176 (⚠ PARA) — the single definition of a buyer payment that is final on
/// chain but has no result yet (05 §12.7): the money is on the deposit and
/// nobody has accepted or returned it. A transaction with such a row must not
/// be cancelled as "unpaid".
/// </summary>
public static class UndecidedPayments
{
    public static readonly Expression<Func<BlockchainTransaction, bool>> IsUndecided = b =>
        b.Type == BlockchainTransactionType.BUYER_PAYMENT
        && b.Status == BlockchainTransactionStatus.CONFIRMED
        && b.PaymentOutcome == null;

    public static IQueryable<BlockchainTransaction> Of(AppDbContext db, Guid transactionId) =>
        db.Set<BlockchainTransaction>()
            .Where(b => b.TransactionId == transactionId)
            .Where(IsUndecided);

    public static Task<bool> AnyAsync(AppDbContext db, Guid transactionId, CancellationToken cancellationToken) =>
        Of(db, transactionId).AsNoTracking().AnyAsync(cancellationToken);
}
