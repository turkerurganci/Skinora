using Skinora.Platform.Application.Visits;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;

namespace Skinora.Platform.Tests.Unit.Visits;

/// <summary>T172s EK 2 — when a visit goes on, when it is over, and how long it was on screen.</summary>
[Trait("Category", "Unit")]
public class VisitLifecycleTests
{
    private static readonly DateTime Start = new(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);

    private static Visit NewVisit() => new()
    {
        Id = Guid.NewGuid(),
        ClientVisitId = Guid.NewGuid(),
        StartedAt = Start,
        LastSeenAt = Start,
    };

    private static DateTime At(double minutes) => Start.AddMinutes(minutes);

    private static VisitState StateAt(Visit v, DateTime now) =>
        VisitLifecycle.Evaluate(v.IsForeground, v.LastSeenAt, v.EndedAt, v.EndReason, now);

    [Fact]
    public void Foreground_IsActive_UntilSignsStopForTwoMinutes_ThenLostAtTheLastSign()
    {
        var visit = NewVisit();
        VisitLifecycle.ApplySign(visit, null, At(5), null);

        Assert.Equal(VisitPresence.ACTIVE, StateAt(visit, At(7)).Presence);
        Assert.Equal(new VisitState(VisitPresence.ENDED, At(5), VisitEndReason.LOST), StateAt(visit, At(7.1)));
    }

    [Fact]
    public void Background_StaysOpenForThirtyMinutes_ThenIdle()
    {
        var visit = NewVisit();
        VisitLifecycle.ApplySign(visit, VisitEventKind.HIDDEN, At(5), null);

        Assert.Equal(VisitPresence.BACKGROUND, StateAt(visit, At(35)).Presence);
        Assert.Equal(new VisitState(VisitPresence.ENDED, At(5), VisitEndReason.IDLE), StateAt(visit, At(35.1)));
    }

    [Theory]
    [InlineData(null, VisitEndReason.CLOSED)]
    [InlineData("CLOSED", VisitEndReason.CLOSED)]
    [InlineData("STEAM", VisitEndReason.CLOSED)]
    [InlineData("LOGGED_OUT", VisitEndReason.LOGGED_OUT)]
    [InlineData("IDLE", VisitEndReason.IDLE)]
    [InlineData("ADMIN", VisitEndReason.ADMIN)]
    [InlineData("LOST", VisitEndReason.CLOSED)] // only the server can say "lost"
    public void Left_EndsWithTheReportedReason(string? detail, VisitEndReason expected)
    {
        var visit = NewVisit();
        VisitLifecycle.ApplySign(visit, VisitEventKind.LEFT, At(3), detail);

        Assert.Equal(new VisitState(VisitPresence.ENDED, At(3), expected), StateAt(visit, At(3)));
    }

    [Theory]
    [InlineData(VisitEventKind.PAGE_VIEW)] // reload, or back from Steam
    [InlineData(VisitEventKind.VISIBLE)]   // back/forward cache
    [InlineData(null)]                     // the other tab is still there
    public void MovementAfterLeft_TakesTheEndBack(VisitEventKind? kind)
    {
        var visit = NewVisit();
        VisitLifecycle.ApplySign(visit, VisitEventKind.LEFT, At(3), "CLOSED");
        Assert.True(VisitLifecycle.CanContinue(visit, At(13)));

        VisitLifecycle.ApplySign(visit, kind, At(13), null);

        Assert.Null(visit.EndedAt);
        Assert.Null(visit.EndReason);
        Assert.Equal(VisitPresence.ACTIVE, StateAt(visit, At(13)).Presence);
        // Ten minutes at Steam are not ten minutes on our screen.
        Assert.Equal(45, visit.ActiveSeconds);
    }

    [Fact]
    public void IdleNoticeOfAForgottenTab_DoesNotRewriteTheEnd()
    {
        var visit = NewVisit();
        VisitLifecycle.ApplySign(visit, VisitEventKind.LEFT, At(3), "ADMIN");
        VisitLifecycle.ApplySign(visit, VisitEventKind.LEFT, At(32), "IDLE");

        Assert.Equal(new VisitState(VisitPresence.ENDED, At(3), VisitEndReason.ADMIN), StateAt(visit, At(32)));
        Assert.Equal(At(3), visit.LastSeenAt);

        // Any other ending is news: the visitor came back in between and left again.
        VisitLifecycle.ApplySign(visit, VisitEventKind.LEFT, At(33), "CLOSED");
        Assert.Equal(new VisitState(VisitPresence.ENDED, At(33), VisitEndReason.CLOSED), StateAt(visit, At(33)));
    }

    [Fact]
    public void NothingContinues_AfterSignOut_OrAfterMoreThanThirtySilentMinutes()
    {
        var signedOut = NewVisit();
        VisitLifecycle.ApplySign(signedOut, VisitEventKind.LEFT, At(3), "LOGGED_OUT");
        Assert.False(VisitLifecycle.CanContinue(signedOut, At(3.1)));

        var background = NewVisit();
        VisitLifecycle.ApplySign(background, VisitEventKind.HIDDEN, At(1), null);
        Assert.True(VisitLifecycle.CanContinue(background, At(31)));
        Assert.False(VisitLifecycle.CanContinue(background, At(32)));
    }

    [Fact]
    public void WaitingFortyMinutesInTheForeground_IsOneActiveVisit()
    {
        var visit = NewVisit();
        for (var second = 30; second <= 40 * 60; second += 30)
        {
            var at = Start.AddSeconds(second);
            Assert.True(VisitLifecycle.CanContinue(visit, at));
            VisitLifecycle.ApplySign(visit, null, at, null);
        }

        Assert.Equal(VisitPresence.ACTIVE, StateAt(visit, At(40)).Presence);
        Assert.Equal(40 * 60, visit.ActiveSeconds);
    }

    [Fact]
    public void ActiveSeconds_DoNotGrowInTheBackground()
    {
        var visit = NewVisit();
        VisitLifecycle.ApplySign(visit, VisitEventKind.HIDDEN, Start.AddSeconds(20), null);
        // An error in the hidden tab is a sign of life but not a return.
        VisitLifecycle.ApplySign(visit, VisitEventKind.ERROR, Start.AddSeconds(40), "TIMEOUT");
        VisitLifecycle.ApplySign(visit, VisitEventKind.VISIBLE, Start.AddSeconds(60), null);
        Assert.Equal(20, visit.ActiveSeconds);

        VisitLifecycle.ApplySign(visit, null, Start.AddSeconds(70), null);
        Assert.Equal(30, visit.ActiveSeconds);
    }

    [Fact]
    public void ActiveSeconds_AddAtMost45PerGap_AndDoNotLoseFractions()
    {
        var gap = NewVisit();
        VisitLifecycle.ApplySign(gap, null, Start.AddSeconds(110), null);
        Assert.Equal(45, gap.ActiveSeconds);

        var many = NewVisit();
        for (var i = 1; i <= 10; i++) VisitLifecycle.ApplySign(many, null, Start.AddSeconds(i * 1.9), null);
        Assert.Equal(19, many.ActiveSeconds);
    }

    [Fact]
    public void LateSign_DoesNotMoveTheClockOrReopenTheVisit()
    {
        var visit = NewVisit();
        VisitLifecycle.ApplySign(visit, VisitEventKind.LEFT, At(5), "CLOSED");
        VisitLifecycle.ApplySign(visit, VisitEventKind.PAGE_VIEW, At(4), null);

        Assert.Equal(At(5), visit.LastSeenAt);
        Assert.Equal(VisitEndReason.CLOSED, visit.EndReason);
    }
}
