namespace Skinora.Transactions.Application.Settlement;

/// <summary>
/// T172r — the fast-read switch (<c>SettlementFastPoll</c> section).
/// </summary>
/// <remarks>
/// Only on/off is configurable: the window, the pace and the share of the
/// platform queue are owner decisions (2026-12-27) and live as constants in
/// <see cref="SettlementReadSchedule"/>.
/// </remarks>
public sealed class SettlementFastPollOptions
{
    public const string SectionName = "SettlementFastPoll";

    /// <summary>
    /// Off = the behaviour before T172r: no read before <c>PayoutEligibleAt</c>,
    /// then one every <c>settlement.trace_read_interval_minutes</c>. For an
    /// operator facing a Steam 429 storm; needs a restart, not a build.
    /// </summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// T172r — when the settlement check may read a buyer's trade-offer inventory
/// (02 §4.5.1). Pure arithmetic, no I/O.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a fast window.</b> Once Trade Protection ends the buyer can move the
/// item on. If that happens before the settlement has seen it twice in the
/// unprotected context, the departure cannot be told from a reversal and an
/// honest seller's payout waits for an admin. The longer the gap between reads,
/// the likelier that is; around the expected end of protection the reads are
/// therefore <see cref="FastReadSpacing"/> apart.
/// </para>
/// <para>
/// <b>The budget.</b> The platform account's queue carries 12 requests a minute
/// (08 §2.6) and a read costs two. One fast read per 20 s, across ALL
/// transactions, is 6 requests a minute — half. The rows take turns, so one
/// transaction is read every 20 s, two every 40 s, three every 60 s. Reads
/// outside the window have their own, smaller allowance; the rest is left to
/// the readiness check and the delivery verification.
/// </para>
/// </remarks>
public static class SettlementReadSchedule
{
    /// <summary>The job's own period; read times are compared on this grid.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(10);

    /// <summary>Fast reading starts this long before <c>PayoutEligibleAt</c>.</summary>
    public static readonly TimeSpan FastLead = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Fast reading stops this long after <c>PayoutEligibleAt</c> when the item
    /// is still protected; the ordinary interval takes over.
    /// </summary>
    public static readonly TimeSpan FastCap = TimeSpan.FromHours(2);

    /// <summary>Between two fast reads, whichever transactions they are for.</summary>
    public static readonly TimeSpan FastReadSpacing = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Between two ordinary reads — the ceiling the five-minute batch of ten
    /// used to give (2 reads a minute), without its bursts.
    /// </summary>
    public static readonly TimeSpan OrdinaryReadSpacing = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Between two ordinary reads while some transaction is in its fast window:
    /// both lanes at full load then take 8 of the 12 requests, not 10.
    /// </summary>
    public static readonly TimeSpan OrdinaryReadSpacingBesideFast = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long after <c>PayoutEligibleAt</c> the fast window runs once the item
    /// has been seen unprotected: the second sighting that is already on its way
    /// is not left to the ordinary interval. Still a fixed end — a sighting
    /// count that keeps restarting cannot hold the window open.
    /// </summary>
    public static TimeSpan FastCapAfterFirstSighting(int secondSightingMinutes) =>
        FastCap + TimeSpan.FromMinutes(secondSightingMinutes);

    /// <summary>
    /// Whether a transaction is in its fast window:
    /// <c>[PayoutEligibleAt − 10 min, PayoutEligibleAt + 2 h)</c>, the end moved
    /// out by the second-sighting gap once a first sighting is recorded.
    /// </summary>
    public static bool IsInFastWindow(
        DateTime payoutEligibleAt,
        DateTime? unprotectedFirstSeenAt,
        int secondSightingMinutes,
        DateTime nowUtc)
    {
        var cap = unprotectedFirstSeenAt is null
            ? FastCap
            : FastCapAfterFirstSighting(secondSightingMinutes);
        return payoutEligibleAt - FastLead <= nowUtc && nowUtc < payoutEligibleAt + cap;
    }

    /// <summary>
    /// Whether the lane whose last read started at <paramref name="lastReadAt"/>
    /// may read again.
    /// </summary>
    /// <remarks>
    /// Both instants are floored to the tick grid first. A tick starts a little
    /// late, never early, and by a different amount each time; comparing the raw
    /// instants would make 19.8 s "not yet" and turn a 20 s pace into 30 s. A
    /// last read in the future (the clock was set back) does not block the lane.
    /// </remarks>
    public static bool IsSlotFree(DateTime? lastReadAt, TimeSpan spacing, DateTime nowUtc)
    {
        if (lastReadAt is not { } last || last > nowUtc) return true;
        return FloorToTick(nowUtc) - FloorToTick(last) >= spacing;
    }

    private static DateTime FloorToTick(DateTime value) =>
        new(value.Ticks - value.Ticks % Tick.Ticks, value.Kind);
}
