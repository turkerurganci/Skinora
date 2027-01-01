using Microsoft.Extensions.Logging;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Steam.Application.Inventory;

/// <summary>
/// Production implementation of <see cref="ISteamInventoryReader"/> (T67). The
/// stub fallback (<c>StubSteamInventoryReader</c>) is replaced via DI swap.
/// Looks the asset up in the sidecar's already-merged envelope (08 §2.3 →
/// 06 §3.5 columns).
/// </summary>
/// <remarks>
/// T121 — this is the seam where the sidecar's three-valued read used to be
/// collapsed onto a single <c>null</c>. The three
/// <see cref="SteamSidecarStatus"/> values now map one-to-one onto the 08 §2.3
/// visibilities, so "inventory read, asset absent" stays distinguishable from
/// "inventory hidden" and "Steam unreachable" all the way up to the caller.
/// </remarks>
public sealed class SidecarSteamInventoryReader : ISteamInventoryReader
{
    private readonly ISteamSidecarInventoryClient _sidecar;
    private readonly ILogger<SidecarSteamInventoryReader> _logger;

    public SidecarSteamInventoryReader(
        ISteamSidecarInventoryClient sidecar,
        ILogger<SidecarSteamInventoryReader> logger)
    {
        _sidecar = sidecar;
        _logger = logger;
    }

    public async Task<InventoryLookupResult> GetItemAsync(
        string steamId64,
        string itemAssetId,
        InventoryReadFreshness freshness,
        CancellationToken cancellationToken)
    {
        // A blank identifier is a caller bug, not a Steam answer. It must not
        // masquerade as evidence of absence, so it resolves to Unavailable
        // (no read happened) rather than NotFound.
        if (string.IsNullOrWhiteSpace(steamId64) || string.IsNullOrWhiteSpace(itemAssetId))
        {
            _logger.LogWarning(
                "Inventory lookup called with a blank steamId or assetId — treated as unreadable");
            return InventoryLookupResult.Unavailable;
        }

        var result = await _sidecar.GetInventoryAsync(
            steamId64, BypassCache(freshness), cancellationToken);
        switch (result.Status)
        {
            case SteamSidecarStatus.Success when result.Inventory is { } inv:
                var item = inv.Items.FirstOrDefault(it =>
                    string.Equals(it.AssetId, itemAssetId, StringComparison.Ordinal));
                if (item is null)
                {
                    _logger.LogInformation(
                        "Asset {AssetId} not present in {SteamId} inventory ({Total} items scanned)",
                        itemAssetId, steamId64, inv.TotalCount);
                    return InventoryLookupResult.NotFound;
                }
                return InventoryLookupResult.Found(new InventoryItemSnapshot(
                    AssetId: item.AssetId,
                    ClassId: item.ClassId,
                    InstanceId: item.InstanceId,
                    Name: item.Name,
                    // WP4a — carry the canonical Steam market key through to the
                    // fraud pre-check price lookup (08 §7.3). The sidecar already
                    // merged it from the item descriptions; it was previously
                    // dropped here, leaving PRICE_DEVIATION without a usable key.
                    MarketHashName: item.MarketHashName,
                    IconUrl: item.ImageUrl,
                    Exterior: item.Wear,
                    Type: item.Type,
                    // 08 §2.3 does not surface CS2 inspect links from the
                    // community endpoint — those come from a per-item action
                    // template that the T65 trade pipeline derives on send.
                    InspectLink: null,
                    IsTradeable: item.Tradeable)
                {
                    // T125 — audit material for the launch-gate capture only
                    // (DEPLOY_RUNBOOK §H). Nothing in the evidence engine reads
                    // it; 02 §9.2 decides on a class count delta.
                    AssetProperties = MapProperties(item),
                });

            case SteamSidecarStatus.InventoryPrivate:
                _logger.LogInformation(
                    "Inventory for {SteamId} is private — no evidence either way", steamId64);
                return InventoryLookupResult.Private;

            case SteamSidecarStatus.InventoryNotFound:
                _logger.LogInformation(
                    "Steam account {SteamId} has no CS2 inventory — no evidence either way", steamId64);
                return InventoryLookupResult.NoInventory;

            case SteamSidecarStatus.InventoryIncomplete:
                _logger.LogWarning(
                    "Steam sent an incomplete inventory list for {SteamId} — no evidence either way", steamId64);
                return InventoryLookupResult.Incomplete;

            case SteamSidecarStatus.Unavailable:
            default:
                _logger.LogWarning(
                    "Steam sidecar unavailable for {SteamId} — no evidence either way", steamId64);
                return InventoryLookupResult.Unavailable;
        }
    }

    /// <inheritdoc />
    public async Task<InventoryClassBaselineResult> CaptureClassBaselineAsync(
        string steamId64,
        string classId,
        string? instanceId,
        InventoryReadFreshness freshness,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(steamId64) || string.IsNullOrWhiteSpace(classId))
        {
            _logger.LogWarning(
                "Baseline capture called with a blank steamId or classId — treated as unreadable");
            return InventoryClassBaselineResult.Unavailable;
        }

