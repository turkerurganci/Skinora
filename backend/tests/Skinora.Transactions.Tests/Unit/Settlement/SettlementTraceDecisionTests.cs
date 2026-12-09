using Skinora.Transactions.Application.Settlement;
using Skinora.Transactions.Application.Steam;

namespace Skinora.Transactions.Tests.Unit.Settlement;

/// <summary>
/// T172g — every branch of <see cref="SettlementTraceDecision.Decide"/>
/// (02 §4.5.1, kabul kriteri 6). The function decides when a seller is paid, so
/// each wait / verify / escalate boundary is pinned on both sides.
/// </summary>
[Trait("Category", "Unit")]
public sealed class SettlementTraceDecisionTests
{
    private static readonly DateTime Eligible = new(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);
    private const int SecondSighting = 60;
    private const int Overdue = 48;

    private static SettlementTraceStep Decide(
        PartnerTraceReadResult read, DateTime now, DateTime? firstSeen = null,
        int secondSighting = SecondSighting) =>
        SettlementTraceDecision.Decide(firstSeen, read, now, secondSighting);

    private static SettlementTraceStep Cap(SettlementTraceStep step, DateTime now, int overdue = Overdue) =>
        SettlementTraceDecision.CapOverdue(step, Eligible, now, overdue);

    private static PartnerTraceReadResult In16(int n = 1) =>
        PartnerTraceReadResult.Read([.. Enumerable.Range(0, n).Select(i => $"16{i}")], []);

    private static PartnerTraceReadResult In2(int n = 1) =>
        PartnerTraceReadResult.Read([], [.. Enumerable.Range(0, n).Select(i => $"2{i}")]);

    private static readonly PartnerTraceReadResult Nowhere = PartnerTraceReadResult.Read([], []);

    // ================= Context 16: still protected =================

    [Fact]
    public void Context16_Waits()
    {
        var step = Decide(In16(), Eligible.AddHours(1));

        Assert.Equal(SettlementTraceStepKind.WaitProtected, step.Kind);
        Assert.Null(step.UnprotectedFirstSeenAt);
    }

    [Fact]
    public void Context16_AtTheWindowStart_DoesNotPay()
    {
        // Day boundary: PayoutEligibleAt = delivery + 7 days, but Steam rounds
        // the end of protection to its day boundary (r). Still in 16 → no money.
        var step = Decide(In16(), Eligible);

        Assert.Equal(SettlementTraceStepKind.WaitProtected, step.Kind);
        Assert.NotEqual(SettlementTraceStepKind.Verified, step.Kind);
    }

    [Fact]
    public void Context16_ExactlyAtTheOverdueThreshold_StillWaits()
    {
        var now = Eligible.AddHours(Overdue);
        var step = Cap(Decide(In16(), now), now);
        Assert.Equal(SettlementTraceStepKind.WaitProtected, step.Kind);
    }

    [Fact]
    public void Context16_PastTheOverdueThreshold_IsProtectionOverdue()
    {
        var now = Eligible.AddHours(Overdue).AddSeconds(1);
        var step = Cap(Decide(In16(), now), now);

        Assert.Equal(SettlementTraceStepKind.ProtectionOverdue, step.Kind);
        Assert.Null(step.UnprotectedFirstSeenAt);
        Assert.Contains("(16)", step.Detail);
    }

    [Fact]
    public void Context16_AfterAContext2Sighting_ResetsTheSighting()
    {
        // 16 → 2 → 16 is not expected; the next context-2 sighting starts over.
        var first = Eligible.AddHours(2);
        var step = Decide(In16(), Eligible.AddHours(3), firstSeen: first);

        Assert.Equal(SettlementTraceStepKind.WaitProtectedAgain, step.Kind);
        Assert.Null(step.UnprotectedFirstSeenAt);
    }

    // ================= Context 2: two sightings =================

    [Fact]
    public void Context2_FirstSighting_StampsAndWaits()
    {
        var now = Eligible.AddHours(5);
        var step = Decide(In2(), now);

        Assert.Equal(SettlementTraceStepKind.WaitFirstUnprotected, step.Kind);
        Assert.Equal(now, step.UnprotectedFirstSeenAt);
    }

