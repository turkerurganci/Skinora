using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Transactions.Domain.Entities;

/// <summary>
/// Central entity for the transaction lifecycle. Contains item snapshot, price,
/// status, parties, timeout and emergency hold info.
/// All fields per 06 §3.5.
/// </summary>
public class Transaction : BaseEntity, ISoftDeletable, IAuditableEntity
{
    // --- Status ---
    public TransactionStatus Status { get; set; }

    /// <summary>
    /// T181 (05 §12.2 row 1) — P2P or marketplace; set when the row is created
    /// and never changed. P2P's limits, ban and list count P2P rows only.
    /// </summary>
    public TransactionChannel Channel { get; set; } = TransactionChannel.P2P;

    // --- Parties ---
    public Guid SellerId { get; set; }
    public Guid? BuyerId { get; set; }
    public BuyerIdentificationMethod BuyerIdentificationMethod { get; set; }
    public string? TargetBuyerSteamId { get; set; }
    public string? InviteToken { get; set; }

    // --- Item Snapshot ---
    public string ItemAssetId { get; set; } = string.Empty;
    public string ItemClassId { get; set; } = string.Empty;
    public string? ItemInstanceId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string? ItemIconUrl { get; set; }
    public string? ItemExterior { get; set; }
    public string? ItemType { get; set; }
    public string? ItemInspectLink { get; set; }

    // --- Item Asset Lineage ---
    // Best-effort audit field: only populated when inventory evidence could be
    // produced. A delivery closed by buyer confirmation alone leaves this null,
    // so it is NOT a state guard — DeliveryEvidence is (06 §8.4).
    public string? DeliveredBuyerAssetId { get; set; }

    // --- Price & Commission ---
    public StablecoinType StablecoinType { get; set; }

    /// <summary>
    /// The network the buyer pays on (06 §1.4, T145). NULL until the buyer
    /// accepts; set once at acceptance to the network the buyer chose among
    /// <see cref="NetworkOptions"/> (T147) and never changed afterwards. The
    /// deposit address, every blockchain row and any payout issue of the
    /// transaction carry the same network (11 §F8 K3). The database refuses an
    /// accepted row without it (<c>CK_Transactions_Network_Accepted</c>).
    /// </summary>
    public BlockchainNetwork? Network { get; set; }

    public decimal Price { get; set; }
    public decimal CommissionRate { get; set; }
    public decimal CommissionAmount { get; set; }

    /// <summary>
    /// T149 (11 §F8 K8, 06 §1.4) — the buyer's network fee line, fixed once at
    /// acceptance and never corrected afterwards. TRON: the deposit → hot
    /// wallet sweep cost, rounded UP to the cent; Ethereum: 0 (the platform
    /// absorbs its fees up to the cap). <c>null</c> until acceptance (and on
    /// rows accepted before T149, which the migration backfilled to 0).
    /// Included in <see cref="TotalAmount"/>.
    /// </summary>
    public decimal? NetworkFeeAmount { get; set; }

    /// <summary>
    /// What the buyer sends: <c>Price + CommissionAmount</c> at creation;
    /// from acceptance on <c>Price + CommissionAmount + NetworkFeeAmount</c>
    /// (T149). Always whole-cent (T144).
    /// </summary>
    public decimal TotalAmount { get; set; }
    public decimal? MarketPriceAtCreation { get; set; }

    // --- Wallet Addresses (Snapshot) ---

    /// <summary>
    /// The seller's payout address on <see cref="Network"/> (02 §12.3
    /// snapshot). NULL between creation and acceptance: every accepted
    /// network's address is fixed at creation in <see cref="NetworkOptions"/>,
    /// and acceptance copies the chosen network's row here (06 §1.4, T147).
    /// Required once accepted (<c>CK_Transactions_Network_Accepted</c>).
    /// </summary>
    public string? SellerPayoutAddress { get; set; }

    /// <summary>
    /// The buyer's refund address on <see cref="Network"/>, fixed at
    /// acceptance — the single target of every refund on the transaction,
    /// rejected payments included (11 §F8 K9, T147).
    /// </summary>
    public string? BuyerRefundAddress { get; set; }

    // --- Timeout ---
    public int PaymentTimeoutMinutes { get; set; }
    public DateTime? AcceptDeadline { get; set; }
    public DateTime? SellerConfirmDeadline { get; set; }
    public DateTime? PaymentDeadline { get; set; }

    /// <summary>
    /// T181 — marketplace only: end of the wait for payments sent before
    /// <see cref="PaymentDeadline"/> to become final (05 §12.7). NULL on P2P.
    /// </summary>
    public DateTime? PaymentGraceEndsAt { get; set; }

