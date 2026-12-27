using Skinora.Shared.Enums;

namespace Skinora.Platform.Domain.Entities;

/// <summary>
/// One step of a <see cref="Visit"/> — 06 §3.29 (T172s). Everything textual
/// here is either from a fixed list or a code-shaped token: free text typed by
/// the visitor, addresses, links and query strings are never stored.
/// </summary>
public class VisitEvent
{
    public long Id { get; set; }
    public Guid VisitId { get; set; }
    public VisitEventKind Kind { get; set; }

    /// <summary>Page template, e.g. <c>/transactions/[id]</c> — never the real path.</summary>
    public string RouteKey { get; set; } = string.Empty;

    /// <summary>As reported by the browser; not checked for existence.</summary>
    public Guid? TransactionId { get; set; }

    /// <summary>Only for <see cref="VisitEventKind.ACTION"/>: a key of the action catalogue.</summary>
    public string? ActionKey { get; set; }

    /// <summary>Code-shaped token (<c>^[A-Z0-9_]{1,100}$</c>), e.g. an error code.</summary>
    public string? Detail { get; set; }

    /// <summary>Server clock minus the age the browser reported (at most 60 s).</summary>
    public DateTime OccurredAt { get; set; }

    public Visit Visit { get; set; } = null!;
}
