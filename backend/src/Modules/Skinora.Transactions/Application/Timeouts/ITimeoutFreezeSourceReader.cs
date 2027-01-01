using Skinora.Shared.Enums;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Timeouts;

/// <summary>
/// T230 (⚠ PARA) — answers which running outage or open maintenance keeps a
/// transaction's clock stopped. Implemented by the API host's health
/// monitoring, the one place that knows the sources (05 §4.4).
/// </summary>
public interface ITimeoutFreezeSourceReader
{
    /// <summary>
    /// The freeze reason of a live source covering the transaction's state and
    /// network, or <c>null</c> when its clock may run.
    /// </summary>
    Task<TimeoutFreezeReason?> FindLiveReasonAsync(Transaction transaction, CancellationToken cancellationToken);
}
