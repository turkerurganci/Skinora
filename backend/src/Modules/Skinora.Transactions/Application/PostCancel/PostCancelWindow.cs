using Skinora.Shared.Enums;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.PostCancel;

/// <summary>
/// The 30-day post-cancel window of a deposit address, read back from its row
/// (05 §3.3, 08 §3.4). One definition for the two callers that register a
/// cancelled address again: the startup replay
/// (<see cref="PostCancelMonitorRecoveryHook"/>) and the per-minute re-arm
/// (<see cref="EnsurePostCancelMonitorJob"/>).
/// </summary>
internal static class PostCancelWindow
{
    /// <summary>The whole window, counted from the cancel.</summary>
    public static readonly TimeSpan Length = TimeSpan.FromDays(30);

    public static readonly MonitoringStatus[] States =
    [
        MonitoringStatus.POST_CANCEL_24H,
        MonitoringStatus.POST_CANCEL_7D,
        MonitoringStatus.POST_CANCEL_30D,
    ];

    /// <summary>
    /// When the transaction was cancelled: the row stores the end of the current
    /// state, and every state ends a fixed time after the cancel. Null when the
    /// row has no end.
    /// </summary>
    public static DateTime? CancelledAt(PaymentAddress address) =>
        address.MonitoringExpiresAt - EndOf(address.MonitoringStatus);

    /// <summary>
    /// When the 30 days are over. Not <c>MonitoringExpiresAt</c>: that is the end
    /// of the current state, and a service that was down when it passed never
    /// reported the next one, so an address on its third day can carry it.
    /// </summary>
    public static DateTime? EndsAt(PaymentAddress address) => CancelledAt(address) + Length;

    /// <summary>
    /// The registration as the row has it. The service takes the state verbatim,
    /// so its windows stay anchored to <c>CancelledAt</c>, however late this runs.
    /// </summary>
    public static PostCancelMonitorStartRequest StartRequest(
        PaymentAddress address, DateTime cancelledAt, string expectedContract) =>
        new(
            Address: address.Address,
            PaymentAddressId: address.Id,
            TransactionId: address.TransactionId,
            ExpectedContract: expectedContract,
            ExpectedSymbol: address.ExpectedToken.ToString(),
            CancelledAt: cancelledAt,
            InitialState: address.MonitoringStatus.ToString(),
            InitialStateExpiresAt: address.MonitoringExpiresAt,
            // T158 (h) — the persisted start block (Ethereum).
            WatchFromBlock: address.MonitorFromBlock);

    private static TimeSpan EndOf(MonitoringStatus status) => status switch
    {
        MonitoringStatus.POST_CANCEL_7D => TimeSpan.FromDays(7),
        MonitoringStatus.POST_CANCEL_30D => Length,
        _ => TimeSpan.FromHours(24),
    };
}
