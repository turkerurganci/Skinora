namespace Skinora.Shared.Enums;

/// <summary>One step of a site visit (T172s, 06 §2.30).</summary>
/// <remarks>
/// The browser also sends <c>HEARTBEAT</c>; it only moves the visit's clocks and
/// is never stored, so it is not a value here.
/// </remarks>
public enum VisitEventKind
{
    /// <summary>A page was opened.</summary>
    PAGE_VIEW,

    /// <summary>A catalogued control was used (<c>ActionKey</c>).</summary>
    ACTION,

    /// <summary>An error was shown to the visitor (<c>Detail</c> = its code).</summary>
    ERROR,

    /// <summary>The site went to the background.</summary>
    HIDDEN,

    /// <summary>The site came back to the foreground.</summary>
    VISIBLE,

    /// <summary>The visit ended in the browser (<c>Detail</c> = CLOSED, STEAM, LOGGED_OUT, IDLE or ADMIN).</summary>
    LEFT,

    /// <summary>The visitor came back (to a visit that had ended, or to a tab left open).</summary>
    RETURNED
}
