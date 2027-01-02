namespace Skinora.Transactions.Application.Timeouts;

/// <summary>
/// Hangfire job target for the per-transaction payment timeout (09 §13.3).
/// </summary>
/// <remarks>
/// The expression captured by <see cref="ITimeoutSchedulingService.SchedulePaymentTimeoutAsync"/>
/// resolves <c>ITimeoutExecutor</c> from DI when the delay elapses and invokes
/// <see cref="ExecutePaymentTimeoutAsync"/>. The handler enforces the 09 §13.3
/// state-validation no-op pattern before firing the
/// <c>TransactionTrigger.Timeout</c> trigger, so an orphan or stale job cannot
/// cancel a transaction that has already advanced.
/// </remarks>
public interface ITimeoutExecutor
{
    Task ExecutePaymentTimeoutAsync(Guid transactionId);
}

/// <summary>
/// Sends the "time is running out" warning (02 §3.4), one method per phase: who is
/// warned and who decides the moment differ.
/// </summary>
public interface IWarningDispatcher
{
    /// <summary>
    /// Hangfire job target of the payment phase: warns the buyer. Does nothing in any
    /// other phase, so a job that outlived the payment cannot use up the delivery
    /// warning (T232). Jobs waiting in the storage name this method and its one
    /// argument; neither may change.
    /// </summary>
    Task DispatchWarningAsync(Guid transactionId);

    /// <summary>
    /// The delivery phase: warns the seller. Called only by <see cref="IDeadlineScannerJob"/>,
    /// which knows when the warning is due (05 §4.4).
    /// </summary>
    Task DispatchDeliveryWarningAsync(Guid transactionId);
}