        var result = await _sidecar.GetInventoryAsync(
            steamId64, BypassCache(freshness), cancellationToken);
        switch (result.Status)
        {
            case SteamSidecarStatus.Success when result.Inventory is { } inv:
                var assets = inv.Items
                    .Where(it => MatchesClass(it, classId, instanceId))
                    .Select(it => new InventoryClassAsset(it.AssetId, MapProperties(it)))
                    .ToList();
                // T130 — the inventory-wide class fingerprint rides along on the
                // same response. The envelope is already in hand; projecting it
                // here is what keeps the 06 §3.5 BuyerBaselineClassIds column
                // free of a second Fresh (cache-bypassing) Steam round trip.
                var inventoryClassIds = ProjectClassIds(inv);
                _logger.LogInformation(
                    "Baseline for {SteamId} class {ClassId}/{InstanceId}: {Count} copies "
                    + "of {Total} items scanned, {Classes} distinct classes fingerprinted",
                    steamId64, classId, instanceId ?? "-", assets.Count, inv.TotalCount,
                    inventoryClassIds.Count);
                return InventoryClassBaselineResult.Captured(assets, inventoryClassIds);

            case SteamSidecarStatus.InventoryPrivate:
                _logger.LogInformation(
                    "Inventory for {SteamId} is private — no delivery baseline (02 §9.2)", steamId64);
                return InventoryClassBaselineResult.Private;

            // No CS2 inventory (Steam 401) leaves the baseline NULL exactly like an
            // unreachable Steam (owner decision 2026-10-02 — message only).
            case SteamSidecarStatus.InventoryNotFound:
            case SteamSidecarStatus.InventoryIncomplete:
            case SteamSidecarStatus.Unavailable:
            default:
                _logger.LogWarning(
                    "Steam sidecar unavailable for {SteamId} ({Status}) — no delivery baseline",
                    steamId64, result.Status);
                return InventoryClassBaselineResult.Unavailable;
        }
    }

    /// <inheritdoc />
    public async Task<InventoryFingerprintResult> CaptureInventoryFingerprintAsync(
        string steamId64,
        InventoryReadFreshness freshness,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(steamId64))
        {
            _logger.LogWarning(
                "Inventory fingerprint called with a blank steamId — treated as unreadable");
            return InventoryFingerprintResult.Unavailable;
        }

        var result = await _sidecar.GetInventoryAsync(
            steamId64, BypassCache(freshness), cancellationToken);
        switch (result.Status)
        {
            case SteamSidecarStatus.Success when result.Inventory is { } inv:
                var assets = inv.Items
                    .Select(it => new InventoryFingerprintEntry(
                        it.AssetId, it.ClassId, it.InstanceId, it.Name))
                    .ToList();
                _logger.LogInformation(
                    "Fingerprint for {SteamId}: {Count} assets over {Classes} distinct classes",
                    steamId64, assets.Count,
                    assets.Select(a => a.ClassId).Distinct(StringComparer.Ordinal).Count());
                return InventoryFingerprintResult.Captured(assets);

            case SteamSidecarStatus.InventoryPrivate:
                _logger.LogInformation(
                    "Inventory for {SteamId} is private — no fingerprint (03 §6.3)", steamId64);
                return InventoryFingerprintResult.Private;

            case SteamSidecarStatus.InventoryNotFound:
            case SteamSidecarStatus.InventoryIncomplete:
            case SteamSidecarStatus.Unavailable:
            default:
                _logger.LogWarning(
                    "Steam sidecar unavailable for {SteamId} ({Status}) — no fingerprint",
                    steamId64, result.Status);
                return InventoryFingerprintResult.Unavailable;
        }
    }

    /// <summary>
    /// The distinct class ids of a whole inventory envelope — the 06 §3.5
    /// <c>BuyerBaselineClassIds</c> shape.
    /// </summary>
    private static IReadOnlyList<string> ProjectClassIds(SteamInventoryDto inventory) =>
    [
        .. inventory.Items
            .Select(it => it.ClassId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
    ];

    /// <summary>
    /// 06 §3.5 pairs <c>ClassId</c> with <c>InstanceId</c>, so both take part in
    /// the match. A null <paramref name="instanceId"/> on the transaction means
    /// the listing was created without one and matches on class alone — the
    /// alternative (requiring both sides to be null) would silently produce an
    /// empty baseline for every such listing, and an empty baseline reads as a
    /// claim rather than a gap.
    /// </summary>
    private static bool MatchesClass(
        SteamInventoryItemDto item, string classId, string? instanceId)
    {
        if (!string.Equals(item.ClassId, classId, StringComparison.Ordinal))
            return false;
        return instanceId is null
            || string.Equals(item.InstanceId, instanceId, StringComparison.Ordinal);
    }

    /// <summary>
    /// T125 — carry Steam's per-asset <c>asset_properties</c> across the module
    /// boundary (T122 runbook §5). Pure projection; no field here is ever an
    /// input to the 02 §9.2 delivery decision.
    /// </summary>
    private static IReadOnlyList<InventoryAssetProperty> MapProperties(
        SteamInventoryItemDto item) =>
        item.AssetProperties.Count == 0
            ? []
            : [.. item.AssetProperties.Select(p => new InventoryAssetProperty(
                PropertyId: p.PropertyId,
                Name: p.Name,
                IntValue: p.IntValue,
                FloatValue: p.FloatValue,
                StringValue: p.StringValue))];

    /// <summary>
    /// T172g — read the partner inventory and match every asset's trace against
    /// <paramref name="traceKey"/>. Decoding happens here (the backend owns the
    /// money decision's input — plan K2); the decision stays in Transactions.
    /// </summary>
    /// <remarks>
    /// An asset whose certificate is present but cannot be trusted (malformed,
    /// or naming another asset) is never a match. If the read found NO match
    /// but did hold such an asset, the answer is Unreadable rather than "not
    /// there": the untrusted certificate might be our item, and "not there"
    /// feeds the misdelivery signature and the settlement departure branch.
    /// </remarks>
    public async Task<PartnerTraceReadResult> ReadPartnerTraceAsync(
        string steamId64,
        string tradeToken,
        string traceKey,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(steamId64) || string.IsNullOrWhiteSpace(tradeToken)
            || string.IsNullOrWhiteSpace(traceKey))
        {
            _logger.LogWarning("Partner trace read called with a blank argument — treated as unreadable");
            return PartnerTraceReadResult.Unreadable("BLANK_ARGUMENT");
        }

        var read = await _sidecar.GetPartnerInventoryAsync(steamId64, tradeToken, cancellationToken);
        switch (read.Status)
        {
            case SteamSidecarPartnerInventoryStatus.InvalidLink:
                return PartnerTraceReadResult.InvalidLink(read.Code);
            case SteamSidecarPartnerInventoryStatus.Unreadable:
                return PartnerTraceReadResult.Unreadable(read.Code);
        }

        var (m16, untrusted16) = MatchTrace(read.Context16, traceKey);
        var (m2, untrusted2) = MatchTrace(read.Context2, traceKey);
        if (m16.Count + m2.Count == 0 && untrusted16 + untrusted2 > 0)
        {
            _logger.LogWarning(
                "Partner inventory of {SteamId}: no trace match and {Untrusted} untrusted certificate(s) — "
                + "treated as unreadable", steamId64, untrusted16 + untrusted2);
            return PartnerTraceReadResult.Unreadable("UNTRUSTED_CERTIFICATE");
        }

        return PartnerTraceReadResult.Read(m16, m2);
    }

    /// <summary>T172g — the seller-side reversal search on the anonymous public inventory.</summary>
    public async Task<PartnerTraceReadResult> FindTraceInPublicInventoryAsync(
        string steamId64,
        string traceKey,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(steamId64) || string.IsNullOrWhiteSpace(traceKey))
            return PartnerTraceReadResult.Unreadable("BLANK_ARGUMENT");

        var result = await _sidecar.GetInventoryAsync(steamId64, bypassCache: true, cancellationToken);
        if (result.Status != SteamSidecarStatus.Success || result.Inventory is not { } inv)
            return PartnerTraceReadResult.Unreadable(result.Status.ToString());

        var assets = inv.Items
            .Select(it => new SteamPartnerInventoryAsset(it.AssetId, it.AssetProperties))
            .ToList();
        var (matches, untrusted) = MatchTrace(assets, traceKey);
        if (matches.Count == 0 && untrusted > 0)
            return PartnerTraceReadResult.Unreadable("UNTRUSTED_CERTIFICATE");

        // The public inventory is context 2 by definition.
        return PartnerTraceReadResult.Read([], matches);
    }

    private static (List<string> Matches, int Untrusted) MatchTrace(
        IReadOnlyList<SteamPartnerInventoryAsset> assets, string traceKey)
    {
        var matches = new List<string>();
        var untrusted = 0;
        foreach (var asset in assets)
        {
            var certificate = asset.AssetProperties
                .Where(p => p.PropertyId == Skinora.Shared.Steam.ItemCertificateDecoder.CertificatePropertyId)
                .Select(p => p.StringValue)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            var trace = Skinora.Shared.Steam.ItemTrace.FromCertificate(certificate, asset.AssetId);
            switch (trace.Status)
            {
                case Skinora.Shared.Steam.ItemTraceStatus.Traced
                    when string.Equals(trace.Key, traceKey, StringComparison.Ordinal):
                    matches.Add(asset.AssetId);
                    break;
                case Skinora.Shared.Steam.ItemTraceStatus.Invalid:
                    untrusted++;
                    break;
            }
        }
        return (matches, untrusted);
    }

    private static bool BypassCache(InventoryReadFreshness freshness) =>
        freshness == InventoryReadFreshness.Fresh;
}
