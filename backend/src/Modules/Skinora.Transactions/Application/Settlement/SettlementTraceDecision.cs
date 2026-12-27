using Skinora.Transactions.Application.Steam;

namespace Skinora.Transactions.Application.Settlement;

/// <summary>
/// T172g — the trace settlement rule (02 §4.5.1, kabul kriteri 6) as a pure
/// function: one partner-inventory read of the buyer, the transaction's trace
/// state and the clock in; one step out. No I/O, so every branch is testable
/// and mutation-testable on its own.
/// </summary>
/// <remarks>
/// <para>
/// <b>The rule.</b> Steam's Trade Protection keeps a received item in the
/// buyer's context 16 ("Trade-protected Items") for 7 days, during which the
/// seller can reverse the trade. Once it is in context 2 the protection is over
/// and — per Steam's FAQ — the trade can no longer be reversed. So: context 16
/// → wait; context 2 → wait for a SECOND context-2 sighting at least
/// <c>settlement.unprotected_second_sighting_minutes</c> later, then verified.
/// </para>
/// <para>
/// <b>Why two sightings.</b> One read can be stale or an outlier, and a reversal
/// started just before the boundary may reach the view late (plan K9). The
/// first sighting is stamped on the transaction, so the two are necessarily
/// different rounds.
/// </para>
/// <para>
/// <b>Back to 16 after 2</b> is not expected; the stamp is reset (the next
/// context-2 sighting starts over) and the caller logs a warning.
/// <b>Gone after 2</b> → ambiguous departure: protection had ended, so the buyer
/// may have traded it onward; a human decides.
/// </para>
/// </remarks>
public static class SettlementTraceDecision
{
    public static SettlementTraceStep Decide(
        DateTime? unprotectedFirstSeenAt,
        PartnerTraceReadResult read,
        DateTime nowUtc,
        int secondSightingMinutes)
    {
        ArgumentNullException.ThrowIfNull(read);

        if (read.Outcome != PartnerTraceReadOutcome.Read)
            return new(SettlementTraceStepKind.Unreadable, unprotectedFirstSeenAt,
                $"Alıcının teklif listesi okunamadı ({read.Outcome}, {read.Detail ?? "-"}).");

        if (read.TotalMatches > 1)
            return new(SettlementTraceStepKind.TwinTrace, unprotectedFirstSeenAt,
                $"Alıcıda aynı izli {read.TotalMatches} eşya var (bağlam 16: {read.Context16Matches.Count}, "
                + $"bağlam 2: {read.Context2Matches.Count}) — hangisinin bu işlemin eşyası olduğu ayırt edilemez.");

        // Still protected → wait. How long a wait may last is CapOverdue's
        // question, asked of every waiting step alike (validation round 2, S1).
        if (read.Context16Matches.Count == 1)
        {
            return new(
                unprotectedFirstSeenAt is null
                    ? SettlementTraceStepKind.WaitProtected
                    : SettlementTraceStepKind.WaitProtectedAgain,
                null,
                "Eşya alıcının korumalı bağlamında (16) — koruma sürüyor, bekleniyor.");
        }

        if (read.Context2Matches.Count == 1)
        {
            if (unprotectedFirstSeenAt is not { } firstSeen)
                return new(SettlementTraceStepKind.WaitFirstUnprotected, nowUtc,
                    "Eşya alıcının açık bağlamında (2) ilk kez görüldü — ikinci görüş bekleniyor.");

            if (nowUtc - firstSeen >= TimeSpan.FromMinutes(secondSightingMinutes))
                return new(SettlementTraceStepKind.Verified, firstSeen,
                    $"Eşya alıcının açık bağlamında (2) iki ayrı okumada görüldü ({firstSeen:O} ve "
                    + $"{nowUtc:O}, arada ≥ {secondSightingMinutes} dk) — koruma bitti, takas geri alınamaz.");

            return new(SettlementTraceStepKind.WaitSecondSighting, firstSeen,
                $"Eşya bağlam 2'de yeniden görüldü; ilk görüşten bu yana {secondSightingMinutes} dk geçmedi.");
        }

        // Not with the buyer in either context.
        if (unprotectedFirstSeenAt is not null)
            return new(SettlementTraceStepKind.LeftAfterUnprotected, unprotectedFirstSeenAt,
                "Eşya bağlam 2'de görüldükten sonra alıcıdan ayrıldı — koruma bitmişken devretmiş olabilir.");

        return new(SettlementTraceStepKind.NotWithBuyer, null,
            "Eşya alıcının teklif listesinde (bağlam 16 ve 2) yok.");
    }

    /// <summary>
    /// The reads that lead to an admin escalation that sticks (twin trace,
    /// not with the buyer — and through the latter the reversal signature and
    /// the ambiguous departure).
    /// </summary>
    public static bool IsAnomaly(SettlementTraceStepKind kind) =>
        kind is SettlementTraceStepKind.TwinTrace
            or SettlementTraceStepKind.LeftAfterUnprotected
            or SettlementTraceStepKind.NotWithBuyer;

