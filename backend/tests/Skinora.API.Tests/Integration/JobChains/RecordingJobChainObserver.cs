using System.Collections.Concurrent;
using Skinora.API.BackgroundJobs.Chains;

namespace Skinora.API.Tests.Integration.JobChains;

/// <summary>What the keeper reported, without the process-wide Prometheus series.</summary>
public sealed class RecordingJobChainObserver : IJobChainObserver
{
    private int _overdue;
    private int _failed;
    private int _recurringQueued;
    private int _recurringReopened;

    public ConcurrentQueue<string> Revived { get; } = new();

    /// <summary>Recurring jobs the keeper queued because Hangfire had not.</summary>
    public int RecurringQueued => _recurringQueued;

    public ConcurrentQueue<string> RecurringClosed { get; } = new();

    public int RecurringReopened => _recurringReopened;

    public bool RecurringStalled { get; private set; }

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

    public void RecurringScheduler(bool stalled) => RecurringStalled = stalled;

    public void RecurringJobs(RecurringJobRescueResult result)
    {
        Interlocked.Add(ref _recurringQueued, result.Queued);
        Interlocked.Add(ref _recurringReopened, result.Reopened);
        foreach (var job in result.Closed) RecurringClosed.Enqueue(job);
    }

    public void OutboxOldestPending(DateTime? writtenAt)
    {
    }
}