    [Fact]
    public void Context2_FirstSighting_IsNeverVerified_EvenLongAfterTheWindow()
    {
        // One read is never enough, however late it comes.
        var step = Decide(In2(), Eligible.AddDays(30));
        Assert.NotEqual(SettlementTraceStepKind.Verified, step.Kind);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(59)]
    public void Context2_SecondSighting_TooSoon_Waits(int minutesAfter)
    {
        var first = Eligible.AddHours(5);
        var step = Decide(In2(), first.AddMinutes(minutesAfter), firstSeen: first);

        Assert.Equal(SettlementTraceStepKind.WaitSecondSighting, step.Kind);
        Assert.Equal(first, step.UnprotectedFirstSeenAt);
    }

    [Fact]
    public void Context2_SecondSighting_OneSecondShortOfTheGap_Waits()
    {
        var first = Eligible.AddHours(5);
        var step = Decide(In2(), first.AddMinutes(SecondSighting).AddSeconds(-1), firstSeen: first);
        Assert.Equal(SettlementTraceStepKind.WaitSecondSighting, step.Kind);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(61)]
    [InlineData(600)]
    public void Context2_SecondSighting_AtLeastTheGapLater_IsVerified(int minutesAfter)
    {
        var first = Eligible.AddHours(5);
        var step = Decide(In2(), first.AddMinutes(minutesAfter), firstSeen: first);

        Assert.Equal(SettlementTraceStepKind.Verified, step.Kind);
        Assert.Equal(first, step.UnprotectedFirstSeenAt);
    }

    [Fact]
    public void Context2_TheGapIsTheConfiguredOne()
    {
        var first = Eligible.AddHours(5);
        Assert.Equal(SettlementTraceStepKind.WaitSecondSighting,
            Decide(In2(), first.AddMinutes(100), first, secondSighting: 120).Kind);
        Assert.Equal(SettlementTraceStepKind.Verified,
            Decide(In2(), first.AddMinutes(120), first, secondSighting: 120).Kind);
    }

    // ================= Twin trace =================

    [Theory]
    [InlineData(2, 0)]
    [InlineData(0, 2)]
    [InlineData(1, 1)]
    public void MoreThanOneMatch_IsTwinTrace_NeverVerified(int c16, int c2)
    {
        var read = PartnerTraceReadResult.Read(
            [.. Enumerable.Range(0, c16).Select(i => $"16{i}")],
            [.. Enumerable.Range(0, c2).Select(i => $"2{i}")]);
        var first = Eligible.AddHours(1);

        var step = Decide(read, first.AddHours(5), firstSeen: first);

        Assert.Equal(SettlementTraceStepKind.TwinTrace, step.Kind);
        // The stamp is carried, not reset or advanced.
        Assert.Equal(first, step.UnprotectedFirstSeenAt);
    }

    // ================= Gone =================

    [Fact]
    public void Nowhere_WithoutAContext2Sighting_IsNotWithBuyer()
    {
        var step = Decide(Nowhere, Eligible.AddHours(1));

        Assert.Equal(SettlementTraceStepKind.NotWithBuyer, step.Kind);
        Assert.Null(step.UnprotectedFirstSeenAt);
    }

    [Fact]
    public void Nowhere_AfterAContext2Sighting_IsLeftAfterUnprotected()
    {
        var first = Eligible.AddHours(1);
        var step = Decide(Nowhere, first.AddHours(2), firstSeen: first);

        Assert.Equal(SettlementTraceStepKind.LeftAfterUnprotected, step.Kind);
        Assert.Equal(first, step.UnprotectedFirstSeenAt);
    }

    // ================= Unreadable =================

    [Theory]
    [InlineData(PartnerTraceReadOutcome.Unreadable)]
    [InlineData(PartnerTraceReadOutcome.InvalidLink)]
    public void NoInformation_IsUnreadable_NeverAbsence(PartnerTraceReadOutcome outcome)
    {
        var read = outcome == PartnerTraceReadOutcome.InvalidLink
            ? PartnerTraceReadResult.InvalidLink("TRADE_LINK_INVALID")
            : PartnerTraceReadResult.Unreadable("STEAM_UNAVAILABLE");
        var first = Eligible.AddHours(1);

        var step = Decide(read, first.AddHours(2), firstSeen: first);

        Assert.Equal(SettlementTraceStepKind.Unreadable, step.Kind);
        // An unreadable round neither starts, resets nor completes the sightings.
        Assert.Equal(first, step.UnprotectedFirstSeenAt);
    }