    /// <summary>
    /// T181 — marketplace only: the delivery window fixed with the order (02
    /// §24.5). NULL on P2P, which uses the <c>delivery_timeout_minutes</c> setting.
    /// </summary>
    public int? DeliveryTimeoutMinutes { get; set; }

    // The seller's window to send the item directly to the buyer. This is the
    // only time bound on seller non-delivery, so unlike the old trade-offer
    // deadlines it is actually armed on entry to PAYMENT_RECEIVED (05 §4.4).
    public DateTime? DeliveryDeadline { get; set; }
    public DateTime? TimeoutFrozenAt { get; set; }
    public TimeoutFreezeReason? TimeoutFreezeReason { get; set; }
    public int? TimeoutRemainingSeconds { get; set; }

    // --- Emergency Hold ---
    public bool IsOnHold { get; set; }
    public DateTime? EmergencyHoldAt { get; set; }
    public string? EmergencyHoldReason { get; set; }
    public Guid? EmergencyHoldByAdminId { get; set; }
    public int? PreviousStatusBeforeHold { get; set; }

    // --- Hangfire Job IDs ---
    public string? PaymentTimeoutJobId { get; set; }
    public string? TimeoutWarningJobId { get; set; }
    public DateTime? TimeoutWarningSentAt { get; set; }

    // --- Cancellation ---
    public CancelledByType? CancelledBy { get; set; }
    public string? CancelReason { get; set; }

    // --- Dispute ---
    public bool HasActiveDispute { get; set; }

    // --- Delivery Verification (02 §9.2) ---
    // The platform is not a party to the seller->buyer trade and cannot see its
    // receipt, so delivery is proven by observation instead: the buyer's own
    // confirmation, or the pair (seller's asset gone) AND (buyer's class count up).
    public string? BuyerTradeUrl { get; set; }
    public DateTime? SellerReadyConfirmedAt { get; set; }

    // Baseline captured on entry to SELLER_CONFIRMED — deliberately not at
    // payment time. A seller can technically send before paying; a later
    // baseline would absorb that item and the delta would never register.
    public int? BuyerBaselineClassCount { get; set; }
    public string? BuyerBaselineAssetIds { get; set; }

    // T130 — the buyer's WHOLE inventory as a distinct class-id set, captured in
    // the same read as the two columns above. The class-scoped baseline cannot
    // see an arrival of a different class, and a wrong item is by definition a
    // different class: without an inventory-wide reference point 02 §10.1's
    // "gelen item'ın adı kayda geçirilerek admin'e yükseltilir" has nothing to
    // name. NULL alongside a NULL BuyerBaselineCapturedAt — same read, same gap.
    public string? BuyerBaselineClassIds { get; set; }

    // Null when the buyer's inventory was unreadable. This does not block the
    // transaction — it only closes the evidence path, leaving buyer
    // confirmation as the sole route (02 §9.2).
    public DateTime? BuyerBaselineCapturedAt { get; set; }

    // --- T172g — trade-protection trace (02 §9.2, 06 §3.5) ---
    // Steam's Trade Protection hides a received item from the public inventory
    // for 7 days, so the class-count route above sees nothing in that window.
    // The item is tracked instead by its trace (Skinora.Shared.Steam.ItemTrace)
    // in the buyer's trade-offer partner inventory (contexts 16 and 2).

    // Raw "Item Certificate" hex from the listing read — audit material.
    public string? ItemCertificate { get; set; }

    // Listing trace; NULL = the item carries no usable certificate (untraceable).
    public string? ItemTraceKey { get; set; }

    // Confirm-ready's fresh seller read produced the same trace.
    public DateTime? ItemTraceConfirmedAt { get; set; }

    // Confirm-ready read the buyer's partner inventory (both contexts).
    public DateTime? BuyerTraceBaselineAt { get; set; }

    // The trace was ALREADY with the buyer at baseline — automatic delivery
    // and automatic settlement are closed for this transaction (admin).
    public DateTime? BuyerTraceAlreadyHeldAt { get; set; }

    // First round that saw the trace at the buyer after the baseline, and in
    // which context (16 = trade-protected, 2 = ordinary).
    public DateTime? BuyerTraceFirstSeenAt { get; set; }
    public int? BuyerTraceFirstSeenContext { get; set; }

    // Settlement: the round that first saw the trace in context 2 (no longer
    // protected). The second sighting must come at least
    // settlement.unprotected_second_sighting_minutes later.
    public DateTime? SettlementUnprotectedFirstSeenAt { get; set; }

