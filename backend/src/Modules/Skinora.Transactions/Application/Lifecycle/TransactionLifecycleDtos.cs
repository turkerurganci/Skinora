using System.Text.Json.Serialization;
using Skinora.Shared.Enums;

namespace Skinora.Transactions.Application.Lifecycle;

// ---------- GET /transactions/eligibility (07 §7.3) ----------

/// <summary>
/// Eligibility envelope returned by <c>GET /transactions/eligibility</c> (07 §7.3).
///
/// <para>
/// <c>SteamAccountRemainingDays</c> is the only reason-scoped number in this
/// envelope: it is populated exactly when <c>Reasons</c> carries
/// <c>STEAM_ACCOUNT_TOO_NEW</c> and is null otherwise.
///
/// Why it exists: the 15-day wait is the only gate here that the seller can
/// neither shorten nor watch. "Steam blocks the first 15 days" never says when
/// that ends. The value is already computed one layer down
/// (<see cref="SteamTradeEligibilityResult.RemainingDays"/>), and it was being
/// discarded at this boundary.
/// </para>
/// </summary>
public sealed record EligibilityDto(
    bool Eligible,
    bool MobileAuthenticatorActive,
    EligibilityConcurrentLimit ConcurrentLimit,
    EligibilityCancelCooldown CancelCooldown,
    EligibilityNewAccountLimit NewAccountLimit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Reasons,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SteamAccountRemainingDays = null);

public sealed record EligibilityConcurrentLimit(int Current, int Max);

public sealed record EligibilityCancelCooldown(bool Active, DateTime? ExpiresAt);

public sealed record EligibilityNewAccountLimit(bool IsNewAccount, int? Current, int? Max);

// ---------- GET /transactions/params (07 §7.4) ----------

/// <summary>
/// Form parameters envelope returned by <c>GET /transactions/params</c> (07 §7.4).
/// Prices are emitted as strings to preserve scale-2 fidelity; commission rate
/// is a fraction (0.02) per the M1 closure.
/// </summary>
public sealed record TransactionParamsDto(
    string MinPrice,
    string MaxPrice,
    decimal CommissionRate,
    PaymentTimeoutWindowDto PaymentTimeout,
    bool OpenLinkEnabled,
    IReadOnlyList<string> SupportedStablecoins,
    // T148 (07 §1.3) — networks open for a new transaction ("TRON" /
    // "ETHEREUM"): a configured service that is not in a health freeze.
    IReadOnlyList<string> SupportedNetworks,
    // T169 — per network, its own minimum price (TRON 50.00); a network not
    // listed has none beyond MinPrice. The wizard disables a network whose
    // minimum the price misses (create would answer NETWORK_MIN_AMOUNT_NOT_MET).
    IReadOnlyList<NetworkMinPriceDto>? NetworkMinPrices = null);

public sealed record PaymentTimeoutWindowDto(int MinHours, int MaxHours, int DefaultHours);

/// <summary>One element of <c>networkMinPrices</c> (07 §7.4, T169).</summary>
public sealed record NetworkMinPriceDto(string Network, string MinPrice);

// ---------- POST /transactions (07 §7.2) ----------

/// <summary>
/// Request body for <c>POST /transactions</c> (07 §7.2).
///
/// <para>
/// Carries NO payout address. The seller's payout address on every accepted
/// network is read from the profile (the seller's <c>UserWalletAddress</c>
/// PAYOUT row on that network, written only by U3
/// <c>PUT /users/me/wallet/seller</c>) so that the two controls 02 §12.3
/// assigns to it — Steam re-authentication and the
/// <c>wallet.payout_address_cooldown_hours</c> window — actually guard the
/// value that gets paid. While this record carried the address, both controls
/// sat on the profile write path and the body bypassed them.
/// </para>
/// <para>
/// <paramref name="AcceptedNetworks"/> (T147, 07 §1.3): the networks the
/// listing accepts — enum names, at least one, no repeats. Omitted means
/// <c>["TRON"]</c> (<see cref="TransactionNetworks.Default"/>, ⚠).
/// </para>
/// </summary>
public sealed record CreateTransactionRequest(
    string ItemAssetId,
    StablecoinType Stablecoin,
    string Price,
    int PaymentTimeoutHours,
    BuyerIdentificationMethod BuyerIdentificationMethod,
    string? BuyerSteamId,
    IReadOnlyList<string>? AcceptedNetworks = null);

/// <summary>Response body for <c>POST /transactions</c> (07 §7.2).</summary>
public sealed record CreateTransactionResponse(
    Guid Id,
    TransactionStatus Status,
    string InviteUrl,
    DateTime CreatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FlagReason);

