using Skinora.Shared.Enums;

namespace Skinora.Transactions.Domain.Entities;

/// <summary>
/// Record of all blockchain transfers — incoming payments, refunds, and seller payouts.
/// All fields per 06 §3.8.
/// </summary>
public class BlockchainTransaction
{
    public Guid Id { get; set; }
    public Guid TransactionId { get; set; }
    public Guid? PaymentAddressId { get; set; }

    /// <summary>
    /// The network the transfer happened on (06 §1.4, T145) — always the
    /// network of the parent transaction (11 §F8 K3 same-network rule). Part of
    /// the per-event uniqueness key <c>(Network, TxHash, EventIndex)</c> and of
    /// the confirmation CHECKs (TRON counts 20 blocks; Ethereum waits for
    /// <c>finalized</c>, 08 §3.7.4).
    /// </summary>
    public BlockchainNetwork Network { get; set; } = BlockchainNetwork.TRON;

    public BlockchainTransactionType Type { get; set; }
    public string? TxHash { get; set; }

    /// <summary>
    /// On-chain log index of the TRC-20 Transfer event within <see cref="TxHash"/>
    /// (08 §3.4 — WP10 event-index dedup). For inbound monitored rows
    /// (BUYER_PAYMENT / WRONG_TOKEN_INCOMING / SPAM_TOKEN_INCOMING) this is the
    /// sidecar-resolved event index — together with <see cref="TxHash"/> it forms
    /// the per-event uniqueness key, so a single transaction carrying several
    /// transfers to the deposit address is credited per event. The common
    /// single-transfer payment reports 0. Outbound rows (refunds / payouts /
    /// sweep) leave it NULL — they have no inbound event and each carries a
    /// distinct broadcast TxHash.
    /// </summary>
    public int? EventIndex { get; set; }

