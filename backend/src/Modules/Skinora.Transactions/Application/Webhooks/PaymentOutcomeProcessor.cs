using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Webhooks;

/// <summary>What one run of the payment step did on one transaction.</summary>
/// <param name="Decided">Rows that got their <c>PaymentOutcome</c> in this run.</param>
/// <param name="Undecided">Confirmed rows still without a result: the transaction is on hold, or the row could not be decided.</param>
public sealed record PaymentOutcomeRun(int Decided, int Undecided);

/// <summary>
/// T176 (⚠ PARA) — the single step that gives every confirmed buyer payment its
/// lasting result (05 §12.7). It has five callers: webhook, hold release,
/// payment timeout, admin cancel, periodic scan. None of them decides a
/// payment itself.
/// </summary>
public interface IPaymentOutcomeProcessor
{
    /// <summary>
    /// Decides the transaction's undecided payments, oldest first. Must be
    /// called with no open database transaction and no unsaved change: every
    /// row is committed in a database transaction of its own.
    /// </summary>
    Task<PaymentOutcomeRun> ProcessTransactionAsync(
        Guid transactionId, string correlationId, CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="ProcessTransactionAsync"/> for a caller whose own work is
    /// already committed: a failure is logged, not thrown, and the rows stay
    /// undecided for the next periodic scan.
    /// </summary>
    Task<PaymentOutcomeRun?> ProcessAfterCommitAsync(Guid transactionId, string correlationId);

    /// <summary>The periodic scan: every transaction not on hold that still has an undecided payment.</summary>
    Task ProcessAllAsync(int maxTransactions, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IPaymentOutcomeProcessor"/>
/// <remarks>
/// <para>
/// <b>Why a step of its own.</b> The decision used to run once, inside the
/// webhook that confirmed the payment. During an admin hold it was refused and
/// only logged: the row was <c>CONFIRMED</c>, nothing ever looked at it again,
/// and the transaction later timed out or was cancelled without a refund.
/// </para>
/// <para>
/// <b>The race.</b> Each row is decided under the exclusive lock of its
/// <c>Transactions</c> row (an UPDATE that changes nothing but the
/// <c>RowVersion</c>, the way <c>PayoutRefundExclusivity</c> takes it). A second
/// run waits for the lock and then finds the result filled in. A hold release,
/// timeout or cancel that loaded the transaction before fails its own save.
/// Lock order: Transactions, then BlockchainTransactions. The deposit address is
/// read before the lock: a timeout and a cancel write it first and the
/// transaction second, so reading it under the lock would deadlock with them.
/// Should the step still be a deadlock's victim, nothing was written and it
/// tries again.
/// </para>
/// <para>
/// <b>No network call under the lock.</b> The refund fee estimate is asked
/// before the lock. When the state read under the lock needs a refund and no
/// estimate was taken, the row is left as it was, the estimate is fetched and
/// the row is tried again.
/// </para>
/// <para>
/// <b>A payment that cannot be decided</b> stays without a result and is tried
/// again in every run. Each failed run is counted on the row
/// (<c>RetryCount</c>, otherwise unused on an incoming row); the
/// <see cref="FailedRunsBeforeAlarm"/>th raises one money alarm and the count
/// stops there, so a passing failure raises none and a lasting one exactly one.
/// </para>
/// </remarks>
public sealed class PaymentOutcomeProcessor : IPaymentOutcomeProcessor
{
    /// <summary>Upper bound of attempts per run; only a row that keeps changing under us reaches it.</summary>
    private const int MaxAttempts = 100;

    /// <summary>SQL Server error 1205.</summary>
    private const int DeadlockVictim = 1205;

    private const int MaxDeadlockRetries = 3;

    /// <summary>
    /// Failed runs of one payment before the admins are alarmed: about five
    /// minutes of periodic scans (30 s apart).
    /// </summary>
    public const int FailedRunsBeforeAlarm = 10;

    private readonly AppDbContext _db;
    private readonly IAmountValidationService _amountValidation;
    private readonly ILogger _logger;

    public PaymentOutcomeProcessor(
        AppDbContext db,
        IAmountValidationService amountValidation,
        ILogger<PaymentOutcomeProcessor> logger)
        : this(db, amountValidation, (ILogger)logger)
    {
    }

    internal PaymentOutcomeProcessor(AppDbContext db, IAmountValidationService amountValidation, ILogger logger)
    {
        _db = db;
        _amountValidation = amountValidation;
        _logger = logger;
    }

    private enum StepResult
    {
        Decided,
        NothingToDo,
        Changed,
        FeeRequired,
        Unresolved,
    }

    public async Task<PaymentOutcomeRun> ProcessTransactionAsync(
        Guid transactionId, string correlationId, CancellationToken cancellationToken)
    {
        if (_db.Database.CurrentTransaction is not null || _db.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException(
                "The payment step commits row by row; save and commit the caller's own work first.");
        }

        var decided = 0;
        var deadlocks = 0;
        var fees = new Dictionary<Guid, decimal?>();
        var feeRequired = new HashSet<Guid>();
        var unresolved = new HashSet<Guid>();
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            _db.ChangeTracker.Clear();
            if (!await IsOpenToDecisionAsync(transactionId, cancellationToken)) break;

            var next = await OldestAsync(transactionId, unresolved, tracked: false, cancellationToken);
            if (next is null) break;

            StepResult result;
            try
            {
                // Tracked, so that the decision finds it without a query.
                await _db.Set<PaymentAddress>()
                    .FirstOrDefaultAsync(p => p.Id == next.PaymentAddressId, cancellationToken);

                if (!fees.ContainsKey(next.Id))
                {
                    fees[next.Id] = await _amountValidation.QuoteRefundFeeAsync(
                        next, onlyIfRefundExpected: !feeRequired.Contains(next.Id), cancellationToken);
                }

                result = await DecideUnderLockAsync(
                    next.Id, transactionId, fees[next.Id], unresolved, correlationId, cancellationToken);
            }
            catch (Exception ex) when (IsDeadlockVictim(ex) && deadlocks++ < MaxDeadlockRetries)
            {
                _logger.LogWarning(
                    ex, "Payment step of transaction {TransactionId} lost a deadlock; trying again. correlationId={CorrelationId}",
                    transactionId, correlationId);
                continue;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Only the caller's own cancellation is left out: a timeout also
                // arrives as an OperationCanceledException and is a failed run.
                await CountFailedRunAsync(next, correlationId);
                throw;
            }

            if (result == StepResult.NothingToDo) break;
            switch (result)
            {
                case StepResult.Decided:
                    decided++;
                    break;
                case StepResult.FeeRequired:
                    // The next turn asks for the estimate, outside the lock.
                    fees.Remove(next.Id);
                    feeRequired.Add(next.Id);
                    break;
                case StepResult.Unresolved:
                    unresolved.Add(next.Id);
                    _logger.LogError(
                        "Confirmed payment {PaymentId} of transaction {TransactionId} could not be decided; it stays without a result. correlationId={CorrelationId}",
                        next.Id, transactionId, correlationId);
                    await CountFailedRunAsync(next, correlationId);
                    break;
            }
        }

        _db.ChangeTracker.Clear();
        var left = await UndecidedPayments.Of(_db, transactionId).CountAsync(cancellationToken);
        return new PaymentOutcomeRun(decided, left);
    }

    public async Task<PaymentOutcomeRun?> ProcessAfterCommitAsync(Guid transactionId, string correlationId)
    {
        try
        {
            return await ProcessTransactionAsync(transactionId, correlationId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogError(
                ex,
                "Payment step failed for transaction {TransactionId}; undecided payments wait for the periodic scan. correlationId={CorrelationId}",
                transactionId, correlationId);
            return null;
        }
    }

    public async Task ProcessAllAsync(int maxTransactions, CancellationToken cancellationToken)
    {
        // Grouped so that one transaction with several rows takes one slot.
        var ids = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .Where(UndecidedPayments.IsUndecided)
            .Where(b => !b.Transaction.IsOnHold)
            .GroupBy(b => b.TransactionId)
            .OrderBy(g => g.Min(b => b.CreatedAt))
            .Select(g => g.Key)
            .Take(maxTransactions)
            .ToListAsync(cancellationToken);

        foreach (var id in ids)
            await ProcessAfterCommitAsync(id, "payment-outcome-scan");
    }

    private async Task<StepResult> DecideUnderLockAsync(
        Guid expectedPaymentId, Guid transactionId, decimal? refundFee, IReadOnlySet<Guid> unresolved,
        string correlationId, CancellationToken cancellationToken)
    {
        await using var dbTx = await _db.Database.BeginTransactionAsync(cancellationToken);
        await _db.Set<Transaction>()
            .Where(t => t.Id == transactionId)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.UpdatedAt, t => t.UpdatedAt), cancellationToken);

        // Everything below is read again: only what is committed now counts.
        if (!await IsOpenToDecisionAsync(transactionId, cancellationToken)) return StepResult.NothingToDo;
        var payment = await OldestAsync(transactionId, unresolved, tracked: true, cancellationToken);
        if (payment is null) return StepResult.NothingToDo;
        // An older payment became final meanwhile; it goes first (05 §12.7 "Sıra").
        if (payment.Id != expectedPaymentId) return StepResult.Changed;

        var (outcome, endedJobs) = await _amountValidation.DecidePaymentAsync(
            payment, refundFee, correlationId, cancellationToken);
        if (outcome == AmountValidationOutcome.RefundFeeRequired) return StepResult.FeeRequired;
        if (payment.PaymentOutcome is null) return StepResult.Unresolved;

        await _db.SaveChangesAsync(cancellationToken);
        await dbTx.CommitAsync(cancellationToken);
        _logger.LogInformation(
            "Payment {PaymentId} of transaction {TransactionId} decided: {PaymentOutcome} ({Outcome}). correlationId={CorrelationId}",
            payment.Id, transactionId, payment.PaymentOutcome, outcome, correlationId);

        // T232 (⚠ PARA) — only now: this step owns the commit, and an attempt that was
        // rolled back or repeated must leave the payment window guarded.
        _amountValidation.DeleteEndedJobs(transactionId, endedJobs);
        return StepResult.Decided;
    }

    /// <summary>
    /// Counts one failed run of <paramref name="payment"/>; the run that reaches
    /// <see cref="FailedRunsBeforeAlarm"/> writes the alarm in the same commit.
    /// The UPDATE locks the row, so two runs at once cannot both reach it. Never
    /// throws: the failure that brought us here is the one to report.
    /// </summary>
    private async Task CountFailedRunAsync(BlockchainTransaction payment, string correlationId)
    {
        try
        {
            _db.ChangeTracker.Clear();
            await using var dbTx = await _db.Database.BeginTransactionAsync(CancellationToken.None);
            var row = _db.Set<BlockchainTransaction>().Where(b => b.Id == payment.Id);
            var counted = await row
                .Where(UndecidedPayments.IsUndecided)
                .Where(b => b.RetryCount < FailedRunsBeforeAlarm)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.RetryCount, b => b.RetryCount + 1), CancellationToken.None);
            if (counted == 0) return;

            var failedRuns = await row.Select(b => b.RetryCount).SingleAsync(CancellationToken.None);
            if (failedRuns == FailedRunsBeforeAlarm)
            {
                await _amountValidation.RaiseUndecidedPaymentAlertAsync(payment, CancellationToken.None);
                await _db.SaveChangesAsync(CancellationToken.None);
            }
            await dbTx.CommitAsync(CancellationToken.None);

            if (failedRuns == FailedRunsBeforeAlarm)
            {
                _logger.LogError(
                    "Payment {PaymentId} of transaction {TransactionId} could not be decided in {FailedRuns} runs; admins alerted once. correlationId={CorrelationId}",
                    payment.Id, payment.TransactionId, failedRuns, correlationId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex, "Failed run of payment {PaymentId} could not be counted. correlationId={CorrelationId}",
                payment.Id, correlationId);
        }
        finally
        {
            _db.ChangeTracker.Clear();
        }
    }

    /// <summary>EF wraps the driver's exception once or twice, depending on where it came from.</summary>
    private static bool IsDeadlockVictim(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is SqlException { Number: DeadlockVictim }) return true;
        return false;
    }

    /// <summary>During an admin hold no buyer payment is decided and none is refunded (05 §12.7).</summary>
    private Task<bool> IsOpenToDecisionAsync(Guid transactionId, CancellationToken cancellationToken) =>
        _db.Set<Transaction>().AsNoTracking()
            .AnyAsync(t => t.Id == transactionId && !t.IsOnHold, cancellationToken);

    private Task<BlockchainTransaction?> OldestAsync(
        Guid transactionId, IReadOnlySet<Guid> unresolved, bool tracked, CancellationToken cancellationToken)
    {
        var rows = UndecidedPayments.Of(_db, transactionId);
        if (unresolved.Count > 0) rows = rows.Where(b => !unresolved.Contains(b.Id));
        if (!tracked) rows = rows.AsNoTracking();
        return rows.OrderBy(b => b.CreatedAt).ThenBy(b => b.Id).FirstOrDefaultAsync(cancellationToken);
    }
}
