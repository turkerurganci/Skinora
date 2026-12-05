using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Shared.Events;

/// <summary>
/// Emitted by the T72 amount validation pipeline when a deposit address
/// receives a supported stablecoin that is different from the expected token
/// for the transaction (02 §4.4 "Yanlış token (desteklenen TRC-20)",
/// 08 §3.4 wrong-token table).
/// </summary>
/// <remarks>
/// Refund flow: a <c>WRONG_TOKEN_REFUND</c> BlockchainTransaction row is
/// queued at <c>Status=PENDING</c> with <c>Token</c> set to the
/// <em>expected</em> stablecoin (06 §3.8 token semantiği note) and
/// <c>ActualTokenAddress</c> carrying the wrong contract. T73 sidecar
/// consumer dispatches the actual TRC-20 transfer. Sub-threshold cases emit
/// <see cref="RefundBlockedAdminAlertEvent"/> instead.
///
/// <para>
/// The services report a wrong token only for a transfer that is already
/// final (TRON <c>only_confirmed=true</c> + solidity node, Ethereum
/// <c>finalized</c>), and no later event confirms it — since T172f the
/// backend writes <c>WRONG_TOKEN_INCOMING</c> at <c>Status=CONFIRMED</c>
/// (before T172f it stayed DETECTED and the deposit reconciliation missed it).
/// </para>
/// </remarks>
/// <param name="EventId">Outbox-level event identifier.</param>
/// <param name="TransactionId">Transaction the wrong token applies to.</param>
/// <param name="BuyerId">Buyer user id (notification recipient).</param>
/// <param name="RefundTransactionId">
/// Identifier of the <c>WRONG_TOKEN_REFUND</c> BlockchainTransaction row
/// queued for T73 dispatch.
/// </param>
/// <param name="ExpectedStablecoin">Token the transaction was billed for.</param>
/// <param name="ActualStablecoin">Token the buyer actually sent.</param>
/// <param name="ActualContractAddress">Contract address of the wrong token.</param>
/// <param name="ReceivedAmount">Confirmed on-chain amount in the wrong token's base units.</param>
/// <param name="SourceAddress">Sender of the inbound transfer (evidence only — since T147 the refund goes to <c>RefundAddress</c>, 11 §F8 K9).</param>
/// <param name="TxHash">Inbound transaction hash for cross-reference.</param>
/// <param name="OccurredAt">UTC timestamp the event was committed.</param>
/// <param name="RefundAddress">
/// T147 (11 §F8 K9) — where the refund is actually sent: the buyer's refund
/// address on the transaction's network, fixed at acceptance. Null only on an
/// event written before T147, whose refund went to <c>SourceAddress</c>.
/// </param>
/// <param name="RefundAmount">
/// T159a (owner decision 2026-10-20, 02 §4.7 / 08 §3.4) — what the buyer
/// actually receives: the refunded base minus the refund's own network fee
/// (<c>GasFee</c>), i.e. the queued refund row's <c>Amount</c>. Null only on
/// an event written before T159a, whose refund was sent gross.
/// </param>
/// <param name="GasFee">
/// T159a — the refund's network fee deducted from the refunded base (the same
/// estimate snapshotted onto the refund row's <c>GasFee</c>). Null only on an
/// event written before T159a.
/// </param>
public record WrongTokenRefundRequestedEvent(
    Guid EventId,
    Guid TransactionId,
    Guid BuyerId,
    Guid RefundTransactionId,
    StablecoinType ExpectedStablecoin,
    StablecoinType ActualStablecoin,
    string ActualContractAddress,
    decimal ReceivedAmount,
    string SourceAddress,
    string TxHash,
    DateTime OccurredAt,
    string? RefundAddress = null,
    decimal? RefundAmount = null,
    decimal? GasFee = null) : IDomainEvent;
