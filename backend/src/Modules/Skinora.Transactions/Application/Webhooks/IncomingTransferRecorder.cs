using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Enums;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Webhooks;

/// <summary>What became of a reported incoming transfer.</summary>
internal enum IncomingRecordResult
{
    /// <summary>A new row was written.</summary>
    Inserted,

    /// <summary>The transfer already has a row (its index may just have been corrected).</summary>
    Existing,

    /// <summary>
    /// Nothing was written: the report cannot be told apart from a transfer
    /// that has a row. The service must send it again.
    /// </summary>
    Deferred,
}

/// <param name="RowId">The transfer's row; null when deferred.</param>
internal readonly record struct IncomingRecord(IncomingRecordResult Result, Guid? RowId);

/// <summary>
/// T220 (⚠ PARA, 08 §3.4) — gives every TRON transfer exactly one row although
/// its first report may carry a guessed event index. The TRON service guesses
/// index 0 when the solidity node does not know a transaction in time, and
/// forgets the guess on a restart or a cancellation; the rows here outlive it.
/// </summary>
/// <remarks>
/// <para>
/// <b>How a guess is recognised.</b> Not by a mark on the row (rows written
/// before T220 have none either): a real index comes with the full list of
/// equal transfers (same token, amount and deposit) in the transaction. A row
/// with that content at an index the list does not contain can only be a guess.
/// It is moved to the reported index when it is the same transfer. That is
/// so when there are already as many rows as transfers, or when the report is
/// the first of them that has no row and has the guessed row's sender.
/// Otherwise the report is a second transfer and gets a row of its own.
/// </para>
/// <para>
/// <b>Never dropped.</b> A guess that might be a transfer already recorded is
/// answered with <see cref="IncomingRecordResult.Deferred"/> and an alarm: the
/// service holds it until the node knows the transaction. A real index 0 that
/// finds another transfer's guess there moves the guess aside
/// (<see cref="FirstParkedIndex"/>) and takes its place.
/// </para>
/// <para>
/// <b>Concurrency.</b> Everything is decided and written under a lock on the
/// deposit's row, so two reports of one transfer cannot both insert.
/// </para>
/// </remarks>
internal sealed class IncomingTransferRecorder(
    AppDbContext db, IAdminMoneyAlarmObserver moneyAlarms, ILogger logger)
{
    /// <summary>
    /// Where a guessed row waits after the transfer whose real index is 0 took
    /// its place. No transaction has this many logs, so it cannot collide with a
    /// real index, and the next report with a real index moves the row to it.
    /// </summary>
    public const int FirstParkedIndex = 1_000_000_000;

    /// <summary>Money alarm: a report was deferred, or one transfer may have two rows.</summary>
    public const string UnresolvedAlarmKind = "incoming-transfer-index-unresolved";

    /// <summary>SQL Server error 1205.</summary>
    private const int DeadlockVictim = 1205;

    private const int MaxAttempts = 4;

    private enum Step { Insert, Keep, Move, Defer }

    private readonly record struct Decision(Step Step, Guid? RowId = null, Guid? ParkRowId = null);

    private sealed record Row(
        Guid Id, Guid? PaymentAddressId, BlockchainTransactionType Type, StablecoinType Token,
        string? ActualTokenAddress, decimal Amount, string FromAddress, int EventIndex);

    /// <summary>
    /// Whether the report says how sure its index is. Ethereum's never does (its
    /// logs carry their index), nor does a TRON service older than T220.
    /// </summary>
    public static bool Applies(BlockchainNetwork network, IncomingTransferData data) =>
        network == BlockchainNetwork.TRON
        && (data.EventIndexGuessed == true || data.TransactionTransfers is not null);

    /// <summary>Whether the transfer would get a new row now. Not binding: read without the lock.</summary>
    public async Task<bool> WouldInsertAsync(
        BlockchainTransaction entity, IncomingTransferData data, CancellationToken cancellationToken) =>
        (await DecideAsync(entity, data, cancellationToken)).Step == Step.Insert;

    /// <summary>
    /// Records <paramref name="entity"/> or finds the row it already has. The
    /// caller has added the entity, and whatever is saved with it, to the
    /// context when <paramref name="mayInsert"/>; on any other result all of
    /// that is discarded. Commits.
    /// </summary>
    public async Task<IncomingRecord> RecordAsync(
        BlockchainTransaction entity, IncomingTransferData data, bool mayInsert, string correlationId,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var dbTx = await db.Database.BeginTransactionAsync(cancellationToken);
                await db.Set<PaymentAddress>()
                    .IgnoreQueryFilters()
                    .Where(p => p.Id == entity.PaymentAddressId)
                    .ExecuteUpdateAsync(
                        u => u.SetProperty(p => p.MonitoringStatus, p => p.MonitoringStatus), cancellationToken);

                // Read again: only what is committed now counts.
                var decision = await DecideAsync(entity, data, cancellationToken);
                if (decision.Step == Step.Insert && !mayInsert) decision = new Decision(Step.Defer);

                if (decision.Step == Step.Insert)
                {
                    if (decision.ParkRowId is { } parked) await ParkAsync(parked, entity, correlationId, cancellationToken);
                    await db.SaveChangesAsync(cancellationToken);
                }
                else
                {
                    db.ChangeTracker.Clear();
                    if (decision.Step == Step.Move)
                    {
                        if (decision.ParkRowId is { } parked) await ParkAsync(parked, entity, correlationId, cancellationToken);
                        await MoveAsync(decision.RowId!.Value, entity, correlationId, cancellationToken);
                    }
                }
                await dbTx.CommitAsync(cancellationToken);

                switch (decision.Step)
                {
                    case Step.Insert:
                        return new IncomingRecord(IncomingRecordResult.Inserted, entity.Id);
                    case Step.Defer:
                        logger.LogError(
                            "Transfer HELD, nothing recorded: {TxHash} index {EventIndex} ({Amount} {Type}) cannot be told apart from a transfer that has a row. The TRON service sends it again. correlationId={CorrelationId}",
                            entity.TxHash, entity.EventIndex, entity.Amount, entity.Type, correlationId);
                        Alarm(entity);
                        return new IncomingRecord(IncomingRecordResult.Deferred, null);
                    default:
                        await ReportSurplusRowsAsync(entity, data, correlationId, cancellationToken);
                        return new IncomingRecord(IncomingRecordResult.Existing, decision.RowId);
                }
            }
            catch (Exception ex) when (IsDeadlockVictim(ex) && attempt < MaxAttempts)
            {
                logger.LogWarning(
                    ex, "Recording {TxHash} lost a deadlock; trying again. correlationId={CorrelationId}",
                    entity.TxHash, correlationId);
            }
        }
    }

    /// <summary>
    /// A report without <see cref="Applies"/>' fields on TRON (an older service)
    /// was recorded by its index alone. If an equal transfer of the same
    /// transaction has a row too, that may be the guess of this one: both stay,
    /// and a person looks at the chain before a refund is approved.
    /// </summary>
    public async Task WarnIfPossiblyTwiceAsync(
        BlockchainTransaction recorded, string correlationId, CancellationToken cancellationToken)
    {
        if (recorded.Network != BlockchainNetwork.TRON
            || recorded.Type == BlockchainTransactionType.SPAM_TOKEN_INCOMING) return;
        var rows = await RowsOfAsync(recorded, cancellationToken);
        if (!rows.Any(r => r.Id != recorded.Id && SameTransferContent(r, recorded))) return;
        logger.LogError(
            "{TxHash} has more than one row of {Amount} {Type} on deposit {PaymentAddressId}, and the TRON service did not say whether they are different transfers. Compare with the chain before approving a refund (DEPLOY_RUNBOOK §M.5). correlationId={CorrelationId}",
            recorded.TxHash, recorded.Amount, recorded.Type, recorded.PaymentAddressId, correlationId);
        Alarm(recorded);
    }

    private async Task<Decision> DecideAsync(
        BlockchainTransaction entity, IncomingTransferData data, CancellationToken cancellationToken)
    {
        var index = entity.EventIndex!.Value;
        var rows = await RowsOfAsync(entity, cancellationToken);
        var occupant = rows.SingleOrDefault(r => r.EventIndex == index);
        var equal = rows.Where(r => SameTransferContent(r, entity)).ToList();

        if (data.EventIndexGuessed == true)
        {
            if (occupant is not null && equal.Contains(occupant)) return new Decision(Step.Keep, occupant.Id);
            // Index 0 is another transfer's, or an equal transfer has a row
            // under its real index and may be this very one.
            return occupant is null && equal.Count == 0 ? new Decision(Step.Insert) : new Decision(Step.Defer);
        }

        var real = RealIndexes(entity, data);
        if (occupant is not null)
        {
            if (equal.Contains(occupant) || !CanBeAnotherTransfersGuess(occupant, entity, real))
            {
                if (!equal.Contains(occupant))
                {
                    logger.LogError(
                        "{TxHash} index {EventIndex} is recorded as another transfer (row {RowId}); the reported {Amount} {Type} is not recorded.",
                        entity.TxHash, index, occupant.Id, entity.Amount, entity.Type);
                    Alarm(entity);
                }
                return new Decision(Step.Keep, occupant.Id);
            }
        }

        var guesses = equal.Where(r => !real.Contains(r.EventIndex)).ToList();
        if (guesses.Count > 0 && real.Contains(index))
        {
            var firstWithoutRow = real.Where(i => equal.All(r => r.EventIndex != i)).Min();
            var guess = equal.Count >= real.Count
                ? guesses.OrderByDescending(r => r.FromAddress == entity.FromAddress).First()
                : guesses.FirstOrDefault(r => r.FromAddress == entity.FromAddress && index == firstWithoutRow);
            if (guess is not null) return new Decision(Step.Move, guess.Id, occupant?.Id);
        }
        return new Decision(Step.Insert, ParkRowId: occupant?.Id);
    }

    /// <summary>The indexes, all of them real, that carry this report's token and amount.</summary>
    private static HashSet<int> RealIndexes(BlockchainTransaction entity, IncomingTransferData data) =>
        (data.TransactionTransfers ?? [])
            .Where(t => decimal.TryParse(t.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
                && SameAmount(amount, entity.Amount))
            .Select(t => t.EventIndex)
            .ToHashSet();

    /// <summary>
    /// A guess always sits at 0. A junk token's own row is not taken for one:
    /// its contract may report other decimals next time, and no money hangs on it.
    /// </summary>
    private static bool CanBeAnotherTransfersGuess(Row occupant, BlockchainTransaction entity, HashSet<int> real) =>
        occupant.EventIndex == 0
        && real.Contains(0)
        && !(occupant.Type == BlockchainTransactionType.SPAM_TOKEN_INCOMING
            && occupant.Type == entity.Type
            && occupant.ActualTokenAddress == entity.ActualTokenAddress);

    /// <summary>Every row of the transaction on the network, whichever deposit it belongs to.</summary>
    private async Task<List<Row>> RowsOfAsync(BlockchainTransaction entity, CancellationToken cancellationToken) =>
        await db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .Where(b => b.Network == entity.Network && b.TxHash == entity.TxHash && b.EventIndex != null)
            .Select(b => new Row(
                b.Id, b.PaymentAddressId, b.Type, b.Token, b.ActualTokenAddress, b.Amount, b.FromAddress,
                b.EventIndex!.Value))
            .ToListAsync(cancellationToken);

    /// <summary>Same deposit, kind, token and amount: what one transfer keeps whatever its index.</summary>
    private static bool SameTransferContent(Row row, BlockchainTransaction entity) =>
        row.PaymentAddressId == entity.PaymentAddressId
        && row.Type == entity.Type
        && row.Token == entity.Token
        && row.ActualTokenAddress == entity.ActualTokenAddress
        && SameAmount(entity.Amount, row.Amount);

    /// <summary>The column keeps six decimals; a junk token may report more.</summary>
    private static bool SameAmount(decimal reported, decimal stored) =>
        reported == stored
        || Math.Round(reported, 6, MidpointRounding.AwayFromZero) == Math.Round(stored, 6, MidpointRounding.AwayFromZero);

    /// <summary>The guessed row gets its real index.</summary>
    private async Task MoveAsync(
        Guid rowId, BlockchainTransaction entity, string correlationId, CancellationToken cancellationToken)
    {
        await db.Set<BlockchainTransaction>().Where(b => b.Id == rowId)
            .ExecuteUpdateAsync(u => u.SetProperty(b => b.EventIndex, entity.EventIndex), cancellationToken);
        logger.LogWarning(
            "Guessed event index corrected: row {RowId} of {TxHash} is the transfer at index {EventIndex}. correlationId={CorrelationId}",
            rowId, entity.TxHash, entity.EventIndex, correlationId);
    }

    /// <summary>Index 0 is really another transfer's: its guessed holder waits above every real index.</summary>
    private async Task ParkAsync(
        Guid rowId, BlockchainTransaction entity, string correlationId, CancellationToken cancellationToken)
    {
        var highest = await db.Set<BlockchainTransaction>()
            .Where(b => b.Network == entity.Network && b.TxHash == entity.TxHash)
            .MaxAsync(b => b.EventIndex, cancellationToken);
        int? parked = Math.Max(FirstParkedIndex, (highest ?? 0) + 1);
        await db.Set<BlockchainTransaction>().Where(b => b.Id == rowId)
            .ExecuteUpdateAsync(u => u.SetProperty(b => b.EventIndex, parked), cancellationToken);
        logger.LogWarning(
            "Row {RowId} of {TxHash} held index 0 as a guess; it waits at {ParkedIndex} for its real index. correlationId={CorrelationId}",
            rowId, entity.TxHash, parked, correlationId);
    }

    /// <summary>More equal rows than the chain has transfers: written twice before T220. Both stay.</summary>
    private async Task ReportSurplusRowsAsync(
        BlockchainTransaction entity, IncomingTransferData data, string correlationId, CancellationToken cancellationToken)
    {
        var real = RealIndexes(entity, data);
        if (real.Count == 0) return;
        var rows = (await RowsOfAsync(entity, cancellationToken)).Count(r => SameTransferContent(r, entity));
        if (rows <= real.Count) return;
        logger.LogError(
            "{TxHash} has {Rows} rows of {Amount} {Type} on deposit {PaymentAddressId} but only {Transfers} such transfers on chain. Do not approve a refund of the extra one (DEPLOY_RUNBOOK §M.5). correlationId={CorrelationId}",
            entity.TxHash, rows, entity.Amount, entity.Type, entity.PaymentAddressId, real.Count, correlationId);
        Alarm(entity);
    }

    /// <summary>A junk token is no money: it never raises the money alarm.</summary>
    private void Alarm(BlockchainTransaction entity)
    {
        if (entity.Type != BlockchainTransactionType.SPAM_TOKEN_INCOMING) moneyAlarms.Raised(UnresolvedAlarmKind);
    }

    private static bool IsDeadlockVictim(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is SqlException { Number: DeadlockVictim }) return true;
        return false;
    }
}
