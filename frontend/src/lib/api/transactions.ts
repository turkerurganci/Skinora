import { apiClient } from "./client";
import type { PagedResult } from "@/types/api";
import type {
  BlockchainNetwork,
  BuyerIdentificationMethod,
  DisputeType,
  StablecoinType,
  TransactionStatus,
} from "@/types/enums";
import type { ExtendedStatus } from "@/components/common";

/**
 * Tab filter for T1 — `GET /transactions?tab=` (07 §7.1).
 */
export type TransactionListTab = "active" | "completed" | "cancelled";

/**
 * Active-timeout block (07 §7.1). The backend resolves the 06 §3.5 state →
 * deadline matrix server-side and emits `null` for terminal / matrix-blank
 * states — the client only renders a countdown when this is present.
 */
export interface TransactionListActiveTimeout {
  type: string;
  expiresAt: string;
  remainingSeconds: number;
  warningThresholdPercent: number;
}

/**
 * Counterparty snapshot (07 §7.1). Null when the other party has not joined
 * yet (OPEN_LINK pre-acceptance + seller-side CREATED rows with no buyer).
 * The backend suppresses the field entirely with `WhenWritingNull`, so the
 * client must treat `undefined` as "no counterparty yet".
 */
export interface TransactionListCounterparty {
  steamId: string;
  displayName: string;
  avatarUrl?: string;
}

/**
 * One row of the T1 list (07 §7.1). `status` is a string projection rather
 * than `TransactionStatus` because the backend overlays `EMERGENCY_HOLD` on
 * top of any active state — `ExtendedStatus` matches that union.
 *
 * `price` is a string ("100.00") to preserve scale-6 decimal semantics
 * across the JSON boundary; format helpers append the stablecoin label.
 */
export interface TransactionListItem {
  id: string;
  itemName: string;
  itemImageUrl?: string;
  status: ExtendedStatus;
  price: string;
  stablecoin: StablecoinType;
  counterparty?: TransactionListCounterparty;
  userRole: "seller" | "buyer";
  activeTimeout?: TransactionListActiveTimeout;
  createdAt: string;
  /**
   * T172i K2 — while the row still awaits payment, the type of the latest
   * rejected payment (07 §7.5 paymentEvents type). Absent otherwise.
   */
  paymentIssue?: string;
  /** T172i Orta 14 — listed Steam asset id; seller rows only. */
  itemAssetId?: string;
}

export interface TransactionListQuery {
  tab: TransactionListTab;
  page?: number;
  pageSize?: number;
}

export function listTransactions(
  query: TransactionListQuery,
): Promise<PagedResult<TransactionListItem>> {
  const params = new URLSearchParams({ tab: query.tab });
  if (query.page !== undefined) params.set("page", String(query.page));
  if (query.pageSize !== undefined) params.set("pageSize", String(query.pageSize));
  return apiClient<PagedResult<TransactionListItem>>(`/transactions?${params.toString()}`);
}

// ---------- GET /transactions/eligibility (07 §7.3) ----------

export interface EligibilityConcurrentLimit {
  current: number;
  max: number;
}

export interface EligibilityCancelCooldown {
  active: boolean;
  expiresAt: string | null;
}

export interface EligibilityNewAccountLimit {
  isNewAccount: boolean;
  current: number | null;
  max: number | null;
}

/**
 * Eligibility envelope returned by `GET /transactions/eligibility` (07 §7.3).
 *
 * `reasons` is the canonical source for the S06 "Form Öncesi Engeller" panel
 * (04 §7.2): each string is one of the codes defined by the backend
 * `TransactionErrorCodes.EligibilityReasons` static class — i.e.
 * MOBILE_AUTHENTICATOR_REQUIRED, ACCOUNT_FLAGGED, CANCEL_COOLDOWN_ACTIVE,
 * CONCURRENT_LIMIT_REACHED, NEW_ACCOUNT_LIMIT_REACHED,
 * PAYOUT_ADDRESS_COOLDOWN_ACTIVE, SELLER_WALLET_ADDRESS_MISSING.
 *
 * Backend omits the field with `WhenWritingNull` when the user is eligible,
 * so the client must treat `undefined` as "no blockers".
 */
