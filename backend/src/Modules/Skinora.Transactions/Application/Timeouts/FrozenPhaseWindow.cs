using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Timeouts;

/// <summary>
/// T230 (⚠ PARA) — carries a frozen transaction into its new phase (02 §3.3,
/// 05 §4.4).
/// </summary>
/// <remarks>
/// <c>TimeoutRemainingSeconds</c> is captured against the phase the transaction
/// froze in, while the release writes it into the deadline of the phase it is in
/// by then. Every step that opens a new window calls <see cref="Renew"/> after
/// writing the new deadline; otherwise the next party would inherit the seconds
/// left of somebody else's clock and could be cancelled for it.
/// </remarks>
public static class FrozenPhaseWindow
{
    /// <summary>
    /// Sets the stored remainder to the whole window of the current phase. Does
    /// nothing when the clock runs — also when the transition itself ended the
    /// freeze, because its reason does not cover the new phase.
    /// </summary>
    public static void Renew(Transaction transaction, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (transaction.TimeoutFrozenAt is null) return;

        transaction.TimeoutRemainingSeconds = TimeoutFreezeService.ComputeRemainingSeconds(
            TimeoutFreezeService.GetActiveDeadline(transaction), nowUtc);
    }
}