// ---------- Outcome record (controller maps to ActionResult) ----------

/// <summary>
/// Outcome of <see cref="ITransactionCreationService.CreateAsync"/>. The
/// controller pattern-matches on <see cref="Status"/> to produce 201 / 4xx
/// responses without leaking implementation details.
/// </summary>
public sealed record CreateTransactionOutcome(
    CreateTransactionStatus Status,
    CreateTransactionResponse? Body,
    string? ErrorCode,
    string? ErrorMessage,
    object? ErrorDetails = null);

public enum CreateTransactionStatus
{
    Created,
    ValidationFailed,
    EligibilityFailed,
    InvalidWallet,
    SanctionsMatch,
    OpenLinkDisabled,

    /// <summary>422 <c>ITEM_NOT_IN_INVENTORY</c> — the seller's inventory was
    /// read and the asset is not in it. This is a positive finding, so it must
    /// never be produced from an unreadable inventory (T121, 08 §2.3).</summary>
    ItemNotInInventory,

    /// <summary>422 <c>INVENTORY_PRIVATE</c> — the seller's Steam inventory is
    /// hidden, so nothing can be said about the asset. Same code the inventory
    /// listing endpoint already uses (07 §6.1); the seller's fix is to make the
    /// profile public, which "item not in inventory" would never have told
    /// them (T121).</summary>
    InventoryPrivate,

    /// <summary>422 <c>INVENTORY_NOT_FOUND</c> — the seller's Steam account has
    /// no CS2 inventory at all (Steam 401, P2P-InventoryUnauthorizedMapping).
    /// Same code as the listing endpoint (07 §6.1); retrying does not help.</summary>
    InventoryNotFound,

    /// <summary>503 <c>INVENTORY_INCOMPLETE</c> — Steam sent the seller's list
    /// with items missing (T228). Undecided like <see cref="SteamUnavailable"/>.</summary>
    InventoryIncomplete,

    /// <summary>503 <c>STEAM_UNAVAILABLE</c> — Steam could not be reached, so
    /// the inventory check is undecided and retryable. Mirrors the accept
    /// endpoint's fail-closed 503 (07 §7.6, T119a) rather than reporting an
    /// outage as a missing item (T121).</summary>
    SteamUnavailable,

    ItemNotTradeable,

    /// <summary>422 <c>ITEM_NOT_TRACEABLE</c> — T172g, owner decision S2.</summary>
    ItemNotTraceable,

    /// <summary>422 <c>ITEM_ALREADY_LISTED</c> — the seller already has a
    /// non-terminal transaction for this asset (02 §2.3, T128). Produced both
    /// by the pre-insert gate and by the unique-index collision two concurrent
    /// creates can still reach; the seller sees one answer either way.</summary>
    ItemAlreadyListed,

    SellerNotFound,
    PriceOutOfRange,
    TimeoutOutOfRange,
    BuyerSteamIdNotFound,

    /// <summary>422 <c>SELF_TRADE_NOT_ALLOWED</c> — the STEAM_ID target is the
    /// seller's own Steam ID (T172i K1).</summary>
    SelfTradeNotAllowed,

    PayoutAddressCooldownActive,
    SellerWalletAddressMissing,

    /// <summary>403 <c>STEAM_ACCOUNT_LIMITED</c> — Steam blocks the seller's
    /// account from trading at all (08 §2.2a). A seller who cannot trade can
    /// still list, take an escrowed payment and then deliver nothing, which is
    /// why this is a create-time rejection and not a delivery-time surprise.</summary>
    SteamAccountLimited,

    /// <summary>403 <c>STEAM_ACCOUNT_TOO_NEW</c> — the seller's account is
    /// inside Steam's 15-day trade wait (08 §2.2a).</summary>
    SteamAccountTooNew,

    /// <summary>503 <c>NETWORK_UNAVAILABLE</c> — an accepted network has no
    /// configured service or is in a health freeze (07 §1.3, T147). Retryable;
    /// <c>details.network</c> names the network.</summary>
    NetworkUnavailable,

    /// <summary>422 <c>NETWORK_MIN_AMOUNT_NOT_MET</c> — the price is below an
    /// accepted network's own minimum (T169: TRON below 50 USDT).
    /// <c>details.network</c> + <c>details.minAmount</c>.</summary>
    NetworkMinAmountNotMet,
}

// ---------- POST /transactions/:id/accept (07 §7.6) ----------