export interface EligibilityResponse {
  eligible: boolean;
  mobileAuthenticatorActive: boolean;
  concurrentLimit: EligibilityConcurrentLimit;
  cancelCooldown: EligibilityCancelCooldown;
  newAccountLimit: EligibilityNewAccountLimit;
  reasons?: string[];
  /**
   * Days left in Steam's 15-day trade wait (08 §2.2a). Present exactly when
   * `reasons` carries `STEAM_ACCOUNT_TOO_NEW`, absent otherwise — the other
   * gates end by doing something, not by waiting, so a day count next to them
   * would name a deadline that does not exist.
   */
  steamAccountRemainingDays?: number;
}

export function getEligibility(): Promise<EligibilityResponse> {
  return apiClient<EligibilityResponse>("/transactions/eligibility");
}

// ---------- GET /transactions/params (07 §7.4) ----------

export interface PaymentTimeoutWindow {
  minHours: number;
  maxHours: number;
  defaultHours: number;
}

/**
 * Form parameters envelope returned by `GET /transactions/params` (07 §7.4).
 *
 * `minPrice` / `maxPrice` are strings to preserve scale-2 decimal fidelity
 * across the JSON boundary. `commissionRate` is a fraction (0.02 → 2%).
 */
export interface TransactionParamsResponse {
  minPrice: string;
  maxPrice: string;
  commissionRate: number;
  paymentTimeout: PaymentTimeoutWindow;
  openLinkEnabled: boolean;
  supportedStablecoins: StablecoinType[];
  /**
   * T148/T156 — networks open for a NEW transaction right now (07 §7.4):
   * service configured and not under a health freeze, enum order. The wizard
   * offers only these (11 T156: "satıcının ağ seçimi supportedNetworks ile
   * süzülür"); a network missing from the list is not shown at all.
   */
  supportedNetworks: BlockchainNetwork[];
  /**
   * T169 — a network's own minimum price (TRON 50.00 — proje sahibi kararı
   * 2026-10-21). Below it the wizard shows the network disabled; the create
   * endpoint would answer 422 `NETWORK_MIN_AMOUNT_NOT_MET`. Absent on an older
   * backend = no network minimum.
   */
  networkMinPrices?: NetworkMinPrice[];
}

/** One element of `networkMinPrices` (07 §7.4, T169). */
export interface NetworkMinPrice {
  network: string;
  minPrice: string;
}

export function getTransactionParams(): Promise<TransactionParamsResponse> {
  return apiClient<TransactionParamsResponse>("/transactions/params");
}

// ---------- POST /transactions (07 §7.2) ----------

/**
 * Request body for `POST /transactions` (07 §7.2). `buyerSteamId` is only
 * required when `buyerIdentificationMethod === STEAM_ID`; for `OPEN_LINK` the
 * field is omitted entirely (backend rejects the combination).
 */
export interface CreateTransactionRequest {
  itemAssetId: string;
  stablecoin: StablecoinType;
  price: string;
  paymentTimeoutHours: number;
  buyerIdentificationMethod: BuyerIdentificationMethod;
  buyerSteamId?: string;
  /**
   * T147/T156 — networks the listing accepts (07 §7.2), at least one, no
   * duplicates. Always sent by this client; the server's "missing means
   * [TRON]" fallback is for the pre-T156 client only.
   */
  acceptedNetworks: BlockchainNetwork[];
}

/**
 * Response body for `POST /transactions` (07 §7.2). When the transaction is
 * auto-flagged by fraud rules the response contains `status: "FLAGGED"` +
 * `flagReason: "PRICE_DEVIATION"`; the form treats this as a successful
 * creation and redirects to the detail page where the FLAGGED banner shows.
 */
export interface CreateTransactionResponse {
  id: string;
  status: TransactionStatus;
  inviteUrl: string;
  createdAt: string;
  flagReason?: string;
}

export function createTransaction(
  body: CreateTransactionRequest,
): Promise<CreateTransactionResponse> {
  return apiClient<CreateTransactionResponse>("/transactions", {
    method: "POST",
    body: JSON.stringify(body),
  });
}

// ---------- GET /transactions/:id (07 §7.5, T5 / T90 detail page) ----------

export interface TransactionDetailItem {
  assetId?: string;
  name: string;
  type?: string;
  imageUrl?: string;
  wear?: string;
}

export interface TransactionDetailParty {
  steamId?: string;
  displayName: string;
  avatarUrl?: string;
  reputationScore?: number | null;
  completedTransactionCount?: number;
}