    // Settlement: the first round of the current run of anomalous reads
    // (twin trace, not with the buyer). An anomaly escalates only when a read
    // at least settlement.unprotected_second_sighting_minutes later shows one
    // again; a clean read clears this (T172g validation round 1, B-1/B-4; the
    // gap is T172r). NULL = the last read was not anomalous.
    public DateTime? SettlementAnomalySeenAt { get; set; }

    // T172r — the round that completed the two context-2 sightings BEFORE
    // PayoutEligibleAt. The trade can no longer be reversed from here on, but the
    // payout may not open yet; without this column the proof would have to be
    // repeated at PayoutEligibleAt, by when the buyer may have moved the item.
    // Once set, the row is not read again: SettlementVerifiedAt follows at
    // PayoutEligibleAt. NULL when the pair completed at or after it.
    public DateTime? SettlementSightingsCompletedAt { get; set; }

    // A read answered "trade link invalid" (the buyer regenerated it); cleared
    // when the buyer saves a new one.
    public DateTime? BuyerTradeUrlInvalidSince { get; set; }

    // When the buyer was last notified about the invalid link (one reminder per 24 h).
    public DateTime? BuyerTradeUrlInvalidNotifiedAt { get; set; }

    // Plan K5: the delivery deadline passed, the item left the seller, and the
    // buyer side stayed unreadable past settlement.unreadable_escalation_hours —
    // admins were told once (money stays parked; visibility only).
    public DateTime? DeliveryUnreadableAlertedAt { get; set; }

    public DateTime? BuyerConfirmedReceiptAt { get; set; }
    public DateTime? DeliveryVerifiedAt { get; set; }
    public DeliveryEvidence DeliveryEvidence { get; set; }

    // When the delivery-timeout verification round last EXAMINED this row —
    // written on every round, including the ones that conclude nothing. Three
    // of the five verdicts leave the row PAYMENT_RECEIVED and permanently
    // overdue, so the scanner cannot order its (rate-limit bounded) window by
    // deadline alone: the same oldest rows would refill it forever and a
    // delivery that expired today would never get a round. Ordering by this
    // column, nulls first, makes the queue fair by construction (T127).
    public DateTime? DeliveryRoundAt { get; set; }

    // P2P-DeliveryPollingJob — when the pre-deadline delivery poll last looked
    // at this row. Kept apart from DeliveryRoundAt on purpose: the deadline
    // scanner throttles re-examinations by that column, and a poll stamping it
    // a minute before the deadline would push the timeout round — the one that
    // may cancel — back by its whole recheck interval (DEPLOY_RUNBOOK §H.2:
    // "süresi yeni dolan bir teslimat ilk taramada incelenir").
    public DateTime? DeliveryPolledAt { get; set; }

    // T131 (validation finding B1) — set when an ADMIN's dispute ruling is what
    // let this delivery timeout proceed to cancellation, rather than the
    // platform proving the seller still held the item. Written only on the
    // misdelivery release path (DeliveryTimeoutRound); NULL on every ordinary
    // timeout, and on every other phase.
    //
    // It exists because the row that path produces is a CANCELLED_TIMEOUT out of
    // PAYMENT_RECEIVED, and 06 §3.1 charges that transition to the SELLER — so
    // with no way to tell the two producers apart, the reputation aggregator and
    // the cancel-cooldown evaluator both penalise the very seller the admin just
    // cleared (03 §6.4: "kayda kusur yazılmaz"), permanently and with no
    // correction surface. Both consumers exclude a stamped row outright, for the
    // reason 02 §13 excludes CANCELLED_ADMIN: it records a platform decision,
    // not a user's fault.
    //
    // The twin of DeliveryReversedAt below, and deliberately so: there too one
    // status has two producers that say opposite things about fault, and the
    // split is carried by a nullable timestamp on the row rather than by an
    // inference re-derived in whichever file happens to ask.
    public DateTime? TimeoutReleasedByAdminRulingAt { get; set; }

    // 08 §2.2a — set when the party who ran out of time could not act because the
    // COUNTERPARTY's Steam account forbade the trade: the account is limited
    // (no US$5 lifetime spend) or still inside Steam's 15-day trade wait.
    //
    // The third sibling of TimeoutReleasedByAdminRulingAt and DeliveryReversedAt,
    // and it exists for the same reason: a CANCELLED_TIMEOUT out of ACCEPTED or
    // PAYMENT_RECEIVED is charged to the SELLER by 06 §3.1, and before this
    // column nothing could tell "the seller did not send" apart from "the seller
    // COULD not send". The 2026-09-02 rehearsal is the concrete case — the
    // buyer's account was limited, the trade was impossible from the start, and
    // the timeout would have recorded the failure against the seller.
    //
    // Written only on a POSITIVE finding: Steam was asked and answered that the
    // counterparty cannot trade. An unreadable answer leaves it NULL — "could
    // not check" is not evidence that the counterparty blocked anything, and
    // inventing fault-clearing from silence would hide real non-delivery behind
    // any Steam outage.
    public DateTime? TimeoutBlockedByCounterpartyAt { get; set; }