    [Fact]
    public void UnreadableBetweenTwoSightings_DoesNotBreakThePair()
    {
        var first = Eligible.AddHours(1);
        var middle = Decide(PartnerTraceReadResult.Unreadable("X"), first.AddMinutes(30), firstSeen: first);
        var second = Decide(In2(), first.AddMinutes(60), firstSeen: middle.UnprotectedFirstSeenAt);

        Assert.Equal(SettlementTraceStepKind.Verified, second.Kind);
    }

    // ================= Whole sequences =================

    [Fact]
    public void Sequence_16_16_2_2_IsVerifiedOnlyAtTheSecondContext2Read()
    {
        var t = Eligible;
        DateTime? stamp = null;
        var kinds = new List<SettlementTraceStepKind>();
        foreach (var (read, at) in new[]
                 {
                     (In16(), t), (In16(), t.AddMinutes(15)),
                     (In2(), t.AddMinutes(30)), (In2(), t.AddMinutes(45)), (In2(), t.AddMinutes(90)),
                 })
        {
            var step = Decide(read, at, stamp);
            stamp = step.UnprotectedFirstSeenAt;
            kinds.Add(step.Kind);
        }

        Assert.Equal(
            [
                SettlementTraceStepKind.WaitProtected,
                SettlementTraceStepKind.WaitProtected,
                SettlementTraceStepKind.WaitFirstUnprotected,
                SettlementTraceStepKind.WaitSecondSighting,
                SettlementTraceStepKind.Verified,
            ],
            kinds);
    }

    [Fact]
    public void Sequence_2_16_2_RestartsTheCount()
    {
        var t = Eligible;
        var s1 = Decide(In2(), t);
        var s2 = Decide(In16(), t.AddMinutes(70), s1.UnprotectedFirstSeenAt);
        var s3 = Decide(In2(), t.AddMinutes(80), s2.UnprotectedFirstSeenAt);
        var s4 = Decide(In2(), t.AddMinutes(100), s3.UnprotectedFirstSeenAt);

        Assert.Equal(SettlementTraceStepKind.WaitProtectedAgain, s2.Kind);
        Assert.Equal(SettlementTraceStepKind.WaitFirstUnprotected, s3.Kind);
        // 80 minutes after the FIRST sighting, but only 20 after the restart.
        Assert.Equal(SettlementTraceStepKind.WaitSecondSighting, s4.Kind);
    }

    // ===== T172g validation round 1 — B-1: one item in both contexts of one read =====

    [Fact]
    public void SameAssetInBothContextsOfOneRead_IsOneMatch_InContext2()
    {
        // The read asks for 16, then 2; protection ended in between.
        var read = PartnerTraceReadResult.Read(["54796879915"], ["54796879915"]);

        Assert.Equal(1, read.TotalMatches);
        Assert.Empty(read.Context16Matches);
        Assert.Equal(2, read.SingleMatchContext);
        Assert.Equal("54796879915", read.SingleMatchAssetId);

        var now = Eligible.AddHours(5);
        var step = Decide(read, now);
        Assert.Equal(SettlementTraceStepKind.WaitFirstUnprotected, step.Kind);
        Assert.Equal(now, step.UnprotectedFirstSeenAt);
    }

    [Fact]
    public void DifferentAssetsInTheTwoContexts_StayATwin()
    {
        var read = PartnerTraceReadResult.Read(["111"], ["222"]);

        Assert.Equal(2, read.TotalMatches);
        Assert.Equal(SettlementTraceStepKind.TwinTrace, Decide(read, Eligible.AddHours(1)).Kind);
    }

    // ===== T172g validation round 1 — B-1 / B-4: an anomaly escalates only on two reads in a row =====

    private static readonly PartnerTraceReadResult Twin = PartnerTraceReadResult.Read(["160"], ["20"]);
    private static readonly PartnerTraceReadResult NoInfo = PartnerTraceReadResult.Unreadable("STEAM_UNAVAILABLE");

