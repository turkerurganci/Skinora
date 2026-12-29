using System.Collections.Concurrent;
using Skinora.API.BackgroundJobs.Chains;

namespace Skinora.API.Tests.Integration.JobChains;

/// <summary>What the keeper reported, without the process-wide Prometheus series.</summary>
public sealed class RecordingJobChainObserver : IJobChainObserver
{
    private int _overdue;
    private int _failed;

    public ConcurrentQueue<string> Revived { get; } = new();

    public int Overdue => _overdue;

    public int Failed => _failed;

    public void ChainLastRun(string chain, DateTime at)
    {
    }

    public void ChainRevived(string chain) => Revived.Enqueue(chain);

    public void DelayedJobs(DelayedJobRescueResult result)
    {
        Interlocked.Add(ref _overdue, result.Overdue);
        Interlocked.Add(ref _failed, result.Failed);
    }

    public void RecurringScheduler(bool stalled)
    {
    }

    public void OutboxOldestPending(DateTime? writtenAt)
    {
    }
}