    /// <summary>
    /// An anomaly counts only when it is still there
    /// <paramref name="confirmationMinutes"/> after it was first seen, with no
    /// clean read in between (T172g validation round 1, B-1 / B-4; the time gap
    /// is T172r): one read can catch a passing Steam state (an item between
    /// contexts, a momentary empty answer), and the escalation it would raise is
    /// sticky — an honest seller's payout waits for an admin. Until then every
    /// anomalous read is <see cref="SettlementTraceStepKind.AnomalyUnconfirmed"/>
    /// (wait); a clean read starts the count over; an unreadable round is no
    /// read and changes nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why a gap and not just "the next read".</b> The rule was written when
    /// reads were 15 minutes apart. In the fast window they are 20 seconds
    /// apart, and two reads that close can show the same passing state.
    /// </para>
    /// <para>
    /// <b>Payment is never brought forward.</b> This only delays the
    /// escalation. <see cref="SettlementTraceStepKind.Verified"/> still comes
    /// only from <see cref="Decide"/> — two context-2 sightings at least the
    /// configured minutes apart — and a context-2 sighting pair that straddles
    /// an anomaly does not count: the first clean context-2 read after an
    /// anomaly becomes a NEW first sighting (<c>WaitFirstUnprotected</c>), so
    /// the item must again be seen twice, the configured minutes apart, with no
    /// anomaly between.
    /// </para>
    /// <para>
    /// The deferred step keeps the raw step's <c>UnprotectedFirstSeenAt</c>, so
    /// the confirming read classifies the departure exactly as before (after a
    /// context-2 sighting: ambiguous departure, never a reversal).
    /// </para>
    /// </remarks>
    /// <param name="raw">The step <see cref="Decide"/> returned for this read.</param>
    /// <param name="anomalySeenAt"><c>Transaction.SettlementAnomalySeenAt</c> before this read.</param>
    /// <param name="confirmationMinutes">
    /// The second-sighting gap (<c>settlement.unprotected_second_sighting_minutes</c>)
    /// — one setting for "two reads far enough apart to be two observations".
    /// </param>
    public static SettlementAnomalyGate ConfirmAnomaly(
        SettlementTraceStep raw,
        DateTime? anomalySeenAt,
        DateTime nowUtc,
        int confirmationMinutes)
    {
        ArgumentNullException.ThrowIfNull(raw);

        if (raw.Kind == SettlementTraceStepKind.Unreadable)
            return new(raw, anomalySeenAt);

        if (IsAnomaly(raw.Kind))
        {
            if (anomalySeenAt is { } since && nowUtc - since >= TimeSpan.FromMinutes(confirmationMinutes))
                return new(raw, since);

            return new(
                new SettlementTraceStep(
                    SettlementTraceStepKind.AnomalyUnconfirmed,
                    raw.UnprotectedFirstSeenAt,
                    raw.Detail + $" Anormal okuma henüz teyitsiz — ilk görülüşünden {confirmationMinutes} dk sonra, "
                    + "araya temiz okuma girmeden yine görülürse admin'e gider; ödeme bekler."),
                anomalySeenAt ?? nowUtc);
        }

        if (anomalySeenAt is not null
            && raw.Kind is SettlementTraceStepKind.WaitSecondSighting or SettlementTraceStepKind.Verified)
        {
            return new(
                new SettlementTraceStep(
                    SettlementTraceStepKind.WaitFirstUnprotected,
                    nowUtc,
                    $"Eşya alıcının açık bağlamında (2); {anomalySeenAt:O} okumasındaki anormallikten sonraki "
                    + "ilk temiz görüş — iki görüş sayımı yeniden başladı."),
                null);
        }

        return new(raw, null);
    }

    /// <summary>
    /// T172r — nothing is decided before <c>PayoutEligibleAt</c>. Fast reading
    /// starts ten minutes ahead of it, and what those reads find is only
    /// recorded: a completed pair of sightings becomes
    /// <see cref="SettlementTraceStepKind.VerifiedBeforeEligible"/> (the caller
    /// stamps it, the payout opens at <c>PayoutEligibleAt</c>), a confirmed
    /// anomaly stays unconfirmed until the first read at or after it.
    /// </summary>
    /// <remarks>
    /// Runs after <see cref="ConfirmAnomaly"/>. The stamps of the step are
    /// carried, so the first read past <c>PayoutEligibleAt</c> reaches the same
    /// conclusion the early one would have.
    /// </remarks>
    public static SettlementTraceStep HoldUntilEligible(
        SettlementTraceStep step,
        DateTime payoutEligibleAt,
        DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(step);

        if (nowUtc >= payoutEligibleAt) return step;

        if (step.Kind == SettlementTraceStepKind.Verified)
            return step with
            {
                Kind = SettlementTraceStepKind.VerifiedBeforeEligible,
                Detail = step.Detail + $" Ödeme zamanı ({payoutEligibleAt:O}) henüz gelmedi — sonuç saklandı, "
                    + "ödeme o anda açılır.",
            };

        if (IsAnomaly(step.Kind))
            return step with
            {
                Kind = SettlementTraceStepKind.AnomalyUnconfirmed,
                Detail = step.Detail + $" Ödeme zamanından ({payoutEligibleAt:O}) önce karar verilmez — "
                    + "sonraki okumada da görülürse o zaman değerlendirilir.",
            };

        return step;
    }