/**
 * Timeout block (07 §7.5). When `frozen` is true, the countdown stops
 * decrementing and 04 §7.3 EMERGENCY_HOLD / maintenance freeze banners
 * take over. `warningThresholdPercent` is the boundary (1-100) at which
 * the C02 timer flips red.
 */
export interface TransactionDetailTimeout {
  type: string;
  expiresAt: string;
  remainingSeconds: number;
  warningThresholdPercent?: number | null;
  frozen: boolean;
  frozenReason?: string | null;
  frozenAt?: string | null;
}

export interface TransactionDetailPayment {
  /** Deposit address in display form (EIP-55 on Ethereum — 06 §1.4). */
  address: string;
  /** The exact amount to send, 2 decimals (T144); shown verbatim. */
  expectedAmount: string;
  stablecoin: StablecoinType;
  /**
   * T156 — machine value (`"TRON"` / `"ETHEREUM"`, 07 §1.3); the label and the
   * explorer link are built on the client. Typed as string because it crosses
   * the wire: read it through `parseNetwork`.
   */
  network: string;
  status?: string | null;
  txHash?: string | null;
  confirmedAt?: string | null;
}

export interface TransactionDetailSellerPayout {
  grossAmount: string;
  gasFee: string;
  gasFeeFromCommission: string;
  gasFeeFromSeller: string;
  netAmount: string;
  walletAddress: string;
  txHash: string;
  sentAt: string;
}

export interface TransactionDetailRefund {
  originalAmount: string;
  gasFee: string;
  netRefundAmount: string;
  refundAddress: string;
  txHash?: string | null;
  refundedAt?: string | null;
}

export interface TransactionDetailCancelInfo {
  cancelledBy: string;
  reason: string;
  cancelledAt: string;
  /** T229 — true only once the refund is final on chain (`refundStatus` = CONFIRMED). */
  paymentRefunded: boolean;
  /**
   * T229 (07 §7.5) — where the refund of the accepted payment stands. Absent
   * when no payment was accepted, so there is nothing to refund.
   */
  refundStatus?: "NOT_OPENED" | "PENDING" | "CONFIRMED" | "FAILED";
  /**
   * WP2c — status the flow held when it was cancelled (07 §7.5), derived
   * backend-side from the recorded transition. Drives the timeline red X
   * position (04 §C05). Absent for a record with no history row.
   */
  statusAtCancellation?: string;
}

export interface TransactionDetailFlagInfo {
  flagType: string;
  message: string;
}

export interface TransactionDetailHoldInfo {
  previousStatus: string;
  frozenAt: string;
  message: string;
}

export interface TransactionDetailDispute {
  id: string;
  type: string;
  status: string;
  autoCheckResult?: string | null;
  canSubmitTxHash: boolean;
  canEscalate: boolean;
  createdAt: string;
}

/**
 * One `networkQuotes` element (07 §1.3, §7.5): `networkFeeAmount` is TRON's
 * network fee line (what acceptance would fix now) and `"0.00"` on Ethereum;
 * `totalAmount` = price + commission + that line. Both 2-decimal strings,
 * rendered exactly as received — the client never adds them up itself.
 */
export interface TransactionNetworkQuote {
  network: string;
  networkFeeAmount: string;
  totalAmount: string;
  /**
   * T169 — set (`NETWORK_MIN_AMOUNT_NOT_MET`) when the price is below this
   * network's own minimum (`minAmount`): accepting on it would be refused, so
   * the accept form shows it disabled. Omitted on a network the buyer can pick.
   */
  unavailableReason?: string;
  minAmount?: string;
}

export interface TransactionDetailInviteInfo {
  inviteUrl: string;
  buyerRegistered: boolean;
  buyerNotified: boolean;
}

/**
 * Payment edge case event (07 §7.5 paymentEvents). T172i K2 — filled from the
 * ledger: one entry per rejected incoming transfer (or refund), with the
 * incoming side (`receivedAmount`, `incomingTxHash`) and the refund side
 * (`refundAmount` net, `refundFee` deducted, `refundStatus`, `refundTxHash`).
 * `refundStatus` absent = no refund was queued (the money waits for an admin).
 */
