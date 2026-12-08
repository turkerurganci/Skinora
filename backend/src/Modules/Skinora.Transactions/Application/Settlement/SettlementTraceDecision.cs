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
        DateTime payoutEligibleAt,
        DateTime? unprotectedFirstSeenAt,
        PartnerTraceReadResult read,
        DateTime nowUtc,
        int secondSightingMinutes,
        int protectionOverdueHours)
    {
        ArgumentNullException.ThrowIfNull(read);

        if (read.Outcome != PartnerTraceReadOutcome.Read)
            return new(SettlementTraceStepKind.Unreadable, unprotectedFirstSeenAt,
                $"Alıcının teklif listesi okunamadı ({read.Outcome}, {read.Detail ?? "-"}).");

        if (read.TotalMatches > 1)
            return new(SettlementTraceStepKind.TwinTrace, unprotectedFirstSeenAt,
                $"Alıcıda aynı izli {read.TotalMatches} eşya var (bağlam 16: {read.Context16Matches.Count}, "
                + $"bağlam 2: {read.Context2Matches.Count}) — hangisinin bu işlemin eşyası olduğu ayırt edilemez.");

        if (read.Context16Matches.Count == 1)
        {
            var overdueAt = payoutEligibleAt + TimeSpan.FromHours(protectionOverdueHours);
            if (nowUtc > overdueAt)
                return new(SettlementTraceStepKind.ProtectionOverdue, null,
                    $"Eşya pencere başlangıcından {protectionOverdueHours} saat sonra hâlâ alıcının "
                    + "korumalı bağlamında (16) — koruma beklenenden uzun sürdü.");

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
}

public enum SettlementTraceStepKind
{
    Verified,
    WaitProtected,

    /// <summary>Back in context 16 after a context-2 sighting — stamp reset, warning.</summary>
    WaitProtectedAgain,
    WaitFirstUnprotected,
    WaitSecondSighting,
    ProtectionOverdue,
    TwinTrace,
    LeftAfterUnprotected,
    NotWithBuyer,
    Unreadable,
}

/// <param name="UnprotectedFirstSeenAt">The value <c>Transaction.SettlementUnprotectedFirstSeenAt</c> must hold after this step.</param>
public sealed record SettlementTraceStep(
    SettlementTraceStepKind Kind,
    DateTime? UnprotectedFirstSeenAt,
    string Detail);
