namespace Skinora.Shared.Enums;

/// <summary>How a site visit ended (T172s, 06 §2.31).</summary>
public enum VisitEndReason
{
    /// <summary>The last tab was closed or left for another site.</summary>
    CLOSED,

    /// <summary>The visitor signed out.</summary>
    LOGGED_OUT,

    /// <summary>The tab stayed open but was in the background, or untouched, for 30 minutes.</summary>
    IDLE,

    /// <summary>The life signs stopped without a closing sign (network, battery, killed tab).</summary>
    LOST,

    /// <summary>The visitor went on to the admin panel, where browsing is not recorded.</summary>
    ADMIN
}