/// <summary>
/// Request body for <c>POST /transactions/:id/accept</c> (07 §7.6).
/// <para>
/// T119a — <paramref name="SteamTradeUrl"/> is <b>mandatory as of v3.0</b>: in
/// the P2P model the seller sends the item straight to this address (02 §2.2
/// step 6), so acceptance without it would leave
/// <c>Transaction.BuyerTradeUrl</c> permanently NULL and the seller's delivery
/// CTA empty. Declared as a positional (non-optional) parameter on purpose —
/// every existing caller becomes a compile error rather than a silent runtime
/// 400.
/// </para>
/// <para>
/// <paramref name="Network"/> (T147, 07 §1.3): the network the buyer pays on —
/// one of the listing's accepted networks. <paramref name="RefundWalletAddress"/>
/// must be an address on that network. Omitted means <c>"TRON"</c>
/// (<see cref="TransactionNetworks.Default"/>, ⚠).
/// </para>
/// <para>
/// <paramref name="ConfirmLowercase"/> (T156 verification, 07 §7.6): the
/// buyer's explicit second confirmation for an Ethereum refund address with no
/// EIP-55 checksum (all lowercase or all uppercase). Without it such an address
/// is refused with 400 <c>INVALID_WALLET_ADDRESS</c> and
/// <c>details.reason = "CHECKSUM_CONFIRMATION_REQUIRED"</c> — same contract as
/// the profile wallet endpoints (07 §5.3). Ignored on TRON.
/// </para>
/// </summary>
public sealed record AcceptTransactionRequest(
    string RefundWalletAddress,
    string SteamTradeUrl,
    string? Network = null,
    bool? ConfirmLowercase = null);

/// <summary>
/// Response body for <c>POST /transactions/:id/accept</c> (07 §7.6). T147 adds
/// the chosen <paramref name="Network"/> and the amount the buyer pays on it
/// (<paramref name="TotalAmount"/>, 2 decimals). T149 adds the network fee
/// line fixed at this moment (<paramref name="NetworkFeeAmount"/>, 2 decimals;
/// <c>"0.00"</c> on Ethereum), already included in the total.
/// </summary>
public sealed record AcceptTransactionResponse(
    TransactionStatus Status,
    DateTime AcceptedAt,
    string Network,
    string TotalAmount,
    string NetworkFeeAmount);

/// <summary>
/// Outcome of <see cref="ITransactionAcceptanceService.AcceptAsync"/>. The
/// controller pattern-matches on <see cref="Status"/> to produce 200 / 4xx
/// responses without leaking implementation details.
/// </summary>
public sealed record AcceptTransactionOutcome(
    AcceptTransactionStatus Status,
    AcceptTransactionResponse? Body,
    string? ErrorCode,
    string? ErrorMessage,
    object? ErrorDetails = null);

public enum AcceptTransactionStatus
{
    Accepted,
    NotFound,
    NotAParty,
    SteamIdMismatch,
    AlreadyAccepted,
    InvalidStateTransition,
    ValidationFailed,
    InvalidWallet,
    SanctionsMatch,
    WalletCooldownActive,
    BuyerNotFound,
    AccountFlagged,

    // T119a — 07 §7.6 v3.0 validations.
    /// <summary>400 <c>INVALID_TRADE_URL</c> — malformed URL, or its
    /// <c>partner</c> does not resolve to the caller's own SteamID.</summary>
    InvalidTradeUrl,

    /// <summary>403 <c>MOBILE_AUTHENTICATOR_REQUIRED</c> — the buyer's Steam
    /// trade hold is non-zero (02 §9.1).</summary>
    MobileAuthenticatorRequired,

    /// <summary>503 <c>STEAM_UNAVAILABLE</c> — the trade-hold probe could not
    /// reach Steam, so the Mobile Authenticator state is unknown. Fail-closed
    /// per 08 §2.2; mirrors the 07 §7.6a confirm-ready contract. Also covers an
    /// unreadable 08 §2.2a trade-eligibility answer — "could not check" never
    /// shares a code with "checked, and blocked".</summary>
    SteamUnavailable,

    /// <summary>403 <c>STEAM_ACCOUNT_LIMITED</c> — Steam blocks this account
    /// from trading entirely (no US$5 lifetime spend, 08 §2.2a). Separate from
    /// <see cref="MobileAuthenticatorRequired"/>: the hold probe reports a
    /// 0-second hold for a limited account, so the two conditions are not
    /// substitutes and their remedies differ.</summary>
    SteamAccountLimited,

    /// <summary>403 <c>STEAM_ACCOUNT_TOO_NEW</c> — the account is inside
    /// Steam's 15-day trade wait (08 §2.2a). Resolves by waiting, so the
    /// message carries the remaining days.</summary>
    SteamAccountTooNew,