export interface TransactionDetailPaymentEvent {
  type: "INCORRECT_AMOUNT" | "EXCESS_AMOUNT" | "WRONG_TOKEN" | "LATE_PAYMENT" | string;
  receivedAmount?: string | null;
  expectedAmount?: string | null;
  refundTxHash?: string | null;
  occurredAt: string;
  incomingTxHash?: string | null;
  refundAmount?: string | null;
  refundFee?: string | null;
  refundStatus?: "PENDING" | "CONFIRMED" | "FAILED" | string | null;
  refundedAt?: string | null;
  /**
   * T172i S1-1 — the token this event's money moved in: the transaction's
   * stablecoin, or for WRONG_TOKEN the one that actually arrived (and is
   * refunded). Absent = a token outside the allowlist; `tokenContract` then
   * still names its contract.
   */
  token?: string | null;
  tokenContract?: string | null;
}

/**
 * Authoritative action surface (07 §7.5 availableActions). The detail page
 * mirrors these flags onto the conditional buttons in 04 §7.3 — the client
 * never re-derives them locally, server is the source of truth (mobile
 * authenticator, cooldown, Steam ID match etc. all roll into these).
 *
 * `requiresLogin` is only set on the public surface; authenticated callers
 * receive the four boolean flags instead.
 */
export interface TransactionDetailAvailableActions {
  canAccept: boolean;
  /**
   * T135 — seller readiness confirmation (03 §2.3). True only for the seller in
   * ACCEPTED. Server-derived: it already encodes the party check, so the panel
   * never re-derives "am I the seller and is this the right state".
   */
  canConfirmReady?: boolean | null;
  /**
   * T135 — buyer receipt confirmation (03 §3.5). True only for the buyer in
   * PAYMENT_RECEIVED. Absent (undefined) on the public / prospective-buyer
   * envelope, exactly like the other party-only flags.
   */
  canConfirmReceipt?: boolean | null;
  canCancel?: boolean | null;
  canDispute?: boolean | null;
  /**
   * WP6a — the dispute types the server will actually accept right now
   * (07 §7.5, added in WP5). Absent on responses that predate it; the form
   * falls back to offering all three in that case.
   */
  disputableTypes?: DisputeType[] | null;
  canEscalate?: boolean | null;
  requiresLogin?: boolean | null;
}

/**
 * Full T5 response (07 §7.5). Fields beyond `id/status/item/price/stablecoin/seller`
 * are conditional — see the spec table. `userRole` is null for the public
 * unauthenticated surface; the page uses that as the public/auth switch.
 */
export interface TransactionDetailResponse {
  id: string;
  status: ExtendedStatus;
  userRole?: "seller" | "buyer" | null;
  item: TransactionDetailItem;
  price: string;
  stablecoin: StablecoinType;
  commissionRate?: number | null;
  commissionAmount?: string | null;
  totalAmount?: string | null;
  seller: TransactionDetailParty;
  buyer?: TransactionDetailParty | null;
  timeout?: TransactionDetailTimeout | null;
  payment?: TransactionDetailPayment | null;
  sellerPayout?: TransactionDetailSellerPayout | null;
  refund?: TransactionDetailRefund | null;
  cancelInfo?: TransactionDetailCancelInfo | null;
  flagInfo?: TransactionDetailFlagInfo | null;
  holdInfo?: TransactionDetailHoldInfo | null;
  dispute?: TransactionDetailDispute | null;
  inviteInfo?: TransactionDetailInviteInfo | null;
  paymentEvents?: TransactionDetailPaymentEvent[] | null;
  deliveredBuyerAssetId?: string | null;
  /**
   * T147 — the network the buyer pays on, as the machine value. Set from
   * acceptance on; absent before (then `acceptedNetworks` / `networkQuotes`
   * answer).
   */
  network?: string | null;
  /**
   * T149 — the network fee line fixed at acceptance, 2 decimals (TRON's
   * sweep cost; `"0.00"` on Ethereum). Shown verbatim; never recomputed.
   */
  networkFeeAmount?: string | null;
  /** T147 — before acceptance: the networks the listing accepts (enum order). */
  acceptedNetworks?: string[] | null;
  /**
   * T147/T149 — before acceptance, per network, what the buyer would pay on
   * it (07 §7.5). Authenticated views only.
   */
  networkQuotes?: TransactionNetworkQuote[] | null;
  /**
   * Steam trade deep link (07 §7.5). v3.0: populated only in PAYMENT_RECEIVED
   * for the SELLER, where it is the buyer's own trade URL — the platform builds
   * no offer of its own (02 §2.2 step 6). Null in every other state, in the
   * buyer's view, and on the public surface. The field name predates the pivot
   * and is part of the JSON contract, so it stays.
   */
  steamTradeOfferUrl?: string | null;
  /**
   * T135 — whether the delivery baseline could be taken when the seller
   * confirmed readiness (07 §7.5, 03 §2.3 step 3). `false` means the 02 §9.2
   * inventory-evidence path is closed for this transaction and delivery can
   * only be proven by the buyer's own "Teslim Aldım".
   *
   * `undefined` is NOT `false`: before the seller confirms, the buyer's
   * inventory has never been read, so the server suppresses the field. The
   * panel must branch on `=== false`, never on falsiness.
   */
  buyerInventoryVisible?: boolean | null;
  /**
   * T172g (07 §7.5, §7.6c) — when Steam first rejected the buyer's stored trade
   * link (the buyer regenerated it). Buyer's view only, and only in the states
   * where `PUT /transactions/:id/buyer-trade-url` accepts a new link; absent
   * once a new link is saved. While set, delivery checks and payout wait.
   */
  buyerTradeUrlInvalidSince?: string | null;
  availableActions: TransactionDetailAvailableActions;
  createdAt?: string | null;
  updatedAt?: string | null;
}

