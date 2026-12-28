namespace Skinora.Shared.Enums;

/// <summary>
/// T181 — where a transaction comes from (<c>Transaction.Channel</c>, 06 §2.33,
/// 02 §24.1). Code that behaves differently per channel is listed in 05 §12.2;
/// nothing else reads it.
/// </summary>
/// <remarks>
/// <see cref="P2P"/> is deliberately the first value: it is the CLR default and
/// the column's default, so a row written by code that does not know the
/// channel is a P2P transaction. Do not reorder.
/// </remarks>
public enum TransactionChannel
{
    /// <summary>The seller opened the transaction for a buyer. Every row written before T181 is P2P.</summary>
    P2P,

    /// <summary>A marketplace order the seller approved (05 §12.4).</summary>
    MARKETPLACE,
}
