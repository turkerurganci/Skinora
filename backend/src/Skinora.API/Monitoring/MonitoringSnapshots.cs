using Skinora.Shared.Enums;

namespace Skinora.API.Monitoring;

/// <summary>What the health probe last saw of one component (T172s).</summary>
/// <param name="FailingSince">First failed probe of the current failing streak; null while healthy.</param>
public sealed record ComponentHealthSnapshot(
    bool LastHealthy, bool InOutage, DateTime? LastCheckedAt, DateTime? FailingSince);

/// <summary>Last reading of the database size and backup history (T172s).</summary>
public sealed record DatabaseStorageStatus(long UsedBytes, long? LimitBytes, DateTime? LastFullBackupAt);

/// <summary>Last ledger reconciliation round of one network (T172s).</summary>
/// <param name="MismatchCount">
/// Mismatches of the last round that compared each scope; null when no scope was
/// compared since the backend started.
/// </param>
public sealed record ReconciliationRunSnapshot(DateTime At, bool Succeeded, int? MismatchCount);

/// <summary>
/// Reads back what <c>IReconciliationRunObserver</c> was told, for the
/// monitoring screen (T172s). In-memory: empty after a restart until the next
/// round.
/// </summary>
public interface IReconciliationRunHistory
{
    ReconciliationRunSnapshot? LastRun(BlockchainNetwork network);
}
