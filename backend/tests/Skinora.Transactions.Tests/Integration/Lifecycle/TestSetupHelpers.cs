using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Transactions.Tests.Integration.Lifecycle;

/// <summary>
/// Per-test helpers shared across the lifecycle integration suite. Lives
/// outside <see cref="Skinora.Shared.Tests.Integration.IntegrationTestBase"/>
/// so the base stays generic.
/// </summary>
internal static class TestSetupHelpers
{
    /// <summary>
    /// Sets the SystemSetting row for <paramref name="key"/> to a configured
    /// value, inserting if missing. Used to flip individual T45 settings on
    /// per test without depending on the migration seed (some seed rows ship
    /// as <c>IsConfigured=false</c>). Key is the natural unique key, so we
    /// look up by Key rather than by Id to coexist with the seeded rows.
    /// </summary>
    public static async Task ConfigureSettingAsync(this AppDbContext context, string key, string value)
    {
        var existing = await context.Set<SystemSetting>()
            .FirstOrDefaultAsync(s => s.Key == key);
        if (existing is null)
        {
            context.Set<SystemSetting>().Add(new SystemSetting
            {
                Id = Guid.NewGuid(),
                Key = key,
                Value = value,
                IsConfigured = true,
                DataType = "string",
                Category = "Test",
            });
        }
        else
        {
            existing.Value = value;
            existing.IsConfigured = true;
        }
        await context.SaveChangesAsync();
    }
}

/// <summary>
/// Test double for <see cref="ISteamInventoryReader"/>. Returns the
/// configured snapshot for a single (steamId, assetId) tuple, otherwise
/// <c>null</c> — mirrors the production stub's fail-closed behavior.
/// </summary>
internal sealed class FakeSteamInventoryReader : ISteamInventoryReader
{
    private readonly Dictionary<(string steamId, string assetId), InventoryItemSnapshot> _items = [];

    /// <summary>
    /// T121 — forces every read to the given non-readable outcome (08 §2.3),
    /// so tests can drive "profile private" and "Steam down" separately from
    /// "inventory read, asset absent". <c>null</c> (default) means the
    /// inventory is readable and the registered items are the truth.
    /// </summary>
    public InventoryVisibility? ForcedVisibility { get; set; }

    /// <summary>
    /// P2P-InventoryUnauthorizedMapping — the item read answers Steam's 401
    /// (<see cref="InventoryLookupResult.NoInventory"/>: Unavailable with the
    /// "no CS2 inventory" reason attached). Takes precedence over
    /// <see cref="ForcedVisibility"/>.
    /// </summary>
    public bool ForcedNoInventory { get; set; }

    /// <summary>T228 — the item read answers <see cref="InventoryLookupResult.Incomplete"/>.</summary>
    public bool ForcedIncomplete { get; set; }

    /// <summary>
    /// T123 — the freshness every call arrived with, newest last. Lets a test
    /// assert that confirm-ready asked for an uncached read (07 §7.6a) without
    /// reaching into the HTTP layer.
    /// </summary>
    public List<InventoryReadFreshness> ItemReadFreshness { get; } = [];

    /// <summary>T123 — same, for the baseline capture (03 §2.3 step 3).</summary>
    public List<InventoryReadFreshness> BaselineReadFreshness { get; } = [];

    /// <summary>
    /// T123 — forces the baseline capture to a non-readable outcome
    /// independently of <see cref="ForcedVisibility"/>. The two inventories in
    /// play belong to different people: the seller's may be readable while the
    /// buyer's is hidden, which is precisely the case 03 §2.3 says must NOT
    /// block the transaction.
    /// </summary>
    public InventoryVisibility? ForcedBaselineVisibility { get; set; }

    /// <summary>
    /// T128 — runs at the start of every <see cref="GetItemAsync"/> call. The
    /// create pipeline reads the inventory immediately after the 02 §2.3
    /// uniqueness gate and well before <c>SaveChanges</c>, so a test that wants
    /// to interleave a competing write into exactly that window has a
    /// deterministic seam here instead of a real thread race.
    /// </summary>
    public Func<Task>? OnItemRead { get; set; }

    /// <summary>
    /// Register <paramref name="item"/> in <paramref name="steamId"/>'s public
    /// inventory. T172g — an item registered WITHOUT asset properties gets a
    /// synthetic Item Certificate (itemid = asset id, look derived from the
    /// asset id — <see cref="DefaultTraceKeyFor"/>), the way every CS2 weapon
    /// skin carries one; pass <paramref name="untraceable"/> for an item type
    /// without one (case, sticker, agent…). Items registered with explicit
    /// properties are stored as given.
    /// </summary>
    public void Register(string steamId, InventoryItemSnapshot item, bool untraceable = false)
    {
        if (!untraceable && item.AssetProperties.Count == 0 && ulong.TryParse(item.AssetId, out _))
        {
            item = item with { AssetProperties = [CertificateProperty(DefaultCertificateFor(item.AssetId))] };
        }
        _items[(steamId, item.AssetId)] = item;
    }