export function getTransactionDetail(id: string): Promise<TransactionDetailResponse> {
  return apiClient<TransactionDetailResponse>(`/transactions/${encodeURIComponent(id)}`);
}

/**
 * Resolve an OPEN_LINK invite by its opaque token (07 §7.5a, F-INVITE-01).
 * Returns the same {@link TransactionDetailResponse} shape as the id route:
 * unauthenticated callers get the trimmed public surface (`userRole: null`,
 * `requiresLogin: true`); an authenticated token holder who is not yet a
 * party becomes a prospective buyer (`userRole: "buyer"`, `canAccept: true`).
 * Acceptance still goes through the id-based {@link acceptTransaction}.
 */
export function getTransactionByInvite(token: string): Promise<TransactionDetailResponse> {
  return apiClient<TransactionDetailResponse>(
    `/transactions/by-invite/${encodeURIComponent(token)}`,
  );
}

// ---------- POST /transactions/:id/accept (07 §7.6) ----------

export interface AcceptTransactionRequest {
  refundWalletAddress: string;
  /**
   * T119a — mandatory as of v3.0 (07 §7.6). In the P2P model the seller sends
   * the item straight to this address (02 §2.2 step 6), so it is collected at
   * acceptance time. Must belong to the accepting buyer's own Steam account,
   * otherwise the backend answers 400 INVALID_TRADE_URL.
   */
  steamTradeUrl: string;
  /**
   * T147/T156 — the network the buyer pays on: one of the listing's
   * `acceptedNetworks` (07 §7.6). Always sent by this client.
   */
  network: BlockchainNetwork;
  /**
   * T156 verification — the buyer's second confirmation for an Ethereum refund
   * address without an EIP-55 checksum (07 §7.6). Without it the server answers
   * 400 INVALID_WALLET_ADDRESS (`details.reason = "CHECKSUM_CONFIRMATION_REQUIRED"`).
   * Ignored on TRON.
   */
  confirmLowercase?: boolean;
}

export interface AcceptTransactionResponse {
  status: TransactionStatus;
  acceptedAt: string;
  network?: string;
  totalAmount?: string;
  networkFeeAmount?: string;
}

export function acceptTransaction(
  id: string,
  body: AcceptTransactionRequest,
): Promise<AcceptTransactionResponse> {
  return apiClient<AcceptTransactionResponse>(`/transactions/${encodeURIComponent(id)}/accept`, {
    method: "POST",
    body: JSON.stringify(body),
  });
}

// ---------- POST /transactions/:id/confirm-ready (07 §7.6a) ----------

/**
 * Response body for `POST /transactions/:id/confirm-ready` (07 §7.6a, T123).
 *
 * `buyerInventoryVisible` is returned on EVERY response, not only when false:
 * the seller is being told which of the two 02 §9.2 evidence paths exists for
 * this transaction, and a field that appears only in the bad case is one the
 * client can forget to read. `false` is NOT a failure — the transaction
 * advances either way; it means delivery can afterwards only be proven by the
 * buyer's own confirmation. The same fact is mirrored onto the detail envelope
 * (`buyerInventoryVisible`, 07 §7.5) so it survives a reload and reaches the
 * buyer, who is the party that carries the resulting obligation.
 */
