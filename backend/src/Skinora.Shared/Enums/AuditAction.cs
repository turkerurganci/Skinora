namespace Skinora.Shared.Enums;

public enum AuditAction
{
    // Fon operasyonları
    WALLET_DEPOSIT,
    WALLET_WITHDRAW,
    WALLET_ESCROW_LOCK,
    WALLET_ESCROW_RELEASE,
    WALLET_REFUND,

    // Admin operasyonları
    DISPUTE_RESOLVED,
    MANUAL_REFUND,
    REFUND_BLOCKED,
    USER_BANNED,
    USER_UNBANNED,
    ROLE_CHANGED,
    SYSTEM_SETTING_CHANGED,

    // Güvenlik operasyonları
    WALLET_ADDRESS_CHANGED,

    // Fraud flag operasyonları (T54 — 02 §14.0, 03 §7-§8.2)
    FRAUD_FLAG_CREATED,
    FRAUD_FLAG_APPROVED,
    FRAUD_FLAG_REJECTED,
    FRAUD_FLAG_AUTO_HOLD,

    // Admin transaction lifecycle (T59 — 02 §7, 07 §9.20-§9.22, 03 §8.8)
    TRANSACTION_CANCELLED_ADMIN,
    EMERGENCY_HOLD_APPLIED,
    EMERGENCY_HOLD_RELEASED,

    // Settlement clearance (T129 fix round — 02 §4.5.1, 07 §9.22b). Written when
    // an admin closes an ESCALATED settlement in the seller's favour via AD32.
    // EntityType = "Transaction"; EntityId = Transaction.Id; OldValue captures
    // the escalation (reason + escalatedAt) the decision answers, NewValue the
    // stamped SettlementVerifiedAt, the acting admin and their reason.
    // ActorType = ADMIN. ADMIN_ACTION category — the human counterpart of a
    // clearance the automated check refused to make, so it sits with the other
    // money-releasing admin decisions rather than in the fund-movement stream.
    SETTLEMENT_CLEARED_ADMIN,

    // Blockchain reconciliation (T76 — 05 §3.3). The daily reconciliation
    // job emits one row per (scope, token) mismatch — scope ∈ {DepositAddress,
    // HotWallet, ColdWallet}. EntityType encodes the scope; EntityId carries
    // the address; NewValue is a JSON envelope {token, expected, actual,
    // delta, blockNumber}. Append-only; the audit trail is the durable
    // record even when the realtime SignalR push to admins is lost.
    RECONCILIATION_MISMATCH,

    // Hot wallet management (T77 — 05 §3.3). Admin-initiated hot→cold
    // operational consolidation. EntityType = "ColdWalletTransfer";
    // EntityId = ColdWalletTransfer.Id; NewValue is a JSON envelope
    // {token, amount, fromAddress, toAddress, txHash}. Logged from
    // HotWalletService alongside the ColdWalletTransfer ledger row so the
    // FUND_MOVEMENT queue mirrors customer-facing wallet activity.
    COLD_WALLET_TRANSFER_INITIATED,

    // Hot wallet management (T77 — 05 §3.3). Periodic monitor detected a
    // balance crossing an admin-configured threshold. EntityType =
    // "HotWallet"; EntityId = hot wallet address; NewValue is a JSON
    // envelope {token, direction (Upper|Lower), threshold, actual,
    // blockNumber}. SECURITY_EVENT category — sits alongside reconciliation
    // mismatches on the admin dashboard.
    HOT_WALLET_THRESHOLD_BREACHED,

    // Sanctions list management (T82 — 02 §21.1, 03 §11a.3, 07 §9.24).
    // Admin AD23 POST /admin/sanctions/addresses ile yeni adres eklediğinde
    // yazılır. EntityType = "SanctionedAddress"; EntityId = SanctionedAddress.Id
    // (Guid); NewValue is a JSON envelope {address, network, source, reason}.
    // SECURITY_EVENT category — wallet-address-changed / reconciliation-mismatch
    // ile aynı admin güvenlik kuyruğunda görünür.
    SANCTIONS_LIST_ADDRESS_ADDED,

