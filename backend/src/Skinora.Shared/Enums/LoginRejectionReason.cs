namespace Skinora.Shared.Enums;

/// <summary>
/// Why a Steam sign-in was refused (T172s, 06 §2.28). One value per refusing
/// outcome of the login pipeline (07 §4.3).
/// </summary>
public enum LoginRejectionReason
{
    AUTH_FAILED,
    GEO_BLOCKED,
    SANCTIONS_MATCH,
    AGE_BLOCKED,
    ACCOUNT_BANNED
}