    /// <summary>One settlement round as the service runs it: Decide, ConfirmAnomaly, CapOverdue.</summary>
    private static SettlementTraceStep Round(
        PartnerTraceReadResult read, DateTime now, ref DateTime? firstSeen, ref DateTime? anomalySeen)
    {
        var raw = Decide(read, now, firstSeen);
        var gate = SettlementTraceDecision.ConfirmAnomaly(raw, anomalySeen, now);
        var step = Cap(gate.Step, now);
        firstSeen = step.UnprotectedFirstSeenAt;
        anomalySeen = gate.AnomalySeenAt;
        return step;
    }

    public static TheoryData<string, SettlementTraceStepKind> Anomalies => new()
    {
        { "nowhere", SettlementTraceStepKind.NotWithBuyer },
        { "nowhere-after-2", SettlementTraceStepKind.LeftAfterUnprotected },
        { "twin", SettlementTraceStepKind.TwinTrace },
    };

    private static (PartnerTraceReadResult Read, DateTime? FirstSeen) AnomalyCase(string name, DateTime t) => name switch
    {
        "nowhere" => (Nowhere, null),
        "nowhere-after-2" => (Nowhere, t.AddMinutes(-30)),
        _ => (Twin, null),
    };

    [Theory]
    [MemberData(nameof(Anomalies))]
    public void FirstAnomaly_Waits_TheSecondInARow_IsTheAnomaly(string name, SettlementTraceStepKind expected)
    {
        var t = Eligible.AddHours(2);
        var (read, stamp) = AnomalyCase(name, t);
        var firstSeen = stamp;
        DateTime? anomalySeen = null;

        var first = Round(read, t, ref firstSeen, ref anomalySeen);
        Assert.Equal(SettlementTraceStepKind.AnomalyUnconfirmed, first.Kind);
        Assert.Equal(t, anomalySeen);
        // The deferred round keeps the raw stamp, so the confirming round
        // classifies the departure exactly as a single round used to.
        Assert.Equal(stamp, firstSeen);

        var second = Round(read, t.AddMinutes(15), ref firstSeen, ref anomalySeen);
        Assert.Equal(expected, second.Kind);
        Assert.Equal(t, anomalySeen);
    }

    public static TheoryData<string> AnomalyNames => ["nowhere", "nowhere-after-2", "twin"];

    [Theory]
    [MemberData(nameof(AnomalyNames))]
    public void ACleanReadBetween_StartsTheCountOver(string name)
    {
        var t = Eligible.AddHours(2);
        var (read, stamp) = AnomalyCase(name, t);
        var firstSeen = stamp;
        DateTime? anomalySeen = null;

        Round(read, t, ref firstSeen, ref anomalySeen);
        Round(In16(), t.AddMinutes(15), ref firstSeen, ref anomalySeen);
        Assert.Null(anomalySeen);
        firstSeen = stamp;
        var third = Round(read, t.AddMinutes(30), ref firstSeen, ref anomalySeen);

        Assert.Equal(SettlementTraceStepKind.AnomalyUnconfirmed, third.Kind);
    }

    [Fact]
    public void AnUnreadableRoundBetween_IsNoRead_TheCountStands()
    {
        var t = Eligible.AddHours(2);
        DateTime? firstSeen = null;
        DateTime? anomalySeen = null;

        Round(Nowhere, t, ref firstSeen, ref anomalySeen);
        var middle = Round(NoInfo, t.AddMinutes(15), ref firstSeen, ref anomalySeen);
        var third = Round(Nowhere, t.AddMinutes(30), ref firstSeen, ref anomalySeen);

        Assert.Equal(SettlementTraceStepKind.Unreadable, middle.Kind);
        Assert.Equal(SettlementTraceStepKind.NotWithBuyer, third.Kind);
    }