export interface ConfirmReadyResponse {
  status: TransactionStatus;
  sellerReadyConfirmedAt: string;
  paymentDeadline: string;
  buyerInventoryVisible: boolean;
}

/**
 * 03 §2.3 — the seller asserts the item is still sendable. No request body: the
 * seller is asserting a fact the platform verifies itself (item still in the
 * inventory and tradeable, buyer's Mobile Authenticator active, buyer's
 * inventory baseline), so there is nothing for them to submit.
 *
 * Error codes (07 §7.6a): `ITEM_NO_LONGER_AVAILABLE` (409),
 * `INVENTORY_PRIVATE` (422), `BUYER_MOBILE_AUTHENTICATOR_INACTIVE` (403),
 * `STEAM_UNAVAILABLE` (503), `INVALID_STATE_TRANSITION` (409),
 * `NOT_A_PARTY` (403).
 */
export function confirmReady(id: string): Promise<ConfirmReadyResponse> {
  return apiClient<ConfirmReadyResponse>(`/transactions/${encodeURIComponent(id)}/confirm-ready`, {
    method: "POST",
  });
}

// ---------- POST /transactions/:id/confirm-receipt (07 §7.6b) ----------

/**
 * Response body for `POST /transactions/:id/confirm-receipt` (07 §7.6b, T126).
 * `evidence` carries the 02 §9.2 flags recorded on the transaction as names —
 * a buyer-driven confirmation always contains `BUYER_CONFIRMED`.
 */
export interface ConfirmReceiptResponse {
  status: TransactionStatus;
  deliveryVerifiedAt: string;
  evidence: string[];
}

/**
 * 03 §3.5 — the buyer confirms the item arrived. No request body. The
 * confirmation is against the buyer's own interest (once given, the payout goes
 * to the seller), which is why it is sufficient proof on its own (06 §2.24) and
 * why the UI asks for an explicit confirmation before sending it.
 *
 * Idempotent (07 §7.6b): repeating it on an already-delivered transaction
 * returns 200 with the current state rather than a conflict, so a double click
 * or a retry after a dropped response is not an error path.
 *
 * Error codes: `INVALID_STATE_TRANSITION` (409), `NOT_A_PARTY` (403).
 */
export function confirmReceipt(id: string): Promise<ConfirmReceiptResponse> {
  return apiClient<ConfirmReceiptResponse>(
    `/transactions/${encodeURIComponent(id)}/confirm-receipt`,
    { method: "POST" },
  );
}

// ---------- PUT /transactions/:id/buyer-trade-url (07 §7.6c) ----------

export interface UpdateBuyerTradeUrlResponse {
  status: TransactionStatus;
  /** The normalized link that was stored. */
  tradeUrl: string;
  updatedAt: string;
}

/**
 * T172g — the buyer replaces the trade link stored at acceptance after Steam
 * rejected it. Validated like acceptance (07 §7.6 md.2–md.3).
 *
 * Error codes: `INVALID_TRADE_URL` (400 malformed / 422 another account's
 * link), `NOT_A_PARTY` (403), `MOBILE_AUTHENTICATOR_REQUIRED` (403),
 * `INVALID_STATE_TRANSITION` / `TRANSACTION_ON_HOLD` /
 * `TRANSACTION_ROWVERSION_MISMATCH` (409), `STEAM_UNAVAILABLE` (503).
 */
export function updateBuyerTradeUrl(
  id: string,
  tradeUrl: string,
): Promise<UpdateBuyerTradeUrlResponse> {
  return apiClient<UpdateBuyerTradeUrlResponse>(
    `/transactions/${encodeURIComponent(id)}/buyer-trade-url`,
    { method: "PUT", body: JSON.stringify({ tradeUrl }) },
  );
}

// ---------- POST /transactions/:id/cancel (07 §7.7) ----------

export interface CancelTransactionRequest {
  reason: string;
}

export interface CancelTransactionResponse {
  status: TransactionStatus;
  cancelledAt: string;
  paymentRefunded: boolean;
}

export function cancelTransaction(
  id: string,
  body: CancelTransactionRequest,
): Promise<CancelTransactionResponse> {
  return apiClient<CancelTransactionResponse>(`/transactions/${encodeURIComponent(id)}/cancel`, {
    method: "POST",
    body: JSON.stringify(body),
  });
}