    // --- Settlement (02 §4.5.1) ---
    // Steam lets either side reverse a protected trade for 7 days, with no
    // Steam Support involvement. Paying out before that window closes would let
    // a seller take the money and then pull the item back. So payout waits —
    // and, critically, re-checks that the item is still with the buyer before
    // releasing. Waiting alone does not protect; the check at the end does.
    public DateTime? PayoutEligibleAt { get; set; }
    public DateTime? SettlementVerifiedAt { get; set; }
    public DateTime? DeliveryReversedAt { get; set; }

    // When the settlement re-check last EXAMINED this row (T129) — the twin of
    // DeliveryRoundAt above, and for the same reason: a row whose inventory
    // cannot be read stays eligible forever, so ordering the batch by
    // PayoutEligibleAt alone would let the oldest unreadable rows refill the
    // window and starve every settlement that came due today.
    public DateTime? SettlementCheckedAt { get; set; }

    // When the settlement re-check handed this row to an admin — an inventory
    // that stayed unreadable past settlement.unreadable_escalation_hours, an
    // item that left the buyer without proof of a reversal, or a reversal
    // signature raised while the auto-refund gate is closed. Idempotency
    // marker: the admin is told once, not once per tick.
    public DateTime? SettlementEscalatedAt { get; set; }

    // WHY it was handed over, as the machine-readable SettlementReviewReasons
    // code. Two jobs, both added by the T129 fix round:
    //  * the reason lived only in the outbox event, so a triage query could not
    //    tell an unreadable inventory from a delivery that left NO reference to
    //    measure against — two classes whose procedures differ (DEPLOY_RUNBOOK
    //    §I.3 vs §I.5);
    //  * it makes the escalation STICKY. A round that watched the item LEAVE the
    //    buyer must not be undone by a later round that happens to read it back:
    //    without this column ClearForPayout stamped the clearance regardless and
    //    the money left while an ADMIN_ESCALATION sat open, unannounced.
    public string? SettlementEscalationReason { get; set; }

    // Set when an admin closed the settlement in the seller's favour instead of
    // the check concluding on its own (07 §9.22b). Evidentiary only — no money
    // gate reads it; SettlementVerifiedAt is still the single column that opens
    // payout, sweep and COMPLETED. It exists so a row cleared by a human is
    // distinguishable from one cleared by the job, in the triage query and in
    // the audit trail alike.
    public Guid? SettlementClearedByAdminId { get; set; }

    // --- Payout deferral (02 §4.7, PayoutStallsOnNonPositiveNet) ---
    // A runtime gas estimate above price + protection threshold leaves the
    // seller a non-positive net, and nothing may be sent. Without a record of
    // that the payout job re-priced the same rows every minute and, once 20 of
    // them sat at the head of its oldest-first window, starved every newer
    // payout. The estimate falls as the hot wallet's Energy regenerates, so the
    // row is retried on a backoff instead of parked for good; the job orders by
    // the count so fresh payouts always come first, and the third deferral
    // alerts the admins once. Both columns are history once a payout row
    // exists — no gate after the payout job reads them.
    public DateTime? PayoutDeferredUntil { get; set; }
    public int PayoutDeferralCount { get; set; }

    /// <summary>
    /// T181 (⚠ PARA) — marketplace only: the order got its place in the payout
    /// share, its money may leave the deposit (05 §12.10). NULL on P2P. Nothing
    /// writes it yet (T201).
    /// </summary>
    public DateTime? PayoutReleasedAt { get; set; }

    // --- ISoftDeletable ---
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    // --- Milestone Timestamps ---
    public DateTime? AcceptedAt { get; set; }
    public DateTime? PaymentReceivedAt { get; set; }
    public DateTime? ItemDeliveredAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? CancelledAt { get; set; }

    // --- Navigation properties ---
    public ICollection<TransactionHistory> History { get; set; } = [];
    public PaymentAddress? PaymentAddress { get; set; }
    public ICollection<TransactionNetworkOption> NetworkOptions { get; set; } = [];
    public ICollection<BlockchainTransaction> BlockchainTransactions { get; set; } = [];
}
