using Hangfire.Common;
using Hangfire.Server;
using Hangfire.Storage;

namespace Skinora.Transactions.Application.Settlement;

/// <summary>
/// T172r — at most one run at a time, and a tick that finds a run in progress
/// ends at once instead of waiting for it.
/// </summary>
/// <remarks>
/// <para>
/// <c>[DisableConcurrentExecution(280)]</c>, which the settlement job carried
/// while it ran every five minutes, gives the same exclusivity by WAITING on the
/// lock — on a worker thread. At a ten-second tick one slow round (a Steam read
/// may take up to 30 s) would park several workers behind it, and those workers
/// are the ones that send payouts and fire timeouts. With a zero timeout that
/// attribute throws instead, which turns every skipped tick into a failed job.
/// </para>
/// <para>
/// The lock is Hangfire's distributed lock (SQL Server <c>sp_getapplock</c>), so
/// it holds across backend instances and is released by the server when the
/// holding connection dies. A skipped tick needs no retry: the next one is ten
/// seconds away and the candidate query picks up whatever is due.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SkipWhenRunningAttribute : JobFilterAttribute, IServerFilter
{
    private const string LockItemKey = "Skinora.SkipWhenRunning.Lock";

    private readonly string _resource;

    public SkipWhenRunningAttribute(string resource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        _resource = resource;
    }

    public void OnPerforming(PerformingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            context.Items[LockItemKey] =
                context.Connection.AcquireDistributedLock(_resource, TimeSpan.Zero);
        }
        catch (DistributedLockTimeoutException)
        {
            context.Canceled = true;
        }
    }

    public void OnPerformed(PerformedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Items.TryGetValue(LockItemKey, out var held) && held is IDisposable handle)
            handle.Dispose();
    }
}