    // Sanctions list management (T82 — 07 §9.25). Admin AD24
    // DELETE /admin/sanctions/addresses/:id ile satırı deaktive ettiğinde
    // yazılır. EntityType = "SanctionedAddress"; EntityId = SanctionedAddress.Id;
    // NewValue is a JSON envelope {address, source}. SECURITY_EVENT category.
    SANCTIONS_LIST_ADDRESS_REMOVED,

    // Platform maintenance / outage toggle (WP7 — 02 §3.3, 05 §4.4, 07 §10.2).
    // Written when an admin enters or leaves maintenance mode via
    // POST /admin/maintenance/freeze|resume. EntityType = "Maintenance";
    // EntityId = the new maintenance type ("PLATFORM_MAINTENANCE",
    // "STEAM_OUTAGE", "BLOCKCHAIN_DEGRADATION", "PLANNED_MAINTENANCE" or
    // "NONE" on resume); Old/NewValue capture the four platform.maintenance.*
    // settings plus the number of transactions frozen/resumed. ActorType = ADMIN.
    MAINTENANCE_MODE_CHANGED,

    // Restart-recovery auto timeout extension (WP16 — 05 §4.4:533-536). Written
    // once per restart-recovery pass when the detected outage window crosses the
    // RecoveryThresholdSeconds gate and active timeouts are extended. EntityType =
    // "SystemHeartbeat"; EntityId = "1" (the singleton that drove the outage
    // calculation); NewValue is a JSON envelope {outageSeconds, extendedCount,
    // rescheduledPaymentJobs}. ActorType = SYSTEM. ADMIN_ACTION category — sits
    // with MAINTENANCE_MODE_CHANGED so operators see automatic + manual downtime
    // handling on the same queue.
    TIMEOUT_AUTO_EXTENDED,

    // Platform health probe outage / recovery (WP16 — 05 §4.4, 02 §3.3). Written
    // once per state transition by the periodic health probe when a Steam /
    // blockchain sidecar crosses the consecutive-failure threshold (DEGRADED) or
    // recovers (RECOVERED). EntityType = "PlatformHealth"; EntityId = the
    // component ("STEAM" / "BLOCKCHAIN_TRON" / "BLOCKCHAIN_ETHEREUM" — one per
    // network since T148; earlier rows say "BLOCKCHAIN"); NewValue is a JSON envelope
    // {component, status, consecutiveFailures}. ActorType = SYSTEM. SECURITY_EVENT
    // category — sits beside the reconciliation operational alarms;
    // pairs 1:1 with the ADMIN_PLATFORM_OUTAGE admin notification.
    PLATFORM_OUTAGE_DETECTED,

    // Outbound row closure (T157 — 07 §9.32, DEPLOY_RUNBOOK §D adım 7.4). The
    // two-person tool that binds an on-chain hash to a Skinora Ethereum
    // outbound row after the signing service lost its journal. ⚠ PARA.
    // EntityType = "OutboundRowClosure"; EntityId = OutboundRowClosure.Id;
    // NewValue is a JSON envelope {blockchainTransactionId, transactionId,
    // type, toAddress, amount, token, txHash, reason}. ActorType = ADMIN.
    // FUND_MOVEMENT category: the step decides whether a payout/refund is
    // ever signed again.
    OUTBOUND_ROW_CLOSURE_PROPOSED,

    // T157 — a second admin approved the proposal and the row now carries the
    // chain's hash (DETECTED; the confirmation job takes over). Same envelope
    // plus {proposedByAdminId, chainContractRet}. ActorId = the approver.
    OUTBOUND_ROW_CLOSURE_APPROVED,

    // T157 — a proposal was rejected or withdrawn; the row is untouched.
    // NewValue = {txHash, note}. ActorId = whoever decided (may be the
    // proposer withdrawing it).
    OUTBOUND_ROW_CLOSURE_REJECTED,

    // T157 — an approval the service refused for a reason a reviewer should
    // see: the same admin, a hash that differs from the proposal, a hash the
    // chain does not show as final and successful. NewValue = {code, txHash}.
    // SECURITY_EVENT category.
    OUTBOUND_ROW_CLOSURE_REFUSED,

