using Skinora.Shared.Enums;

namespace Skinora.Platform.Domain.Entities;

/// <summary>
/// One site visit — from opening the site until the last tab is closed, the
/// visitor signs out, or the tab is abandoned (06 §3.28, T172s). The browser
/// decides when a new visit begins by renewing <see cref="ClientVisitId"/>;
/// the server only backs that rule up (<c>VisitLifecycle</c>).
/// </summary>
/// <remarks>
/// <see cref="UserId"/> comes only from an authenticated session, never from
/// the request body. A visit that started anonymously is bound to the account
/// that signs in during it. No IP address and no raw user agent is stored.
/// </remarks>
public class Visit
{
    public Guid Id { get; set; }

    /// <summary>
    /// The id the browser made up. Unique together with <see cref="UserId"/>, so
    /// two accounts sharing one browser id never share a visit.
    /// </summary>
    public Guid ClientVisitId { get; set; }

    /// <summary>Loose reference (no FK); cleared when the account is deleted (06 §6.2).</summary>
    public Guid? UserId { get; set; }

    /// <summary>Daily-salted HMAC of IP and user agent — counts unique visitors within one UTC day only.</summary>
    public string VisitorKey { get; set; } = string.Empty;

    public DateTime StartedAt { get; set; }
    public DateTime LastSeenAt { get; set; }

    /// <summary>Seconds the site was on screen. Never grows while in the background.</summary>
    public int ActiveSeconds { get; set; }

    /// <summary>Whether the last sign said the site was on screen.</summary>
    public bool IsForeground { get; set; } = true;

    /// <summary>
    /// End as reported by the browser, or written by the nightly job for visits
    /// whose signs stopped. NULL until then; readers apply the same rule.
    /// </summary>
    public DateTime? EndedAt { get; set; }

    public VisitEndReason? EndReason { get; set; }

    public string EntryRouteKey { get; set; } = string.Empty;

    /// <summary>Host of the external page the visitor came from; NULL for direct visits.</summary>
    public string? ReferrerHost { get; set; }

    public VisitDeviceType DeviceType { get; set; }

    /// <summary>Short label such as <c>Chrome · Windows</c>.</summary>
    public string? Device { get; set; }

    public string? CountryCode { get; set; }
    public string Locale { get; set; } = string.Empty;

    public int PageViewCount { get; set; }
    public int ActionCount { get; set; }
    public int ErrorCount { get; set; }

    public ICollection<VisitEvent> Events { get; set; } = [];
}
