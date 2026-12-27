namespace Skinora.API.Services.Telemetry;

/// <summary>
/// What the visit log may contain (T172s, 07 §10.4). Both lists mirror the
/// front end — <c>frontend/src/lib/telemetry/routeKeys.ts</c> and
/// <c>actionKeys.ts</c> — and parity tests on both sides keep them equal.
/// Anything not listed here is dropped, whatever the browser sends.
/// </summary>
public static class TelemetryCatalog
{
    /// <summary>Page templates. <c>/admin</c> and <c>/dev</c> are not measured.</summary>
    public static readonly IReadOnlySet<string> RouteKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "/",
        "/[...rest]",
        "/auth/age-gate",
        "/auth/callback",
        "/auth/geo-block",
        "/auth/login",
        "/auth/mobile-authenticator",
        "/auth/sanctions",
        "/auth/suspended",
        "/dashboard",
        "/invite/[token]",
        "/notifications",
        "/privacy",
        "/profile",
        "/settings",
        "/support",
        "/terms",
        "/transactions",
        "/transactions/[id]",
        "/transactions/new",
        "/users/[steamId]",
    };

    /// <summary>Catalogued controls (<c>data-track</c>).</summary>
    public static readonly IReadOnlySet<string> ActionKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "SIGN_IN_STEAM",
        "SIGN_OUT",
        "TOS_ACCEPT",
        "TOS_DECLINE_OPEN",
        "AUTHENTICATOR_RECHECK",
        "TX_CREATE_ITEM_SELECT",
        "TX_CREATE_ITEM_NEXT",
        "TX_CREATE_NETWORK_TOGGLE",
        "TX_CREATE_PRICE_NEXT",
        "TX_CREATE_BUYER_NEXT",
        "TX_CREATE_BACK",
        "TX_CREATE_SUBMIT",
        "INVITE_LINK_COPY",
        "TX_ACCEPT_NETWORK",
        "TX_ACCEPT_SUBMIT",
        "SELLER_READY_CONFIRM",
        "PAYMENT_ADDRESS_COPY",
        "PAYMENT_AMOUNT_COPY",
        "TRADE_OFFER_OPEN",
        "RECEIPT_OPEN",
        "RECEIPT_CONFIRM",
        "TX_CANCEL_OPEN",
        "TX_CANCEL_CONFIRM",
        "DISPUTE_OPEN",
        "DISPUTE_SUBMIT",
        "DISPUTE_TX_HASH_SUBMIT",
        "DISPUTE_ESCALATE",
        "TRADE_URL_SAVE",
        "WALLET_CHANGE_START",
        "WALLET_ADDRESS_CONFIRM",
        "EMAIL_SAVE",
        "EMAIL_VERIFY_SEND",
        "EMAIL_VERIFY_CONFIRM",
        "NOTIFICATION_CHANNEL_TOGGLE",
        "ACCOUNT_LINK",
        "ACCOUNT_UNLINK",
        "NOTIFICATIONS_READ_ALL",
        "LANGUAGE_CHANGE",
        "THEME_CHANGE",
        "SUPPORT_CONTACT",
        "ACCOUNT_DEACTIVATE",
        "ACCOUNT_DELETE",
    };
}