    // ================= T172g — item trace =================

    /// <summary>The Item Certificate property (propertyid 6) carrying <paramref name="hex"/>.</summary>
    public static InventoryAssetProperty CertificateProperty(string hex) =>
        new(Skinora.Shared.Steam.ItemCertificateDecoder.CertificatePropertyId, "Item Certificate",
            IntValue: null, FloatValue: null, StringValue: hex);

    /// <summary>The synthetic certificate <see cref="Register"/> attaches to <paramref name="assetId"/>.</summary>
    public static string DefaultCertificateFor(string assetId)
    {
        var (seed, wear) = Skinora.Shared.Tests.TestSupport.ItemCertificateBuilder.LookOf(assetId);
        return Skinora.Shared.Tests.TestSupport.ItemCertificateBuilder.ForAsset(assetId, seed, wear);
    }

    /// <summary>
    /// The trace key of the item <see cref="Register"/> stored under
    /// <paramref name="assetId"/> — i.e. the <c>Transaction.ItemTraceKey</c> a
    /// listing of that asset records. Stays the same when the item later shows
    /// up under a different asset id (a trade rotates it).
    /// </summary>
    public static string DefaultTraceKeyFor(string assetId)
    {
        var (seed, wear) = Skinora.Shared.Tests.TestSupport.ItemCertificateBuilder.LookOf(assetId);
        return Skinora.Shared.Tests.TestSupport.ItemCertificateBuilder.TraceKeyFor(seed, wear);
    }

    private readonly Dictionary<string, Dictionary<string, (int Context16, int Context2)>> _partnerTraces = [];
    private readonly Dictionary<string, PartnerTraceReadResult> _forcedPartner = [];

    /// <summary>
    /// Every partner-inventory read, oldest first: (steamId, token, traceKey).
    /// </summary>
    public List<(string SteamId, string Token, string TraceKey)> PartnerReads { get; } = [];

    /// <summary>Every public-inventory trace search, oldest first: (steamId, traceKey).</summary>
    public List<(string SteamId, string TraceKey)> PublicTraceSearches { get; } = [];

    /// <summary>
    /// Forces every partner-inventory read (any account) to this outcome.
    /// Per-account forcing (<see cref="ForcePartnerOutcome"/>) wins over it.
    /// </summary>
    public PartnerTraceReadOutcome? ForcedPartnerOutcome { get; set; }

    /// <summary>
    /// Place <paramref name="traceKey"/> in <paramref name="steamId"/>'s
    /// partner inventory: <paramref name="context16"/> copies trade-protected,
    /// <paramref name="context2"/> ordinary. (0, 0) removes it. Asset ids are
    /// synthetic and stable per (account, trace, context, index).
    /// </summary>
    public void SetPartnerTrace(string steamId, string traceKey, int context16 = 0, int context2 = 0)
    {
        if (!_partnerTraces.TryGetValue(steamId, out var traces))
            _partnerTraces[steamId] = traces = [];
        if (context16 == 0 && context2 == 0) traces.Remove(traceKey);
        else traces[traceKey] = (context16, context2);
    }

    /// <summary>
    /// T172g validation round 1, B-1 — the item moved 16 → 2 between the two
    /// requests of ONE read: Steam answered the same asset id in both contexts.
    /// Wins over <see cref="SetPartnerTrace"/> for that account and trace.
    /// </summary>
    public void SetPartnerTraceInBothContexts(string steamId, string traceKey, string assetId) =>
        _partnerTracesInBoth[steamId] = (traceKey, assetId);

    private readonly Dictionary<string, (string TraceKey, string AssetId)> _partnerTracesInBoth = [];

    /// <summary>Remove every trace from every partner inventory.</summary>
    public void ClearPartnerTraces()
    {
        _partnerTraces.Clear();
        _partnerTracesInBoth.Clear();
    }

    /// <summary>Force <paramref name="steamId"/>'s partner-inventory reads to InvalidLink / Unreadable; null clears.</summary>
    public void ForcePartnerOutcome(string steamId, PartnerTraceReadOutcome? outcome)
    {
        if (outcome is null) _forcedPartner.Remove(steamId);
        else _forcedPartner[steamId] = Forced(outcome.Value);
    }

