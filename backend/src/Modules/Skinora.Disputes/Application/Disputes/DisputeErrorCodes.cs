namespace Skinora.Disputes.Application.Disputes;

/// <summary>
/// Error code constants surfaced by the T58 dispute pipeline. Mirrors the
/// strings listed under 07 §7.8–§7.10 "Hatalar" so callers can pattern-match
/// without a separate enum.
/// </summary>
public static class DisputeErrorCodes
{
    public const string ValidationError = "VALIDATION_ERROR";
    public const string NotBuyer = "NOT_BUYER";
    public const string TransactionNotFound = "TRANSACTION_NOT_FOUND";
    public const string DisputeNotFound = "DISPUTE_NOT_FOUND";
    public const string InvalidStateTransition = "INVALID_STATE_TRANSITION";
    public const string DuplicateDispute = "DUPLICATE_DISPUTE";

    // T9 — submit-txhash (07 §7.9).
    public const string NotPaymentDispute = "NOT_PAYMENT_DISPUTE";
    public const string DisputeClosed = "DISPUTE_CLOSED";

    // T10 — escalate (07 §7.10).
    public const string AlreadyEscalated = "ALREADY_ESCALATED";

    // WP5 — admin dispute resolution (07 §9.x).
    public const string NotEscalated = "DISPUTE_NOT_ESCALATED";
    public const string TransactionOnHold = "TRANSACTION_ON_HOLD";

    // T131 — ruling for the buyer on a delivery the platform already proved
    // (03 §6.4, 02 §10.4). The exception needs its own reason on the record.
    public const string OverrideReasonRequired = "OVERRIDE_REASON_REQUIRED";

    // T172t (⚠ PARA) — ruling for the buyer while the seller's payout left or
    // may have left (07 §9.30): the money cannot go to both.
    public const string PayoutMayHaveLeft = "PAYOUT_MAY_HAVE_LEFT";

    // T172t — an unsent payout exists but outbound.dispatch_paused is on (after
    // a restore the row may be on chain already): not decidable until resumed.
    public const string OutboundDispatchPaused = "OUTBOUND_DISPATCH_PAUSED";

    // T172t — another writer (a payout being sent, a hold) moved the
    // transaction in the same moment; nothing was written, try again.
    public const string TransactionChangedConcurrently = "TRANSACTION_CHANGED_CONCURRENTLY";
}
