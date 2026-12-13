using Skinora.Shared.Enums;

namespace Skinora.Transactions.Application.Admin;

// ---------- AD6 — GET /admin/transactions (07 §9.6) ----------

/// <summary>
/// One row of the AD6 list (07 §9.6). <c>Network</c> (T157): the network the
/// accepted transaction pays on; <c>null</c> before acceptance (06 §1.4).
/// </summary>
public sealed record AdminTransactionListItemDto(
    Guid Id,
    string ItemName,
    string? ItemImageUrl,
    decimal Price,
    StablecoinType Stablecoin,
    TransactionStatus Status,
    AdminTransactionPartyDto Seller,
    AdminTransactionPartyDto? Buyer,
    DateTime CreatedAt,
    DateTime? CompletedAt,
    DateTime? CancelledAt,
    BlockchainNetwork? Network = null,
    bool SettlementAwaitingAdmin = false);

/// <summary>Buyer/seller view used by the AD6 list (07 §9.6) — light snapshot.</summary>
public sealed record AdminTransactionPartyDto(
    string SteamId,
    string DisplayName,
    string? AvatarUrl);

/// <summary>
/// Buyer/seller view used by the AD7 detail (07 §9.7 / 04 §8.5 "Taraf
/// Detayları — skor"). Extends the list snapshot with the composite
/// reputation score (06 §3.1) so the admin sees the same score the parties
/// see on the user-facing T5 detail.
/// </summary>
public sealed record AdminTransactionPartyDetailDto(
    string SteamId,
    string DisplayName,
    string? AvatarUrl,
    decimal? ReputationScore);

// ---------- AD7 — GET /admin/transactions/:id (07 §9.7) ----------

/// <summary>
/// Full admin transaction detail. Mirrors the user-facing T5 detail (price,
/// timeouts, status) and adds the eight admin-only sections enumerated in
/// 07 §9.7. Sections backed by tables that are not yet wired (e.g. some
/// notification fan-outs land with T78–T80) come back as empty arrays so
/// the contract shape is stable from day one.
/// </summary>
public sealed record AdminTransactionDetailDto(
    Guid Id,
    TransactionStatus Status,
    string ItemName,
    string? ItemImageUrl,
    string? ItemExterior,
    string? ItemInspectLink,
    decimal Price,
    StablecoinType Stablecoin,
    decimal CommissionRate,
    decimal CommissionAmount,
    decimal TotalAmount,
    int PaymentTimeoutMinutes,
    AdminTransactionPartyDetailDto Seller,
    AdminTransactionPartyDetailDto? Buyer,
    DateTime CreatedAt,
    DateTime? AcceptedAt,
    // ItemEscrowedAt removed in v3.0 — nothing is ever escrowed on the platform
    // side. SellerReadyConfirmedAt is the equivalent milestone (02 §2.2 step 3).
    DateTime? SellerReadyConfirmedAt,
    DateTime? PaymentReceivedAt,
    DateTime? ItemDeliveredAt,
    DateTime? CompletedAt,
    DateTime? CancelledAt,
    string? CancelReason,
    bool IsOnHold,
    DateTime? EmergencyHoldAt,
    string? EmergencyHoldReason,
    IReadOnlyList<AdminTxStatusHistoryDto> StatusHistory,
    AdminTxPaymentDetailDto? PaymentDetail,
    AdminTxSellerPayoutDetailDto? SellerPayoutDetail,
    AdminTxRefundDetailDto? RefundDetail,
    IReadOnlyList<AdminTxNotificationDto> NotificationHistory,
    IReadOnlyList<AdminTxDisputeDto> DisputeHistory,
    IReadOnlyList<AdminTxFlagDto> FlagHistory,
    AdminTxAdminActionsDto AdminActions,
    BlockchainNetwork? Network = null,
    AdminTxSettlementDto? Settlement = null);