    /// <summary>422 <c>NETWORK_NOT_ACCEPTED</c> — the chosen network is not
    /// one the listing accepts (07 §1.3, T147).</summary>
    NetworkNotAccepted,

    /// <summary>503 <c>NETWORK_UNAVAILABLE</c> — the chosen network has no
    /// configured service or is in a health freeze (07 §1.3, T147). Fail-closed
    /// and retryable; nothing is written.</summary>
    NetworkUnavailable,

    /// <summary>422 <c>NETWORK_MIN_AMOUNT_NOT_MET</c> — the price is below the
    /// chosen network's own minimum (T169: TRON below 50 USDT). Covers a
    /// listing created before the rule or before the minimum was raised;
    /// nothing is written.</summary>
    NetworkMinAmountNotMet,
}

// ---------- POST /transactions/:id/confirm-ready (07 §7.6a) ----------

/// <summary>
/// Response body for <c>POST /transactions/:id/confirm-ready</c> (07 §7.6a).
/// </summary>
/// <param name="BuyerInventoryVisible">
/// Whether the delivery baseline could be taken (03 §2.3 step 3). Emitted on
/// every response, not only when false: the seller is being told which of the
/// two 02 §9.2 evidence paths will exist for this transaction, and a field that
/// appears only in the bad case is one the client can forget to read. False
/// does <em>not</em> mean the confirmation failed — the transaction advances
/// either way; it means delivery can afterwards only be proven by the buyer's
/// own confirmation.
/// </param>
public sealed record ConfirmReadyResponse(
    TransactionStatus Status,
    DateTime SellerReadyConfirmedAt,
    DateTime PaymentDeadline,
    bool BuyerInventoryVisible);

/// <summary>
/// Outcome of <see cref="ITransactionReadinessService.ConfirmReadyAsync"/>. The
/// controller pattern-matches on <see cref="Status"/> to produce 200 / 4xx / 503
/// responses without leaking implementation details.
/// </summary>
public sealed record ConfirmReadyOutcome(
    ConfirmReadyStatus Status,
    ConfirmReadyResponse? Body,
    string? ErrorCode,
    string? ErrorMessage);

public enum ConfirmReadyStatus
{
    Confirmed,
    NotFound,

    /// <summary>403 <c>NOT_A_PARTY</c> — only the seller may confirm readiness.</summary>
    NotAParty,

    /// <summary>409 <c>INVALID_STATE_TRANSITION</c> — not in ACCEPTED.</summary>
    InvalidStateTransition,

    /// <summary>409 <c>ITEM_NO_LONGER_AVAILABLE</c> — inventory read, asset
    /// gone or untradeable (07 §7.6a).</summary>
    ItemNoLongerAvailable,

    /// <summary>422 <c>INVENTORY_PRIVATE</c> — the SELLER's inventory is hidden,
    /// so the item check is undecided. Not a 409: "hidden" is absence of
    /// information, and collapsing it onto ITEM_NO_LONGER_AVAILABLE is the
    /// exact conflation T121 removed. Retrying does not help (08 §2.7) — the
    /// seller has to open their profile, which only this code tells them.
    /// </summary>
    InventoryPrivate,

    /// <summary>422 <c>INVENTORY_NOT_FOUND</c> — the SELLER's account has no CS2
    /// inventory (Steam 401). Not a 409 for the same reason as
    /// <see cref="InventoryPrivate"/>: the platform could not look, it did not
    /// find the item gone (P2P-InventoryUnauthorizedMapping).</summary>
    InventoryNotFound,

    /// <summary>503 <c>INVENTORY_INCOMPLETE</c> — Steam sent the SELLER's list
    /// with items missing (T228). The buyer's unreadable list never ends here.</summary>
    InventoryIncomplete,

    /// <summary>403 <c>BUYER_MOBILE_AUTHENTICATOR_INACTIVE</c> — the buyer's MA
    /// is off, so the seller's trade would land in Steam's 15-day escrow
    /// (02 §9.1).</summary>
    BuyerMobileAuthenticatorInactive,

    /// <summary>403 <c>BUYER_STEAM_ACCOUNT_LIMITED</c> — the buyer's Steam
    /// account is limited and cannot receive a trade at all (08 §2.2a). The
    /// seller is told, because the seller is the one being asked to act; the
    /// remedy belongs to the buyer.</summary>
    BuyerSteamAccountLimited,

    /// <summary>403 <c>BUYER_STEAM_ACCOUNT_TOO_NEW</c> — the buyer's account is
    /// inside Steam's 15-day trade wait (08 §2.2a).</summary>
    BuyerSteamAccountTooNew,