    public string FromAddress { get; set; } = string.Empty;
    public string ToAddress { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public StablecoinType Token { get; set; }
    public string? ActualTokenAddress { get; set; }
    public decimal? GasFee { get; set; }

    /// <summary>
    /// TRX actually burned by this transfer, in SUN, read from the chain
    /// receipt at confirmation time. NULL until confirmed, and legitimately
    /// <c>0</c> when the transfer cost the sender nothing.
    /// </summary>
    /// <remarks>
    /// Recorded for measurement, never for charging: <see cref="GasFee"/> was
    /// fixed when the row was queued and is not revisited — collecting the
    /// difference afterwards would need a second transfer costing more than
    /// the difference itself. What this column buys is the ability to ask how
    /// close the pre-send estimate actually lands, which until now was assumed
    /// rather than known. Read together with <see cref="OriginEnergyUsage"/>:
    /// a zero fee alongside a non-zero owner-paid energy means the CONTRACT
    /// absorbed the cost, not that the transfer was free to arrange.
    /// </remarks>
    public long? RealizedFeeSun { get; set; }

    /// <summary>Total Energy the call consumed, however it was paid for.</summary>
    public long? EnergyUsageTotal { get; set; }

    /// <summary>Energy the contract owner absorbed on the sender's behalf.</summary>
    public long? OriginEnergyUsage { get; set; }

    /// <summary>
    /// T154 — Ethereum: what the transfer paid in wei, from the receipt
    /// (<c>gasUsed × effectiveGasPrice</c>) at confirmation. NULL on TRON and
    /// until measured. Same rule as <see cref="RealizedFeeSun"/>: recorded,
    /// never charged. <c>decimal(38,0)</c> — an integer, exact; values are
    /// parsed from the service's decimal string (at most 28 digits, so they
    /// always fit <see cref="decimal"/>) and never pass through a double.
    /// </summary>
    public decimal? RealizedFeeWei { get; set; }

    /// <summary>
    /// T160c — the part of <see cref="Amount"/> that carries refund network
    /// fees withheld from the buyer (the <see cref="GasFee"/> of the
    /// transaction's confirmed, deposit-sourced refunds) to the hot wallet.
    /// <c>SWEEP</c>: what the sweep carries on top of <c>TotalAmount</c>
    /// (NULL when nothing was folded in); <c>REFUND_FEE_SWEEP</c>: always
    /// equal to <see cref="Amount"/>; every other type NULL. The platform's
    /// refund-fee books read it: withheld (refund <c>GasFee</c>) − carried
    /// (this column) = still waiting on the deposit.
    /// </summary>
    public decimal? RefundFeeRecovered { get; set; }

    /// <summary>
    /// T160c düzeltme turu (F1, ⚠ PARA) — what the PLATFORM spent in the
    /// network's native asset for this transfer, in its smallest unit (SUN /
    /// wei), as its service measured it. Not the transfer's own receipt fee
    /// (<see cref="RealizedFeeSun"/> / <see cref="RealizedFeeWei"/>): a deposit
    /// pays that out of the native asset the platform sent it, and what it
    /// does not burn stays there, never collected. So a deposit send costs
    /// what left the platform's wallets for it — TRON: the TRX the hot wallet
    /// sent the deposit (activation, burn / Bandwidth top-up, fixed fallback)
    /// plus the fee those sends burned, reported with the broadcast; Ethereum:
    /// the fuel's value plus the fuel transaction's own fee (0 when the
    /// deposit needed no fuel of its own), reported with the final status. A
    /// hot-wallet send (Ethereum payout, refund after the sweep) pays its own
    /// fee: the receipt fee. NULL = not measured (an older service, a lost
    /// journal, a TRON hot-wallet send: payout, refund after the sweep).
    /// <c>decimal(38,0)</c>, exact.
    /// </summary>
    public decimal? PlatformNetworkCost { get; set; }

    /// <summary>
    /// T160c düzeltme turu (F1) — <see cref="PlatformNetworkCost"/> in USDT,
    /// valued once, when the row is CONFIRMED, at the native-asset price the
    /// service reported with that final status read (the same price feed the
    /// fee estimate uses — Binance, CoinGecko fallback), rounded to 6
    /// decimals. NULL when the cost or the price was not available then;
    /// never revalued later (a later price would not be the cost).
    /// </summary>
    public decimal? PlatformNetworkCostUsdt { get; set; }

    public BlockchainTransactionStatus Status { get; set; }
    public long? BlockNumber { get; set; }
    public int ConfirmationCount { get; set; }
    public int RetryCount { get; set; }

    /// <summary>
    /// Earliest UTC instant at which the outgoing-transfer dispatcher will
    /// pick this row up again (T73). NULL means "eligible immediately" — set
    /// to <c>now + retryInterval[RetryCount]</c> after a transient failure.
    /// Inbound rows (BUYER_PAYMENT / WRONG_TOKEN_INCOMING / SPAM_TOKEN_INCOMING)
    /// leave this NULL; the dispatcher's WHERE clause filters them out by
    /// <c>Type</c> regardless.
    /// </summary>
    public DateTime? NextAttemptAt { get; set; }

    public string? ErrorMessage { get; set; }

    /// <summary>
    /// T172t (⚠ PARA) — SELLER_PAYOUT and BUYER_REFUND, and on TRON every other
    /// refund type too: when the dispatcher handed this row to the signing service. Committed BEFORE the
    /// request is sent, so a crash or a lost answer leaves it behind: from then
    /// on the transfer may be on chain even while <see cref="TxHash"/> is NULL.
    /// Cleared only when the service states that nothing was signed. NULL =
    /// never handed over (or the type does not use it). Read by
    /// <c>PayoutRefundExclusivity</c> (a payout with it set rules out a refund)
    /// and <c>SingleAttemptSends</c> (a TRON row with it set is not sent again).
    /// </summary>
    public DateTime? DispatchStartedAt { get; set; }

    /// <summary>
    /// T169 — when an admin approved this outbound row for sending (AD41,
    /// 07 §9.35). While <c>outbound.auto_send_enabled</c> is false the
    /// dispatcher sends a SELLER_PAYOUT or *_REFUND row only once this is set;
    /// SWEEP never needs it. NULL = not approved (or approval not required
    /// because the gate was open). Written once, never cleared.
    /// </summary>
    public DateTime? ApprovedAt { get; set; }

    /// <summary>T169 — the admin who approved the row (<see cref="ApprovedAt"/>); NULL with it.</summary>
    public Guid? ApprovedByAdminId { get; set; }

    /// <summary>
    /// T169a — when the dispatcher counted this refund against its network's
    /// rolling 24-hour limit on refunds leaving a DEPOSIT address
    /// (<c>blockchain.*.deposit_refund_daily_limit_usdt</c>, 08 §3.3c). Stamped,
    /// under the limit's lock, just before the broadcast; the limit sums the
    /// <c>Amount</c> of every non-FAILED row stamped in the last 24 hours. NULL
    /// = not counted: not yet sent, held by the limit, or not a deposit refund
    /// (hot-wallet refunds, payouts, sweeps).
    /// </summary>
    public DateTime? DepositRefundCountedAt { get; set; }

    /// <summary>
    /// T169a — the first time the deposit refund limit held this row back
    /// (the admin alarm is raised once, on this transition). Kept after the row
    /// is sent, as history. Held now = this is set, <see cref="DepositRefundCountedAt"/>
    /// is NULL and the row is PENDING.
    /// </summary>
    public DateTime? DepositRefundLimitHeldAt { get; set; }

    /// <summary>
    /// T169a — when an admin let this held refund past the daily limit (AD42,
    /// 07 §9.35; audit <c>DEPOSIT_REFUND_LIMIT_RELEASED</c>). The row is then
    /// sent whatever the window's total and still counts toward it.
    /// </summary>
    public DateTime? DepositRefundLimitReleasedAt { get; set; }

    /// <summary>T169a — the admin who released the row (<see cref="DepositRefundLimitReleasedAt"/>); NULL with it.</summary>
    public Guid? DepositRefundLimitReleasedByAdminId { get; set; }

    /// <summary>
    /// T176 (⚠ PARA) — the lasting result of a confirmed <c>BUYER_PAYMENT</c>
    /// (05 §12.7). NULL on such a row = not decided yet, the payment step picks
    /// it up; NULL on every other row. Written with the refund row or the
    /// transition it stands for, in one database transaction.
    /// </summary>
    public PaymentOutcome? PaymentOutcome { get; set; }

    /// <summary>
    /// T176 (⚠ PARA) — refund rows: the incoming row this refund returns. One
    /// refund of a type per incoming row (unique index). NULL on a refund = its
    /// payment is not known (a row from before T176 the migration could not tie,
    /// or a buyer refund of a transaction with no accepted payment row).
    /// </summary>
    public Guid? RefundSourcePaymentId { get; set; }

    /// <summary>
    /// T181 — incoming rows: the time of the block the transfer is in, as the
    /// chain service reported it (<c>blockTimestampMs</c>). NULL = not reported,
    /// or a row from before T181. P2P records it and decides nothing by it; the
    /// marketplace decides whether a payment was in time (05 §12.7, T199).
    /// </summary>
    public DateTime? BlockTime { get; set; }

    /// <summary>
    /// T181 (⚠ PARA) — an admin's decision on a payment without a
    /// <see cref="BlockTime"/> (05 §12.7). Marketplace only; nothing writes it yet (T200).
    /// </summary>
    public PaymentTimingDecision? PaymentTimingDecision { get; set; }

    /// <summary>
    /// T181 (⚠ PARA) — when a payment below the refund minimum was last weighed
    /// (05 §12.7). Marketplace only: a P2P row stays NULL and is not weighed
    /// again. Nothing writes it yet (T200).
    /// </summary>
    public DateTime? RefundEvaluatedAt { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? ConfirmedAt { get; set; }

    // --- Navigation properties ---
    public Transaction Transaction { get; set; } = null!;
    public PaymentAddress? PaymentAddress { get; set; }
}
