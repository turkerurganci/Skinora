using Microsoft.Extensions.Logging;

namespace Skinora.Transactions.Application.Timeouts;

/// <summary>
/// T232 — the last step of a transition that ended the payment window: deletes the jobs
/// <see cref="ITimeoutSchedulingService.DetachTimeoutJobsAsync"/> let go of.
/// </summary>
public static class EndedTimeoutJobs
{
    /// <summary>
    /// For a caller whose transition is committed, so a failure here is logged and not thrown.
    /// A job that stays behind does nothing: both read the status first (09 §13.3), and the
    /// warning job only ever warns about the payment.
    /// </summary>
    public static void DeleteEndedJobs(
        this ITimeoutSchedulingService timeouts, Guid transactionId, IReadOnlyList<string> jobIds, ILogger logger)
    {
        foreach (var jobId in jobIds)
        {
            try
            {
                timeouts.DeleteTimeoutJob(jobId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "The payment window of transaction {TransactionId} is over, but its job {JobId} could not be deleted; it will find that out and do nothing.",
                    transactionId, jobId);
            }
        }
    }
}