    /// <summary>
    /// True for the steps that only wait: the item is with the buyer (or an
    /// anomalous read is not yet confirmed) and a later read is expected to
    /// settle it.
    /// </summary>
    public static bool IsWaiting(SettlementTraceStepKind kind) =>
        kind is SettlementTraceStepKind.WaitProtected
            or SettlementTraceStepKind.WaitProtectedAgain
            or SettlementTraceStepKind.WaitFirstUnprotected
            or SettlementTraceStepKind.WaitSecondSighting
            or SettlementTraceStepKind.AnomalyUnconfirmed;

    /// <summary>
    /// The ceiling on waiting (T172g validation round 2, S1): once
    /// <c>PayoutEligibleAt + settlement.protection_overdue_hours</c> has passed
    /// and the settlement is still not verified, a waiting step becomes
    /// <see cref="SettlementTraceStepKind.ProtectionOverdue"/> — whatever the
    /// wait was for: the item still in context 16, a second context-2 sighting
    /// not yet due, or anomalous and clean reads alternating so that neither
    /// the two-sighting count nor the anomaly confirmation ever completes.
    /// Without it the last case waited forever, silently.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It never moves money.</b> Only waiting steps are touched: a verified
    /// step, an escalating one and an unreadable round pass through unchanged
    /// (unreadable rounds have their own threshold,
    /// <c>settlement.unreadable_escalation_hours</c>). The escalation parks the
    /// payout like every other; the stamps are carried, so a later round can
    /// still verify on two clean context-2 sightings.
    /// </para>
    /// <para>
    /// <b>Once.</b> The job's escalation is idempotent on
    /// <c>SettlementEscalatedAt</c>; this function only names the step.
    /// </para>
    /// </remarks>
    public static SettlementTraceStep CapOverdue(
        SettlementTraceStep step,
        DateTime payoutEligibleAt,
        DateTime nowUtc,
        int protectionOverdueHours)
    {
        ArgumentNullException.ThrowIfNull(step);

        if (!IsWaiting(step.Kind)) return step;
        if (nowUtc <= payoutEligibleAt + TimeSpan.FromHours(protectionOverdueHours)) return step;

        var cause = step.Kind switch
        {
            SettlementTraceStepKind.WaitProtected or SettlementTraceStepKind.WaitProtectedAgain =>
                "eşya hâlâ alıcının korumalı bağlamında (16) — koruma beklenenden uzun sürdü",
            SettlementTraceStepKind.AnomalyUnconfirmed =>
                "son okuma anormal (teyitsiz) — anormal ve temiz okumalar dönüşümlü geliyor olabilir",
            _ => "eşya bağlam 2'de, ama yeterli arayla iki temiz görüş tamamlanamadı "
                + "(araya anormal okuma girmiş olabilir)",
        };

        return new(
            SettlementTraceStepKind.ProtectionOverdue,
            step.UnprotectedFirstSeenAt,
            $"Mutabakat pencere başlangıcından {protectionOverdueHours} saat sonra hâlâ doğrulanmadı: {cause}. "
            + $"Son okuma: {step.Detail}");
    }
}

/// <param name="Step">The step to act on.</param>
/// <param name="AnomalySeenAt">The value <c>Transaction.SettlementAnomalySeenAt</c> must hold after this read.</param>
public sealed record SettlementAnomalyGate(SettlementTraceStep Step, DateTime? AnomalySeenAt);

public enum SettlementTraceStepKind
{
    Verified,
    WaitProtected,

    /// <summary>Back in context 16 after a context-2 sighting — stamp reset, warning.</summary>
    WaitProtectedAgain,
    WaitFirstUnprotected,
    WaitSecondSighting,

    /// <summary>
    /// A waiting step past <c>PayoutEligibleAt + settlement.protection_overdue_hours</c>
    /// (<see cref="SettlementTraceDecision.CapOverdue"/>): admin, once.
    /// </summary>
    ProtectionOverdue,
    TwinTrace,
    LeftAfterUnprotected,
    NotWithBuyer,
    Unreadable,

    /// <summary>
    /// An anomalous read whose run is not old enough yet
    /// (<see cref="SettlementTraceDecision.ConfirmAnomaly"/>), or that came before
    /// <c>PayoutEligibleAt</c>: wait before escalating.
    /// </summary>
    AnomalyUnconfirmed,

    /// <summary>
    /// T172r — both context-2 sightings are in, but <c>PayoutEligibleAt</c> is
    /// still ahead (<see cref="SettlementTraceDecision.HoldUntilEligible"/>).
    /// </summary>
    VerifiedBeforeEligible,
}

/// <param name="UnprotectedFirstSeenAt">The value <c>Transaction.SettlementUnprotectedFirstSeenAt</c> must hold after this step.</param>
public sealed record SettlementTraceStep(
    SettlementTraceStepKind Kind,
    DateTime? UnprotectedFirstSeenAt,
    string Detail);