/// <summary>
/// <c>settlement</c> (T172l, 07 §9.7) — the 02 §4.5.1 settlement re-check as
/// the admin needs it to decide an escalated case without SQL: when payout
/// became eligible, whether and why the check handed the row to a person, and
/// who closed it. <c>null</c> until the transaction reaches the settlement
/// window (no <c>PayoutEligibleAt</c>, no escalation, no verification).
/// </summary>
/// <param name="PayoutEligibleAt">When the settlement window ended and the re-check could start.</param>
/// <param name="EscalatedAt">When the check handed the row to an admin; <c>null</c> = never escalated.</param>
/// <param name="EscalationReason">
/// The recorded <c>SettlementReviewReasons</c> code — the strongest finding seen,
/// never lowered (DEPLOY_RUNBOOK §I.1). The UI localizes it.
/// </param>
/// <param name="EscalationDetail">
/// The check's own summary at escalation time, read from the escalation event
/// (the only place it is recorded). <c>null</c> once the outbox retention
/// (<c>retention.outbox_message_days</c>) has removed the event.
/// </param>
/// <param name="EscalationDetailReason">
/// The code the detail was written for. It differs from
/// <paramref name="EscalationReason"/> when a later round raised the code — a
/// raise publishes no second event, so the detail describes the first finding.
/// </param>
/// <param name="VerifiedAt">When the settlement closed (payout gate open); <c>null</c> = still open.</param>
/// <param name="ClearedByAdmin">The admin who closed it through AD32; <c>null</c> when the check closed it itself.</param>
/// <param name="DeliveryReversedAt">When the automatic reversal branch refunded the buyer.</param>
/// <param name="AwaitingAdmin">An escalation is open and nobody has decided it yet (see <c>SettlementClearanceRule.AwaitsAdmin</c>).</param>
public sealed record AdminTxSettlementDto(
    DateTime? PayoutEligibleAt,
    DateTime? EscalatedAt,
    string? EscalationReason,
    string? EscalationDetail,
    string? EscalationDetailReason,
    DateTime? VerifiedAt,
    AdminTxActorDto? ClearedByAdmin,
    DateTime? DeliveryReversedAt,
    bool AwaitingAdmin);

/// <summary>An admin named on the detail (T172l — who closed a settlement).</summary>
public sealed record AdminTxActorDto(
    Guid Id,
    string DisplayName,
    string? SteamId);

/// <summary>One row of <c>statusHistory</c> (07 §9.7).</summary>
public sealed record AdminTxStatusHistoryDto(
    TransactionStatus? FromStatus,
    TransactionStatus ToStatus,
    DateTime ChangedAt,
    string Trigger);

/// <summary><c>paymentDetail</c> — null until the buyer-payment row exists (07 §9.7).</summary>
public sealed record AdminTxPaymentDetailDto(
    string? PaymentAddress,
    decimal ReceivedAmount,
    string? ReceivedTxHash,
    int BlockConfirmations,
    DateTime? ConfirmedAt);

/// <summary>
/// <c>sellerPayoutDetail</c> — null until the SELLER_PAYOUT row exists.
/// The two gas-fee splits (<c>gasFeeFromCommission</c> / <c>gasFeeFromSeller</c>)
/// are forward-deferred to T57 / T73 (gas fee management + Tron sidecar);
/// implementations may emit zero placeholders today.
/// </summary>
public sealed record AdminTxSellerPayoutDetailDto(
    decimal GrossAmount,
    decimal Commission,
    decimal? GasFee,
    decimal GasFeeFromCommission,
    decimal GasFeeFromSeller,
    decimal NetAmount,
    string? TxHash,
    DateTime? SentAt);

/// <summary>
/// <c>refundDetail</c> — null until any *_REFUND row exists.
/// Aggregates across BUYER_REFUND / EXCESS_REFUND / WRONG_TOKEN_REFUND /
/// LATE_PAYMENT_REFUND / INCORRECT_AMOUNT_REFUND (06 §3.8 enum).
/// </summary>
public sealed record AdminTxRefundDetailDto(
    decimal OriginalAmount,
    decimal? GasFee,
    decimal NetRefundAmount,
    string? RefundAddress,
    string? TxHash,
    DateTime? RefundedAt);

/// <summary>One row of <c>notificationHistory</c> (07 §9.7 / 04 §8.5 "içerik").</summary>
public sealed record AdminTxNotificationDto(
    string Type,
    string Recipient,
    IReadOnlyList<string> Channels,
    DateTime SentAt,
    string? Content);

/// <summary>One row of <c>disputeHistory</c> (07 §9.7).</summary>
public sealed record AdminTxDisputeDto(
    Guid Id,
    string Type,
    string Status,
    string? AutoCheckResult,
    DateTime EscalatedAt,
    DateTime? ClosedAt);

/// <summary>One row of <c>flagHistory</c> (07 §9.7).</summary>
public sealed record AdminTxFlagDto(
    Guid Id,
    string Type,
    string ReviewStatus,
    string? AdminNote,
    DateTime? ReviewedAt);

/// <summary>
/// <c>adminActions</c> — derived from current state (07 §9.7).
/// <c>CanClearSettlement</c> (T172l) is <see cref="SettlementClearanceRule.CanClear"/>:
/// true exactly when AD32 would accept. It says nothing about the caller's
/// permission — the client adds the <c>MANAGE_DISPUTES</c> check.
/// </summary>
public sealed record AdminTxAdminActionsDto(
    bool CanApproveFlag,
    bool CanRejectFlag,
    bool CanCancel,
    bool CanClearSettlement = false);