    /// <summary>422 <c>ITEM_NOT_TRACEABLE</c> — T172g: the listing carries no
    /// item trace (a transaction listed before T172g, or an item type without
    /// a certificate). Owner decision S2: closed to confirm-ready.</summary>
    ItemNotTraceable,

    /// <summary>422 <c>BUYER_TRADE_URL_INVALID</c> — T172g: Steam rejected the
    /// buyer's stored trade link; the buyer was asked for a new one.</summary>
    BuyerTradeUrlInvalid,

    /// <summary>503 <c>STEAM_UNAVAILABLE</c> — Steam could not be reached for
    /// the item check, the trade-hold probe or the 08 §2.2a eligibility probe.
    /// Fail-closed and retryable (08 §2.2); the buyer-baseline read is
    /// explicitly NOT part of this — an unreadable buyer inventory never blocks
    /// (03 §2.3 step 3).</summary>
    SteamUnavailable,
}

// ---------- POST /transactions/:id/cancel (07 §7.7) ----------

/// <summary>Request body for <c>POST /transactions/:id/cancel</c> (07 §7.7).</summary>
public sealed record CancelTransactionRequest(string Reason);

/// <summary>
/// Response body for <c>POST /transactions/:id/cancel</c> (07 §7.7).
/// <c>ItemReturned</c> was dropped in v3.0 — the platform never holds the item,
/// so a cancellation can only move money (02 §9).
/// </summary>
public sealed record CancelTransactionResponse(
    TransactionStatus Status,
    DateTime CancelledAt,
    bool PaymentRefunded);

/// <summary>
/// Outcome of <see cref="ITransactionCancellationService.CancelAsync"/>. The
/// controller pattern-matches on <see cref="Status"/> to produce 200 / 4xx
/// responses.
/// </summary>
public sealed record CancelTransactionOutcome(
    CancelTransactionStatus Status,
    CancelTransactionResponse? Body,
    string? ErrorCode,
    string? ErrorMessage);

public enum CancelTransactionStatus
{
    Cancelled,
    NotFound,
    NotAParty,
    PaymentAlreadySent,
    InvalidStateTransition,
    ValidationFailed,
    // T105a — caller's account is suspended (restricted session, 02 §14.0).
    AccountSuspended,
}

// ---------- PUT /transactions/:id/buyer-trade-url (07 §7.6c) ----------

/// <summary>Request body for <c>PUT /transactions/:id/buyer-trade-url</c> (07 §7.6c, T172g).</summary>
public sealed record UpdateBuyerTradeUrlRequest(string? TradeUrl);

/// <summary>
/// Response body for <c>PUT /transactions/:id/buyer-trade-url</c> (07 §7.6c).
/// <see cref="TradeUrl"/> is the normalized form that was stored.
/// </summary>
public sealed record UpdateBuyerTradeUrlResponse(
    TransactionStatus Status,
    string TradeUrl,
    DateTime UpdatedAt);

/// <summary>
/// Outcome of <see cref="IBuyerTradeUrlUpdateService.UpdateAsync"/>. The
/// controller pattern-matches on <see cref="Status"/> to produce 200 / 4xx /
/// 503 responses.
/// </summary>
public sealed record UpdateBuyerTradeUrlOutcome(
    UpdateBuyerTradeUrlStatus Status,
    UpdateBuyerTradeUrlResponse? Body,
    string? ErrorCode,
    string? ErrorMessage);

public enum UpdateBuyerTradeUrlStatus
{
    Updated,
    NotFound,

    /// <summary>403 <c>NOT_A_PARTY</c> — only the buyer may change the link.</summary>
    NotAParty,

    /// <summary>409 <c>INVALID_STATE_TRANSITION</c> — outside ACCEPTED …
    /// ITEM_DELIVERED, or the row changed concurrently; 409
    /// <c>TRANSACTION_ON_HOLD</c> under an emergency hold.</summary>
    InvalidStateTransition,

    /// <summary>400 <c>INVALID_TRADE_URL</c> — missing or malformed (same
    /// parser and status as 07 §7.6).</summary>
    InvalidTradeUrlFormat,

    /// <summary>422 <c>INVALID_TRADE_URL</c> — well-formed, but the partner is
    /// not the buyer's own Steam account.</summary>
    TradeUrlNotOwned,

    /// <summary>403 <c>MOBILE_AUTHENTICATOR_REQUIRED</c> — same probe as 07 §7.6 md.3.</summary>
    MobileAuthenticatorRequired,

    /// <summary>503 <c>STEAM_UNAVAILABLE</c> — the trade-hold probe could not
    /// be answered (fail-closed, retryable).</summary>
    SteamUnavailable,
}