    // T169 — an admin approved an outbound payout/refund row for sending while
    // the launch gate outbound.auto_send_enabled is false (07 §9.35 AD41).
    // ⚠ PARA. EntityType = "BlockchainTransaction"; EntityId = its Id;
    // NewValue = {blockchainTransactionId, transactionId, network, type, token,
    // amount, gasFee, toAddress, retryCount}. ActorType = ADMIN.
    // FUND_MOVEMENT category: the approval lets the money leave.
    OUTBOUND_TRANSFER_APPROVED,

    // T169a — an admin let a refund held by its network's deposit refund
    // daily limit (blockchain.*.deposit_refund_daily_limit_usdt, 08 §3.3c)
    // past the limit (07 §9.35 AD42). ⚠ PARA. EntityType =
    // "BlockchainTransaction"; EntityId = its Id; NewValue = {blockchainTransactionId,
    // transactionId, network, type, token, amount, toAddress, limitUsdt,
    // usedLast24hUsdt, heldAt}. ActorType = ADMIN. FUND_MOVEMENT category:
    // the release lets the money leave.
    DEPOSIT_REFUND_LIMIT_RELEASED,

    // T172t — a seller payout that was never sent was closed for good because
    // its transaction went the refund way (a buyer-favour ruling, a settlement
    // reversal). ⚠ PARA. EntityType = "BlockchainTransaction"; EntityId = its
    // Id; NewValue = {blockchainTransactionId, transactionId, network, type,
    // token, amount, toAddress, approvedAt}. ActorType = ADMIN (the ruling) or
    // SYSTEM (the dispatcher). FUND_MOVEMENT category: the seller is not paid.
    SELLER_PAYOUT_CLOSED_FOR_REFUND,

    // T182 — marketplace (06 §9.9). The values exist from T182 on; the tasks
    // that make the decisions write them. ADMIN_ACTION category unless noted.
    // A listing review was approved (T192).
    MARKETPLACE_LISTING_APPROVED,

    // A listing review was rejected (T192).
    MARKETPLACE_LISTING_REJECTED,

    // An admin removed a listing (T192).
    MARKETPLACE_LISTING_REMOVED,

    // A seller review was decided, or a rejection was turned into an approval (T192).
    MARKETPLACE_SELLER_REVIEW_DECIDED,

    // An order still waiting for the seller was cancelled (T206); after the
    // approval it is TRANSACTION_CANCELLED_ADMIN.
    MARKETPLACE_ORDER_CANCELLED_ADMIN,

    // ⚠ PARA — "in time" or "refund" for a payment whose block time is unknown
    // (T200); carries the amount, the transaction hash and the reason.
    MARKETPLACE_PAYMENT_TIMING_DECIDED,

    // The payout queue limit or the order cap closed or reopened a network
    // (T204). ActorType = SYSTEM. SECURITY_EVENT category.
    MARKETPLACE_NETWORK_GATE_CHANGED,

    // T179 — an admin asked to send a FAILED outbound row again; the chain and
    // the signing journal were read and show it never moved money (07 §9.37
    // AD68). ⚠ PARA. EntityType = "OutboundRowRetry"; EntityId = its Id;
    // NewValue = the row, the reason and the evidence. ActorType = ADMIN.
    OUTBOUND_ROW_RETRY_PROPOSED,

    // T179 — a DIFFERENT admin approved; the row is PENDING again without its
    // old hash and stamps (07 §9.37 AD69). NewValue also carries what the row
    // held before and the evidence read at the approval. ActorId = the approver.
    OUTBOUND_ROW_RETRY_APPROVED,

    // T179 — a request was rejected or withdrawn; the row is untouched.
    OUTBOUND_ROW_RETRY_REJECTED,

    // T179 — the tool refused a request or an approval on its rules or its
    // evidence (same admin, row changed, money left or may have left, unmatched
    // transfer on chain, contradicting evidence). NewValue = {code, …}. When no
    // request exists yet, EntityType = "BlockchainTransaction".
    // SECURITY_EVENT category.
    OUTBOUND_ROW_RETRY_REFUSED,

    // T179 — two people settled an outbound row whose outcome was unknown, with
    // scripts/db/settle-outbound-row.sql (DEPLOY_RUNBOOK §S). Only that script
    // writes it. EntityType = "BlockchainTransaction"; OldValue = the row
    // before; NewValue = the result, the hash, both admins and the evidence.
    OUTBOUND_ROW_SETTLED
}
