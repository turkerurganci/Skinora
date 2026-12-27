using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;

namespace Skinora.Platform.Application.Visits;

/// <summary>Where a visit stands right now.</summary>
public enum VisitPresence
{
    ACTIVE,
    BACKGROUND,
    ENDED,
}

/// <summary>Result of <see cref="VisitLifecycle.Evaluate"/>.</summary>
public sealed record VisitState(VisitPresence Presence, DateTime? EndedAt, VisitEndReason? EndReason);

/// <summary>
/// The single place that knows how a visit lives and ends (T172s, 06 §3.28).
/// Readers call <see cref="Evaluate"/>; the nightly job writes the same answer
/// down; the recorder feeds signs through <see cref="ApplySign"/>.
/// </summary>
public static class VisitLifecycle
{
    /// <summary>Foreground visits send a heartbeat every 30 s; four missed ones mean the visit is gone.</summary>
    public static readonly TimeSpan LostAfter = TimeSpan.FromMinutes(2);

    /// <summary>A tab left in the background this long is an abandoned visit.</summary>
    public static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Most that two consecutive signs may add to <see cref="Visit.ActiveSeconds"/>:
    /// one heartbeat interval and a half, so a gap never turns into invented time.
    /// </summary>
    public const int MaxActiveGapSeconds = 45;

    public static VisitState Evaluate(
        bool isForeground, DateTime lastSeenAt, DateTime? endedAt, VisitEndReason? endReason, DateTime now)
    {
        if (endedAt is not null)
            return new VisitState(VisitPresence.ENDED, endedAt, endReason);

        var silence = now - lastSeenAt;
        if (isForeground)
        {
            return silence > LostAfter
                ? new VisitState(VisitPresence.ENDED, lastSeenAt, VisitEndReason.LOST)
                : new VisitState(VisitPresence.ACTIVE, null, null);
        }

        return silence > IdleAfter
            ? new VisitState(VisitPresence.ENDED, lastSeenAt, VisitEndReason.IDLE)
            : new VisitState(VisitPresence.BACKGROUND, null, null);
    }

    /// <summary>
    /// Whether a sign at <paramref name="at"/> can still belong to the visit.
    /// The browser normally renews the id itself; this catches one that did
    /// not: nothing continues after a sign-out or a silence longer than
    /// <see cref="IdleAfter"/>. (A shorter absence is the browser's call — only
    /// it knows whether the visitor went to Steam to sign in.)
    /// </summary>
    public static bool CanContinue(Visit visit, DateTime at)
    {
        if (visit.EndReason == VisitEndReason.LOGGED_OUT && visit.EndedAt is { } end && at > end)
            return false;
        return at - visit.LastSeenAt <= IdleAfter;
    }

    /// <summary>
    /// Advances the visit's clocks by one sign. <paramref name="kind"/> is null
    /// for a heartbeat.
    /// </summary>
    public static void ApplySign(Visit visit, VisitEventKind? kind, DateTime at, string? detail)
    {
        // A forgotten background tab gives up half an hour later. A visit that
        // has already ended keeps the reason and the time it ended with.
        if (kind is VisitEventKind.LEFT && visit.EndedAt is not null && EndReasonOf(detail) is VisitEndReason.IDLE)
            return;

        // Batches of two tabs can arrive out of order. An older sign is still a
        // step of the visit, but it says nothing about the present.
        var isLate = at < visit.LastSeenAt;
        if (!isLate)
        {
            if (visit.IsForeground && visit.EndedAt is null)
            {
                // Whole seconds counted from the visit's start, so the
                // fractions of many short gaps add up instead of being cut off.
                var gap = SecondsIntoVisit(visit, at) - SecondsIntoVisit(visit, visit.LastSeenAt);
                visit.ActiveSeconds += (int)Math.Min(gap, MaxActiveGapSeconds);
            }
            visit.LastSeenAt = at;
        }

        switch (kind)
        {
            case VisitEventKind.LEFT when !isLate:
                visit.IsForeground = false;
                visit.EndedAt = at;
                visit.EndReason = EndReasonOf(detail);
                break;

            case VisitEventKind.HIDDEN when !isLate:
                visit.IsForeground = false;
                break;

            // An error can surface in a background tab; it is not a return.
            case VisitEventKind.ERROR:
            case VisitEventKind.LEFT:
            case VisitEventKind.HIDDEN:
                break;

            default:
                if (isLate) break;
                visit.IsForeground = true;
                if (visit.EndedAt is { } ended && at > ended)
                {
                    visit.EndedAt = null;
                    visit.EndReason = null;
                }
                break;
        }
    }

    private static long SecondsIntoVisit(Visit visit, DateTime at) =>
        (at - visit.StartedAt).Ticks / TimeSpan.TicksPerSecond;

    /// <summary>
    /// The browser may name <c>LOGGED_OUT</c>, <c>IDLE</c> and <c>ADMIN</c>; anything else is a
    /// plain close. <c>LOST</c> is never accepted from it — a browser that can
    /// say so is not lost.
    /// </summary>
    private static VisitEndReason EndReasonOf(string? detail) => detail switch
    {
        nameof(VisitEndReason.LOGGED_OUT) => VisitEndReason.LOGGED_OUT,
        nameof(VisitEndReason.IDLE) => VisitEndReason.IDLE,
        nameof(VisitEndReason.ADMIN) => VisitEndReason.ADMIN,
        _ => VisitEndReason.CLOSED,
    };
}