    private static PartnerTraceReadResult Forced(PartnerTraceReadOutcome outcome) => outcome switch
    {
        PartnerTraceReadOutcome.InvalidLink => PartnerTraceReadResult.InvalidLink("TRADE_LINK_INVALID"),
        PartnerTraceReadOutcome.Unreadable => PartnerTraceReadResult.Unreadable("STEAM_UNAVAILABLE"),
        _ => PartnerTraceReadResult.Read([], []),
    };

    public Task<PartnerTraceReadResult> ReadPartnerTraceAsync(
        string steamId64,
        string tradeToken,
        string traceKey,
        CancellationToken cancellationToken)
    {
        PartnerReads.Add((steamId64, tradeToken, traceKey));

        if (_forcedPartner.TryGetValue(steamId64, out var forced)
            && forced.Outcome != PartnerTraceReadOutcome.Read)
            return Task.FromResult(forced);
        if (ForcedPartnerOutcome is { } global && global != PartnerTraceReadOutcome.Read)
            return Task.FromResult(Forced(global));

        if (_partnerTracesInBoth.TryGetValue(steamId64, out var inBoth)
            && string.Equals(inBoth.TraceKey, traceKey, StringComparison.Ordinal))
            return Task.FromResult(PartnerTraceReadResult.Read([inBoth.AssetId], [inBoth.AssetId]));

        var (c16, c2) = _partnerTraces.TryGetValue(steamId64, out var traces)
            && traces.TryGetValue(traceKey, out var counts)
                ? counts
                : (0, 0);
        return Task.FromResult(PartnerTraceReadResult.Read(
            SyntheticAssetIds(steamId64, 16, c16), SyntheticAssetIds(steamId64, 2, c2)));
    }

    /// <summary>
    /// The anonymous public-inventory search (seller side of the settlement
    /// reversal signature): registered items of <paramref name="steamId64"/>
    /// whose certificate traces to <paramref name="traceKey"/>, plus any
    /// context-2 copies placed with <see cref="SetPartnerTrace"/>.
    /// </summary>
    public Task<PartnerTraceReadResult> FindTraceInPublicInventoryAsync(
        string steamId64,
        string traceKey,
        CancellationToken cancellationToken)
    {
        PublicTraceSearches.Add((steamId64, traceKey));

        if (ForcedVisibility is InventoryVisibility.Private or InventoryVisibility.Unavailable)
            return Task.FromResult(PartnerTraceReadResult.Unreadable(ForcedVisibility.ToString()));

        var registered = _items
            .Where(kv => kv.Key.steamId == steamId64)
            .Where(kv => string.Equals(InventoryItemTrace.Of(kv.Value).Key, traceKey, StringComparison.Ordinal))
            .Select(kv => kv.Value.AssetId);
        var placed = _partnerTraces.TryGetValue(steamId64, out var traces)
            && traces.TryGetValue(traceKey, out var counts)
                ? SyntheticAssetIds(steamId64, 2, counts.Context2)
                : [];
        return Task.FromResult(PartnerTraceReadResult.Read([], [.. registered, .. placed]));
    }

    private static List<string> SyntheticAssetIds(string steamId, int context, int count) =>
        [.. Enumerable.Range(0, count).Select(i => $"9{context:D2}{i:D2}{(steamId.Length >= 5 ? steamId[^5..] : steamId)}")];

    public async Task<InventoryLookupResult> GetItemAsync(
        string steamId64,
        string itemAssetId,
        InventoryReadFreshness freshness,
        CancellationToken cancellationToken)
    {
        ItemReadFreshness.Add(freshness);

        if (OnItemRead is not null)
        {
            await OnItemRead();
        }

        return await GetItemCoreAsync(steamId64, itemAssetId);
    }

    private Task<InventoryLookupResult> GetItemCoreAsync(string steamId64, string itemAssetId)
    {
        if (ForcedNoInventory)
            return Task.FromResult(InventoryLookupResult.NoInventory);
        if (ForcedIncomplete)
            return Task.FromResult(InventoryLookupResult.Incomplete);
        if (ForcedVisibility is InventoryVisibility.Private)
            return Task.FromResult(InventoryLookupResult.Private);
        if (ForcedVisibility is InventoryVisibility.Unavailable)
            return Task.FromResult(InventoryLookupResult.Unavailable);

        return Task.FromResult(_items.TryGetValue((steamId64, itemAssetId), out var item)
            ? InventoryLookupResult.Found(item)
            : InventoryLookupResult.NotFound);
    }

