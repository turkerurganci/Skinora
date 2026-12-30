namespace Skinora.Shared.Enums;

public enum NotificationType
{
    TRANSACTION_INVITE,
    BUYER_ACCEPTED,

    // v3.0 — the seller confirmed readiness, so the deposit address is now open
    // to the buyer (02 §2.2 step 3). Replaces ITEM_ESCROWED: nothing is escrowed
    // at this point except, shortly, the money.
    PAYMENT_WINDOW_OPEN,

    PAYMENT_RECEIVED,

    // v3.0 — payment is in escrow and the SELLER must now send the item
    // directly to the buyer. Replaces TRADE_OFFER_SENT_TO_BUYER, which targeted
    // the buyer; the recipient of this notification flipped sides.
    DELIVERY_EXPECTED,

    TRANSACTION_COMPLETED,
    SELLER_PAYMENT_SENT,
    TIMEOUT_WARNING,
    TRANSACTION_CANCELLED,
    TRANSACTION_FLAGGED,
    PAYMENT_INCORRECT,
    LATE_PAYMENT_REFUNDED,

    // ITEM_RETURNED removed in v3.0 — the platform never holds the item, so it
    // can never return one (02 §9).
    PAYMENT_REFUNDED,
    DISPUTE_RESULT,
    FLAG_RESOLVED,
    ADMIN_FLAG_ALERT,
    ADMIN_ESCALATION,
    ADMIN_PAYMENT_FAILURE,

    // ADMIN_STEAM_BOT_ISSUE removed in v3.0 — the platform runs no Steam bots
    // (02 §15, 05 §3.2).
    EMERGENCY_HOLD_APPLIED,
    EMERGENCY_HOLD_RELEASED,

    // --- T72: Blockchain amount validation outcomes (02 §4.4, 08 §3.4) ---
    INSUFFICIENT_PAYMENT,
    OVERPAYMENT_REFUNDED,
    WRONG_TOKEN_REFUND,

    // --- T105a: Account suspension lifecycle (02 §14.0/§16.2, 03 §2.1/§8.3) ---
    ACCOUNT_SUSPENDED,
    ACCOUNT_UNSUSPENDED,

    // --- WP16: platform health probe alert (05 §4.4, 02 §3.3) ---
    // Admin-only operational alert raised when the periodic health probe detects
    // a Steam/blockchain sidecar outage (or its recovery). The probe freezes the
    // affected timeouts itself (backlog WP1/T50, 02 §3.3); this alert reports
    // that it happened and the admin can still freeze manually (WP7). Fanned out to every
    // admin via the WP8 AdminBroadcast pattern; pairs with the
    // PLATFORM_OUTAGE_DETECTED audit row.
    ADMIN_PLATFORM_OUTAGE,

    // --- Backlog F7Gate-EventsWithoutConsumer: seller payout issue resolved
    // (07 §7.11, 02 §10.3, 03 §2.4a Senaryo A) ---
    // A seller who reported "my payout never arrived" was never told when the
    // report was closed. SELLER_PAYMENT_SENT could not carry this: it promises
    // "{Amount} was sent to your wallet", and the resolution has no amount on
    // its event and — on the admin path — no observed transfer either, only a
    // decision. Saying "sent" there would be a claim the platform cannot back.
    // This type states what actually happened: the reported problem is closed.
    // Both resolution paths (chain-confirmed and admin) share it; the renderer
    // does not distinguish them, because to the seller the fact is the same.
    PAYOUT_ISSUE_RESOLVED,

    // --- P2P-DeliveryPollingJob (owner decision 2026-10-02, 02 §9.2) ---
    // The delivery poll saw the item leave the seller and arrive at the BUYER
    // in the same round, but the launch gate (DEPLOY_RUNBOOK §H) keeps that
    // inference from releasing money. The buyer is asked to check and confirm:
    // their own confirmation is not gated (it runs against their interest), so
    // a passive buyer's transaction closes without waiting for the deadline.
    // Appended last on purpose — Notification.Type is persisted as an int.
    DELIVERY_DETECTED,

    // --- T165: daily ledger reconciliation mismatch (05 §3.3 "admin'e critical alert") ---
    // The reconciliation round found the books and the chain apart on a network.
    // Before T165 this reached only an open admin panel (SignalR banner) and the
    // audit log. Admin-only, fanned out to every admin (WP8 AdminBroadcast); no
    // existing admin type fits: ADMIN_PAYMENT_FAILURE names one transaction,
    // a mismatch is per network and scope. Appended last (persisted as an int).
    ADMIN_RECONCILIATION_MISMATCH,

    // --- T172g: the buyer's trade link stopped working (07 §7.6c) ---
    // The platform reads the buyer's trade-offer partner inventory with the
    // token in their trade URL; Steam rejected it (the buyer regenerated the
    // link). The buyer is asked to save the new link on the transaction page.
    // Appended last (persisted as an int).
    BUYER_TRADE_URL_INVALID,

    // --- T172t (⚠ PARA): a send whose outcome is unknown (05 §3.3) ---
    // Admin-only. ADMIN_PAYMENT_FAILURE says "failed", which invites a manual
    // re-send; here the money may already be on chain and a re-send would pay
    // twice, so the text says to look there first.
    // Appended last (persisted as an int).
    ADMIN_PAYMENT_OUTCOME_UNKNOWN,

    // T183 — marketplace (06 §9.8). The order is part of the contract: stored as int.
    /// <summary>Seller — a marketplace order waits for their approval.</summary>
    MARKET_ORDER_RECEIVED,
    /// <summary>Seller — half of the approval time is gone.</summary>
    MARKET_ORDER_APPROVAL_REMINDER,
    /// <summary>Seller — their listings left the public list, with the reason (never a network reason, 02 §24.7).</summary>
    MARKET_LISTINGS_HIDDEN,
    /// <summary>Seller — some listings end in a few days.</summary>
    MARKET_LISTING_EXPIRING,
    /// <summary>Seller — a listing waits for a staff review.</summary>
    MARKET_LISTING_IN_REVIEW,
    /// <summary>Seller — the listing review ended in approval.</summary>
    MARKET_LISTING_APPROVED,
    /// <summary>Seller — the listing review ended in rejection, with the note.</summary>
    MARKET_LISTING_REJECTED,
    /// <summary>Seller — staff removed a listing, with the note.</summary>
    MARKET_LISTING_REMOVED,
    /// <summary>Seller — the high-volume review ended in approval.</summary>
    MARKET_SELLER_REVIEW_APPROVED,
    /// <summary>Seller — the high-volume review ended in rejection.</summary>
    MARKET_SELLER_REVIEW_REJECTED,
    /// <summary>Seller — the payout waits for room in the daily limit.</summary>
    MARKET_PAYOUT_QUEUED,
    /// <summary>Buyer — the seller approved, the payment window is open.</summary>
    MARKET_ORDER_APPROVED,
    /// <summary>Buyer — the order closed before approval; ACCOUNT_RESTRICTED never reaches the other party.</summary>
    MARKET_ORDER_CLOSED,
    /// <summary>Admin — a listing or a seller waits for review.</summary>
    ADMIN_MARKET_REVIEW_PENDING,
    /// <summary>Admin — marketplace capacity / payment-finality money alarm.</summary>
    ADMIN_MARKET_CAPACITY_ALERT,
}