    [Fact]
    public void AnAnomalyBetweenTwoContext2Sightings_RestartsTheCount_PaymentIsNotBroughtForward()
    {
        // 2 (first sighting) → gone once → 2 at +60: a single round would have
        // been Verified, and without the restart the anomaly would sit between
        // the two sightings. The pair must come AFTER the anomaly.
        var t = Eligible.AddHours(2);
        DateTime? firstSeen = null;
        DateTime? anomalySeen = null;

        Assert.Equal(SettlementTraceStepKind.WaitFirstUnprotected, Round(In2(), t, ref firstSeen, ref anomalySeen).Kind);
        Assert.Equal(SettlementTraceStepKind.AnomalyUnconfirmed,
            Round(Nowhere, t.AddMinutes(15), ref firstSeen, ref anomalySeen).Kind);
        var restart = Round(In2(), t.AddMinutes(60), ref firstSeen, ref anomalySeen);
        Assert.Equal(SettlementTraceStepKind.WaitFirstUnprotected, restart.Kind);
        Assert.Equal(t.AddMinutes(60), firstSeen);
        Assert.Null(anomalySeen);
        Assert.Equal(SettlementTraceStepKind.WaitSecondSighting,
            Round(In2(), t.AddMinutes(105), ref firstSeen, ref anomalySeen).Kind);
        Assert.Equal(SettlementTraceStepKind.Verified,
            Round(In2(), t.AddMinutes(120), ref firstSeen, ref anomalySeen).Kind);
    }

    // ===== T172g validation round 2 — S1: a ceiling on every wait =====

    public static TheoryData<SettlementTraceStepKind> WaitingKinds =>
    [
        SettlementTraceStepKind.WaitProtected,
        SettlementTraceStepKind.WaitProtectedAgain,
        SettlementTraceStepKind.WaitFirstUnprotected,
        SettlementTraceStepKind.WaitSecondSighting,
        SettlementTraceStepKind.AnomalyUnconfirmed,
    ];

    public static TheoryData<SettlementTraceStepKind> NonWaitingKinds =>
    [
        SettlementTraceStepKind.Verified,
        SettlementTraceStepKind.ProtectionOverdue,
        SettlementTraceStepKind.TwinTrace,
        SettlementTraceStepKind.LeftAfterUnprotected,
        SettlementTraceStepKind.NotWithBuyer,
        SettlementTraceStepKind.Unreadable,
    ];

    [Theory]
    [MemberData(nameof(WaitingKinds))]
    public void Cap_AnyWait_PastTheThreshold_IsProtectionOverdue_TheStampIsCarried(SettlementTraceStepKind kind)
    {
        var stamp = Eligible.AddHours(40);
        var waiting = new SettlementTraceStep(kind, stamp, "son okuma ayrıntısı");

        var atThreshold = Cap(waiting, Eligible.AddHours(Overdue));
        var past = Cap(waiting, Eligible.AddHours(Overdue).AddSeconds(1));

        Assert.Same(waiting, atThreshold);
        Assert.Equal(SettlementTraceStepKind.ProtectionOverdue, past.Kind);
        Assert.Equal(stamp, past.UnprotectedFirstSeenAt);
        Assert.Contains("son okuma ayrıntısı", past.Detail);
    }

    [Theory]
    [MemberData(nameof(NonWaitingKinds))]
    public void Cap_NeverTouchesAStepThatDoesNotWait(SettlementTraceStepKind kind)
    {
        // A verified step stays verified, an escalation keeps its own reason,
        // and an unreadable round keeps its own threshold.
        var step = new SettlementTraceStep(kind, Eligible.AddHours(1), "x");
        Assert.Same(step, Cap(step, Eligible.AddDays(30)));
    }

    [Fact]
    public void Cap_TheThresholdIsTheConfiguredOne()
    {
        var waiting = new SettlementTraceStep(SettlementTraceStepKind.WaitProtected, null, "x");
        Assert.Equal(SettlementTraceStepKind.WaitProtected, Cap(waiting, Eligible.AddHours(72), overdue: 72).Kind);
        Assert.Equal(SettlementTraceStepKind.ProtectionOverdue,
            Cap(waiting, Eligible.AddHours(72).AddSeconds(1), overdue: 72).Kind);
    }