    public Task<InventoryClassBaselineResult> CaptureClassBaselineAsync(
        string steamId64,
        string classId,
        string? instanceId,
        InventoryReadFreshness freshness,
        CancellationToken cancellationToken)
    {
        BaselineReadFreshness.Add(freshness);

        if (ForcedBaselineVisibility is InventoryVisibility.Private)
            return Task.FromResult(InventoryClassBaselineResult.Private);
        if (ForcedBaselineVisibility is InventoryVisibility.Unavailable)
            return Task.FromResult(InventoryClassBaselineResult.Unavailable);

        // Counts the registered items of that owner whose class matches — the
        // same (classId, instanceId) rule the sidecar reader applies, so a test
        // registering two copies of one skin gets a baseline of two.
        // T125 — the registered snapshot's asset properties ride along, so tests
        // can exercise the launch-gate capture without a second fixture.
        var assets = _items
            .Where(kv => kv.Key.steamId == steamId64
                && string.Equals(kv.Value.ClassId, classId, StringComparison.Ordinal)
                && (instanceId is null
                    || string.Equals(kv.Value.InstanceId, instanceId, StringComparison.Ordinal)))
            .Select(kv => new InventoryClassAsset(kv.Value.AssetId, kv.Value.AssetProperties))
            .OrderBy(a => a.AssetId, StringComparer.Ordinal)
            .ToList();

        return Task.FromResult(
            InventoryClassBaselineResult.Captured(assets, ClassIdsOf(steamId64)));
    }

    /// <summary>T130 — same registry, projected inventory-wide (06 §3.5 BuyerBaselineClassIds).</summary>
    public Task<InventoryFingerprintResult> CaptureInventoryFingerprintAsync(
        string steamId64,
        InventoryReadFreshness freshness,
        CancellationToken cancellationToken)
    {
        FingerprintReadFreshness.Add(freshness);

        if (ForcedFingerprintVisibility is InventoryVisibility.Private)
            return Task.FromResult(InventoryFingerprintResult.Private);
        if (ForcedFingerprintVisibility is InventoryVisibility.Unavailable)
            return Task.FromResult(InventoryFingerprintResult.Unavailable);

        var assets = _items
            .Where(kv => kv.Key.steamId == steamId64)
            .Select(kv => new InventoryFingerprintEntry(
                kv.Value.AssetId, kv.Value.ClassId, kv.Value.InstanceId, kv.Value.Name))
            .OrderBy(a => a.AssetId, StringComparer.Ordinal)
            .ToList();

        return Task.FromResult(InventoryFingerprintResult.Captured(assets));
    }

    /// <summary>T130 — the freshness every fingerprint call arrived with.</summary>
    public List<InventoryReadFreshness> FingerprintReadFreshness { get; } = [];

    /// <summary>T130 — forces the fingerprint read to a non-readable outcome.</summary>
    public InventoryVisibility? ForcedFingerprintVisibility { get; set; }

    private IReadOnlyList<string> ClassIdsOf(string steamId64) =>
    [
        .. _items
            .Where(kv => kv.Key.steamId == steamId64)
            .Select(kv => kv.Value.ClassId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
    ];
}

/// <summary>
/// Test double for <see cref="Skinora.Transactions.Application.Pricing.IMarketPriceProvider"/>.
/// </summary>
internal sealed class FakeMarketPriceProvider : Skinora.Transactions.Application.Pricing.IMarketPriceProvider
{
    public decimal? Price { get; set; }

    public Task<decimal?> TryGetMarketPriceAsync(
        string marketHashName,
        Skinora.Shared.Enums.StablecoinType denomination, CancellationToken cancellationToken)
        => Task.FromResult(Price);
}

/// <summary>
/// Test double for <see cref="IPaymentAddressAllocator"/>. Records every
/// inbound transaction id and, by default, reports
/// <see cref="PaymentAddressAllocationStatus.TransactionIneligible"/> — the
/// status TransactionCreationService treats as a soft-skip. Individual
/// tests can flip <see cref="DefaultStatus"/> or assert on
/// <see cref="Allocations"/> to exercise allocator behavior.
/// </summary>
internal sealed class RecordingPaymentAddressAllocator : IPaymentAddressAllocator
{
    public List<Guid> Allocations { get; } = new();

    public PaymentAddressAllocationStatus DefaultStatus { get; set; }
        = PaymentAddressAllocationStatus.TransactionIneligible;

    public string? DefaultAddress { get; set; }

    public Task<PaymentAddressAllocationResult> AllocateAsync(
        Guid transactionId, CancellationToken cancellationToken)
    {
        Allocations.Add(transactionId);
        return Task.FromResult(new PaymentAddressAllocationResult(
            DefaultStatus,
            transactionId,
            DefaultAddress,
            HdWalletIndex: null,
            ErrorMessage: null));
    }
}
