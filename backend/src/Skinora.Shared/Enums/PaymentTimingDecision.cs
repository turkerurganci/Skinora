namespace Skinora.Shared.Enums;

/// <summary>
/// T181 (⚠ PARA) — an admin's decision on a marketplace payment whose block time
/// is not known (<c>BlockchainTransaction.PaymentTimingDecision</c>, 06 §2.34,
/// 05 §12.7). Written once. Nothing writes or reads it yet (T200).
/// </summary>
public enum PaymentTimingDecision
{
    /// <summary>The payment counts as sent within the payment window.</summary>
    IN_TIME,

    /// <summary>The payment goes back like a late one.</summary>
    REFUND,
}
