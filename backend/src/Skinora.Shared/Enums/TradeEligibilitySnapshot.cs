namespace Skinora.Shared.Enums;

/// <summary>T182 — the last known result of a seller's trade eligibility check (06 §2.42).</summary>
public enum TradeEligibilitySnapshot
{
    /// <summary>Never checked. The CLR and column default; hides the listings.</summary>
    UNKNOWN,

    ELIGIBLE,
    NOT_ELIGIBLE,
}
