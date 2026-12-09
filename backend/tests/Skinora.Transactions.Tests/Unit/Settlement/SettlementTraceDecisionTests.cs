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
        int secondSighting = SecondSighting, int overdue = Overdue) =>
        SettlementTraceDecision.Decide(Eligible, firstSeen, read, now, secondSighting, overdue);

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
        var step = Decide(In16(), Eligible.AddHours(Overdue));
        Assert.Equal(SettlementTraceStepKind.WaitProtected, step.Kind);
    }

    [Fact]
    public void Context16_PastTheOverdueThreshold_IsProtectionOverdue()
    {
        var step = Decide(In16(), Eligible.AddHours(Overdue).AddSeconds(1));

        Assert.Equal(SettlementTraceStepKind.ProtectionOverdue, step.Kind);
        Assert.Null(step.UnprotectedFirstSeenAt);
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
}
