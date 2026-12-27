using Skinora.Shared.Enums;

namespace Skinora.Users.Domain.Entities;

/// <summary>
/// One refused Steam sign-in — 06 §3.27 (T172s). The counterpart of
/// <see cref="UserLoginLog"/>, which only ever records successes.
/// </summary>
/// <remarks>
/// <see cref="UserId"/> is a loose reference (no FK), like
/// <c>AuditLog.EntityId</c>: most refusals have no account behind them, and the
/// column is cleared together with <see cref="SteamId"/> when the account is
/// deleted (06 §6.2).
/// </remarks>
public class LoginRejection
{
    public long Id { get; set; }
    public LoginRejectionReason Reason { get; set; }

    /// <summary>
    /// The Steam id Steam itself vouched for. NULL for
    /// <see cref="LoginRejectionReason.AUTH_FAILED"/>: there the claimed id is
    /// only what the caller typed.
    /// </summary>
    public string? SteamId { get; set; }

    public Guid? UserId { get; set; }

    /// <summary>Machine-readable context: failure code, country, list or account age.</summary>
    public string? Detail { get; set; }

    public string IpAddress { get; set; } = string.Empty;

    /// <summary>ISO-3166-1 alpha-2, NULL when it could not be resolved.</summary>
    public string? CountryCode { get; set; }

    public string? UserAgent { get; set; }

    public DateTime CreatedAt { get; set; }
}
