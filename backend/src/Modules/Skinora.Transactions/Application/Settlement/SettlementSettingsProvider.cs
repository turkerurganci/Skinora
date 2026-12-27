using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Persistence;

namespace Skinora.Transactions.Application.Settlement;

/// <summary>
/// SystemSetting-backed live reader for the settlement window (T129 — 02
/// §4.5.1). Mirrors <c>GasFeeSettingsProvider</c> / <c>TransactionLimitsProvider</c>:
/// direct <c>AsNoTracking</c> dictionary fetch, no caching, documented defaults
/// when a row is missing or malformed.
/// </summary>
/// <remarks>
/// Every fallback here is the SAFE direction, not merely the seeded one. A
/// poisoned <c>payout_settlement_days</c> row must never shorten the window
/// below Steam's reversal period (that is the whole protection), and a poisoned
/// gate row must never read as "auto-refund enabled" — so the day count is
/// floored at <see cref="SystemSettingsValidatorFloorDays"/> on the read side
/// too, and anything other than a parsable <c>true</c> keeps the gate closed.
/// </remarks>
public sealed class SettlementSettingsProvider : ISettlementSettingsProvider
{
    public const string SettlementDaysKey = "payout_settlement_days";
    public const string UnreadableEscalationHoursKey = "settlement.unreadable_escalation_hours";
    public const string ReversalAutoRefundEnabledKey = "settlement.reversal_auto_refund_enabled";

    /// <summary>
    /// Seeded default — Steam's 7-day reversal window. T172g (owner decision
    /// S3/K3, 2026-12-08): 8 → 7. The day of margin is no longer what protects
    /// the payout — the trace settlement waits for the item to leave the
    /// buyer's "Trade-protected Items" context and be seen twice in context 2,
    /// so the window only says when that frequent reading starts. Delivery is
    /// never before the trade, so the reading starts at or after the nominal
    /// end of protection.
    /// </summary>
    public const int DefaultSettlementDays = 7;

    // --- T172g trace settlement (02 §4.5.1) ---
    public const string UnprotectedSecondSightingMinutesKey = "settlement.unprotected_second_sighting_minutes";
    public const string TraceReadIntervalMinutesKey = "settlement.trace_read_interval_minutes";
    public const string ProtectionOverdueHoursKey = "settlement.protection_overdue_hours";

    /// <summary>
    /// Two context-2 sightings at least this far apart — guards against one stale
    /// or outlying read, and against a reversal started just before the boundary
    /// showing up late. T172r (owner decision, 2026-12-27): 60 → 10; the hour was
    /// itself the time in which a buyer could move the item on and leave the
    /// payout to an admin. A non-positive value falls back here (never to "one
    /// sighting is enough").
    /// </summary>
    public const int DefaultUnprotectedSecondSightingMinutes = 10;

    /// <summary>How often a trace-route row is re-read outside its fast window (T172r; rate budget, 08 §2.6).</summary>
    public const int DefaultTraceReadIntervalMinutes = 15;

    /// <summary>Context 16 this long past the window start → admin.</summary>
    public const int DefaultProtectionOverdueHours = 48;

    /// <summary>Seeded default for the unreadable-inventory escalation.</summary>
    public const int DefaultUnreadableEscalationHours = 48;

    /// <summary>
    /// Read-side floor, mirroring <c>SystemSettingsValidator.MinimumSettlementDays</c>.
    /// Duplicated as a literal because Skinora.Transactions does not reference
    /// the Platform settings application layer (same reason
    /// <c>SweepQueueJob.HotWalletAddressKey</c> is duplicated).
    /// </summary>
    public const int SystemSettingsValidatorFloorDays = 7;

    private static readonly string[] _allKeys =
    [
        SettlementDaysKey,
        UnreadableEscalationHoursKey,
        ReversalAutoRefundEnabledKey,
        UnprotectedSecondSightingMinutesKey,
        TraceReadIntervalMinutesKey,
        ProtectionOverdueHoursKey,
    ];

    private readonly AppDbContext _db;

    public SettlementSettingsProvider(AppDbContext db)
    {
        _db = db;
    }

    public async Task<SettlementSettings> GetAsync(CancellationToken cancellationToken)
    {
        var rows = await _db.Set<SystemSetting>()
            .AsNoTracking()
            .Where(s => _allKeys.Contains(s.Key) && s.IsConfigured)
            .Select(s => new { s.Key, s.Value })
            .ToDictionaryAsync(r => r.Key, r => r.Value, cancellationToken);

        return new SettlementSettings(
            SettlementDays: ReadSettlementDays(rows),
            UnreadableEscalationHours: ReadUnreadableEscalationHours(rows),
            ReversalAutoRefundEnabled: ReadReversalAutoRefundEnabled(rows))
        {
            UnprotectedSecondSightingMinutes =
                ReadPositive(rows, UnprotectedSecondSightingMinutesKey, DefaultUnprotectedSecondSightingMinutes),
            TraceReadIntervalMinutes =
                ReadPositive(rows, TraceReadIntervalMinutesKey, DefaultTraceReadIntervalMinutes),
            ProtectionOverdueHours =
                ReadPositive(rows, ProtectionOverdueHoursKey, DefaultProtectionOverdueHours),
        };
    }

    private static int ReadSettlementDays(IReadOnlyDictionary<string, string?> rows)
    {
        if (rows.TryGetValue(SettlementDaysKey, out var raw)
            && raw is not null
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed >= SystemSettingsValidatorFloorDays)
        {
            return parsed;
        }
        return DefaultSettlementDays;
    }

    private static int ReadUnreadableEscalationHours(IReadOnlyDictionary<string, string?> rows)
    {
        if (rows.TryGetValue(UnreadableEscalationHoursKey, out var raw)
            && raw is not null
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
        {
            return parsed;
        }
        return DefaultUnreadableEscalationHours;
    }

    private static int ReadPositive(IReadOnlyDictionary<string, string?> rows, string key, int fallback)
    {
        if (rows.TryGetValue(key, out var raw)
            && raw is not null
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
        {
            return parsed;
        }
        return fallback;
    }

    private static bool ReadReversalAutoRefundEnabled(IReadOnlyDictionary<string, string?> rows)
    {
        // Fail-closed, exactly like DeliveryVerificationService's launch gate: a
        // wrongly closed gate delays a decision until a human looks, a wrongly
        // open one refunds a buyer and fraud-flags a seller on an inference no
        // real reversal has ever been measured against (T122 runbook §7).
        return rows.TryGetValue(ReversalAutoRefundEnabledKey, out var raw)
            && bool.TryParse(raw, out var enabled)
            && enabled;
    }
}
