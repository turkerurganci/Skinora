namespace Skinora.Shared.BackgroundJobs;

/// <summary>
/// T226 (⚠ PARA) — whether the time the platform was down still has to be given
/// back to the open transactions (05 §4.4). While it does, their deadlines are too
/// early: nothing may time out on them, and <c>LastHeartbeat</c>, the only record
/// of when the platform went down, must not move. Everything else goes on.
/// </summary>
/// <remarks>
/// One per process, set by <c>TimeoutSchedulerStartupHook</c> before the job server
/// starts. Lost with the process on purpose: the next start reads the same
/// <c>LastHeartbeat</c> and sets it again.
/// </remarks>
public sealed class RestartRecoveryGate
{
    private volatile bool _isPending;

    public bool IsPending
    {
        get => _isPending;
        set => _isPending = value;
    }
}
