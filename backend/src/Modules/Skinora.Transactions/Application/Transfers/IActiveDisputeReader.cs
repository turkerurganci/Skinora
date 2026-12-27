namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// T172t (⚠ PARA) — which transactions have an open or escalated dispute row.
/// The second layer next to <c>Transaction.HasActiveDispute</c> in
/// <see cref="PayoutRefundExclusivity"/>: a payout does not leave while a
/// dispute is open even if the flag is wrong.
/// </summary>
/// <remarks>
/// A port because the module dependency runs <c>Disputes → Transactions</c>
/// (like <see cref="Skinora.Transactions.Application.Lifecycle.ITransactionDisputeSummaryProvider"/>);
/// the adapter lives in <c>Skinora.Disputes</c>. It is called while the caller
/// holds the transaction's row lock, so an implementation must not wait for a
/// lock on the dispute rows.
/// </remarks>
public interface IActiveDisputeReader
{
    /// <summary>The subset of <paramref name="transactionIds"/> with an open or escalated dispute.</summary>
    Task<IReadOnlySet<Guid>> FindDisputedAsync(
        IReadOnlyCollection<Guid> transactionIds, CancellationToken cancellationToken);
}
