using Skinora.Marketplace.Application.Orders;
using Skinora.Platform.Application.Heartbeat;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Outbox;
using Skinora.Transactions.Application.Timeouts;

namespace Skinora.API.BackgroundJobs.Chains;

/// <summary>
/// T223 — a job that keeps itself alive by scheduling its own next run
/// (09 §13.4). One run is a <em>link</em>.
/// </summary>
/// <param name="Name">Storage key suffix and the <c>chain</c> label of the metrics.</param>
/// <param name="JobType">The type the links are created with.</param>
/// <param name="Enqueue">Puts a link in the queue directly, not through the delayed-job poll.</param>
public sealed record JobChain(string Name, Type JobType, Func<IBackgroundJobScheduler, string> Enqueue)
{
    public static readonly JobChain Outbox = new(
        "outbox-dispatcher", typeof(IOutboxDispatcher),
        s => s.Enqueue<IOutboxDispatcher>(j => j.ProcessAndRescheduleAsync()));

    public static readonly JobChain DeadlineScanner = new(
        "deadline-scanner", typeof(IDeadlineScannerJob),
        s => s.Enqueue<IDeadlineScannerJob>(j => j.ScanAndRescheduleAsync()));

    public static readonly JobChain Heartbeat = new(
        "heartbeat", typeof(IHeartbeatJob),
        s => s.Enqueue<IHeartbeatJob>(j => j.TickAsync()));

    public static readonly JobChain MarketplaceOrderDeadline = new(
        "marketplace-order-deadline", typeof(IMarketplaceOrderDeadlineJob),
        s => s.Enqueue<IMarketplaceOrderDeadlineJob>(j => j.RunAndRescheduleAsync()));

    /// <summary>Every self-rescheduling job. One that is not listed is neither kept single nor revived.</summary>
    public static readonly IReadOnlyList<JobChain> All = [Outbox, DeadlineScanner, Heartbeat, MarketplaceOrderDeadline];

    public static JobChain? Of(Type? jobType) => All.FirstOrDefault(c => c.JobType == jobType);
}
