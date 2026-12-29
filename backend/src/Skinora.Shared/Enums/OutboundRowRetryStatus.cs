namespace Skinora.Shared.Enums;

/// <summary>
/// State of a request to send a failed outbound row again (T179 — 06 §2.46,
/// §3.8c). Two-step: one admin asks, a different admin approves.
/// </summary>
public enum OutboundRowRetryStatus
{
    /// <summary>Waiting for a second admin. The row is untouched.</summary>
    PROPOSED,

    /// <summary>A different admin approved; the row is PENDING again.</summary>
    APPROVED,

    /// <summary>Rejected or withdrawn; the row is untouched.</summary>
    REJECTED
}