    [Fact]
    public void AlternatingAnomalyAndCleanReads_AreCappedAfter48Hours_NeverPaid()
    {
        // The S1 shape: 2, 2, twin, 2, 2, twin … every 15 minutes. The
        // two-sighting count never reaches 60 minutes and the anomaly is never
        // seen twice in a row — before the ceiling this waited forever.
        PartnerTraceReadResult[] cycle = [In2(), In2(), Twin];
        DateTime? firstSeen = null, anomalySeen = null;
        DateTime? cappedAt = null;
        for (var i = 0; Eligible.AddMinutes(15 * i) <= Eligible.AddHours(Overdue + 2); i++)
        {
            var now = Eligible.AddMinutes(15 * i);
            var step = Round(cycle[i % cycle.Length], now, ref firstSeen, ref anomalySeen);

            Assert.NotEqual(SettlementTraceStepKind.Verified, step.Kind);
            Assert.False(SettlementTraceDecision.IsAnomaly(step.Kind), $"{step.Kind} at {now:O}");
            if (step.Kind == SettlementTraceStepKind.ProtectionOverdue)
                cappedAt ??= now;
            else
                Assert.True(SettlementTraceDecision.IsWaiting(step.Kind), $"{step.Kind} at {now:O}");
        }

        Assert.Equal(Eligible.AddHours(Overdue).AddMinutes(15), cappedAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(24)]
    public void NormalPath_ProtectionEnds_TwoSightings_IsVerifiedBeforeTheCeiling(int marginHours)
    {
        // Steam's day-boundary margin r: context 16 until Eligible + r, then 2.
        DateTime? firstSeen = null, anomalySeen = null;
        var kinds = new List<SettlementTraceStepKind>();
        for (var i = 0; ; i++)
        {
            var now = Eligible.AddMinutes(15 * i);
            var read = now < Eligible.AddHours(marginHours) ? In16() : In2();
            var step = Round(read, now, ref firstSeen, ref anomalySeen);
            kinds.Add(step.Kind);
            if (step.Kind != SettlementTraceStepKind.Verified) continue;

            Assert.Equal(Eligible.AddHours(marginHours).AddMinutes(60), now);
            break;
        }

        Assert.DoesNotContain(SettlementTraceStepKind.ProtectionOverdue, kinds);
    }

    [Fact]
    public void Exhaustive_TheGateOnlyDelaysEscalation_AndNeverPaysEarlier()
    {
        // Every sequence of 7 reads, 15 minutes apart, from
        // {16, 2, nowhere, twin, unreadable} (5^7 = 78 125 sequences).
        //  (1) Verified only after two context-2 sightings ≥ 60 min apart with
        //      nothing but context-2 / unreadable reads between them;
        //  (2) an anomaly kind comes out only when the previous READABLE round
        //      was an anomaly too;
        //  (3) the gated run is never Verified at a round where the ungated
        //      rule was not.
        PartnerTraceReadResult[] reads = [In16(), In2(), Nowhere, Twin, NoInfo];
        const int length = 7;
        var t0 = Eligible.AddHours(2);
        var sequence = new int[length];
        var total = (int)Math.Pow(reads.Length, length);
        for (var n = 0; n < total; n++)
        {
            for (int i = 0, x = n; i < length; i++, x /= reads.Length) sequence[i] = x % reads.Length;

            DateTime? firstSeen = null, anomalySeen = null, rawFirstSeen = null;
            bool? previousReadableWasAnomaly = null;
            for (var i = 0; i < length; i++)
            {
                var now = t0.AddMinutes(15 * i);
                var raw = Decide(reads[sequence[i]], now, rawFirstSeen);
                rawFirstSeen = raw.UnprotectedFirstSeenAt;
                var step = Round(reads[sequence[i]], now, ref firstSeen, ref anomalySeen);

                if (step.Kind == SettlementTraceStepKind.Verified)
                {
                    Assert.Equal(SettlementTraceStepKind.Verified, raw.Kind);
                    var j = i;
                    while (j > 0 && sequence[j - 1] is 1 or 4) j--;
                    while (sequence[j] != 1) j++;
                    Assert.True(i - j >= 4, $"sequence {string.Join(",", sequence)}: verified at {i} after {j}");
                }

                var isAnomalyKind = SettlementTraceDecision.IsAnomaly(step.Kind);
                if (isAnomalyKind)
                    Assert.True(previousReadableWasAnomaly == true, $"sequence {string.Join(",", sequence)} at {i}");

                if (sequence[i] != 4)
                    previousReadableWasAnomaly = isAnomalyKind
                        || step.Kind == SettlementTraceStepKind.AnomalyUnconfirmed;
            }
        }
    }
}
