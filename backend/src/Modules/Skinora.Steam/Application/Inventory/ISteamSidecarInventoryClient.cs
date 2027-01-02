namespace Skinora.Steam.Application.Inventory;

/// <summary>
/// HTTP port over the Steam sidecar's inventory endpoints. The implementation
/// translates <see cref="SteamSidecarStatus"/> from raw HTTP status codes so
/// callers do not need to leak <c>HttpClient</c>/<c>HttpResponseMessage</c>
/// up the stack.
/// </summary>
public interface ISteamSidecarInventoryClient
{
    /// <summary>
    /// Fetch the inventory for <paramref name="steamId"/>. The sidecar handles
    /// pagination, assets+descriptions merge, and the 120-second Redis cache
    /// (08 §2.3) — callers see the already-shaped envelope.
    /// </summary>
    /// <param name="bypassCache">
    /// T123 — send the 08 §2.3 <c>?refresh=true</c> cache-bypass flag. The
    /// sidecar has accepted it since T120 but nothing on this side ever set it,
    /// so every backend read was served from the 120-second cache. Confirm-ready
    /// (07 §7.6a) and the delivery baseline cannot use a cached answer: both
    /// decide whether a transaction advances.
    /// </param>
    Task<SteamSidecarInventoryResult> GetInventoryAsync(
        string steamId, bool bypassCache, CancellationToken cancellationToken);

    /// <summary>
    /// Drop the sidecar's cached inventory for <paramref name="steamId"/>.
    /// Best-effort: implementations swallow transport errors and return
    /// <see cref="SteamSidecarStatus.Unavailable"/> so the caller can log
    /// without rolling back domain state.
    /// </summary>
    Task<SteamSidecarStatus> InvalidateInventoryAsync(
        string steamId, CancellationToken cancellationToken);

    /// <summary>
    /// T172g — <c>GET /api/partner-inventory/{steamId}?token=</c> (08 §2.4.1):
    /// the trade-offer partner inventory read through the platform's Steam
    /// session, contexts 16 and 2. Default: unreadable (fail-closed).
    /// </summary>
    Task<SteamSidecarPartnerInventoryResult> GetPartnerInventoryAsync(
        string steamId, string tradeToken, CancellationToken cancellationToken)
        => Task.FromResult(SteamSidecarPartnerInventoryResult.Unreadable("NOT_SUPPORTED"));
}

/// <summary>T172g — the sidecar's three partner-inventory outcomes (08 §2.4.1).</summary>
public enum SteamSidecarPartnerInventoryStatus
{
    Read,
    InvalidLink,
    Unreadable,
}

/// <summary>One asset of a partner-inventory context, with its raw properties.</summary>
public sealed record SteamPartnerInventoryAsset(
    string AssetId,
    IReadOnlyList<SteamInventoryAssetPropertyDto> AssetProperties);

public sealed record SteamSidecarPartnerInventoryResult(
    SteamSidecarPartnerInventoryStatus Status,
    IReadOnlyList<SteamPartnerInventoryAsset> Context16,
    IReadOnlyList<SteamPartnerInventoryAsset> Context2,
    string? Code)
{
    public static SteamSidecarPartnerInventoryResult Unreadable(string? code) =>
        new(SteamSidecarPartnerInventoryStatus.Unreadable, [], [], code);

    public static SteamSidecarPartnerInventoryResult InvalidLink() =>
        new(SteamSidecarPartnerInventoryStatus.InvalidLink, [], [], "TRADE_LINK_INVALID");
}

/// <summary>
/// Discriminated outcome — distinguishes 200, 422 (private inventory) and
/// upstream failures without bubbling raw exceptions to the controller.
/// </summary>
public sealed record SteamSidecarInventoryResult(
    SteamSidecarStatus Status,
    SteamInventoryDto? Inventory);

public enum SteamSidecarStatus
{
    /// <summary>Sidecar returned a success envelope (HTTP 200 / 204).</summary>
    Success,

    /// <summary>The user's Steam profile/inventory is private (sidecar 422).</summary>
    InventoryPrivate,

    /// <summary>Sidecar 5xx, transport failure, or timeout — caller maps to 503 / falls back.</summary>
    Unavailable,

    /// <summary>
    /// The Steam account has no CS2 inventory at all — Steam's 401, relayed by
    /// the sidecar as 404 with a <c>NO_INVENTORY</c> body
    /// (P2P-InventoryUnauthorizedMapping, 2026-10-02). Permanent until the
    /// account holds a CS2 item, so it is reported to the seller as its own
    /// condition; for delivery evidence it stays absence of information.
    /// </summary>
    InventoryNotFound,

    /// <summary>
    /// Steam answered, but with fewer items than it says the inventory holds
    /// (sidecar 503 + <c>INVENTORY_INCOMPLETE</c>, T228). An unreadable inventory
    /// everywhere; the reason is reported to the seller only.
    /// </summary>
    InventoryIncomplete,
}
