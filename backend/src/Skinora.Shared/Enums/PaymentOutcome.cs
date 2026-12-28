namespace Skinora.Shared.Enums;

/// <summary>
/// T176 (⚠ PARA) — the lasting result of one confirmed buyer payment row
/// (<c>BlockchainTransaction.PaymentOutcome</c>, 06 §2.32, 05 §12.7). NULL on
/// the row = confirmed but not decided yet; the single payment step picks up
/// exactly those rows, so a row with a result never opens a second refund or a
/// second alarm.
/// </summary>
public enum PaymentOutcome
{
    /// <summary>The transaction's payment. An excess over the expected amount is refunded separately.</summary>
    ACCEPTED,

    /// <summary>The payment goes back: its refund row was opened in the same unit of work.</summary>
    REFUND_QUEUED,

    /// <summary>
    /// The payment should go back but was not: the net refund is below the
    /// minimum, the buyer has no refund address, or an older refund of the
    /// transaction could not be tied to its payment. One admin alarm; the money
    /// waits on the deposit.
    /// </summary>
    REFUND_BLOCKED,

    /// <summary>
    /// An admin has to decide whether the payment was in time. Marketplace only
    /// (05 §12.7, T199); nothing writes it yet.
    /// </summary>
    AWAITING_DECISION,
}
