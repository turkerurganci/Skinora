using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Settlement;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// T178 (⚠ PARA) — completes a transaction whose seller was paid while it was
/// frozen. <see cref="PayoutCompletedConsumer"/> skips a held transaction and the
/// event does not come again.
/// </summary>
public interface IPaidTransactionCompleter
{
    /// <summary>
    /// Completes the transaction if its payout is <c>CONFIRMED</c> and nothing
    /// holds it. For a caller whose own work is already committed: a failure is
    /// logged, not thrown, and the periodic scan tries again.
    /// </summary>
    /// <returns>True when this call completed it.</returns>
    Task<bool> CompleteAfterCommitAsync(Guid transactionId);
}

/// <inheritdoc cref="IPaidTransactionCompleter"/>
/// <remarks>
/// <para>
/// <b>No confirmation is lost to a race.</b> The payout's <c>CONFIRMED</c> is
/// committed before its event exists. If the consumer still saw the hold, the
/// confirmation was committed before the hold was lifted, and the read here —
/// after the release's commit — sees it. If it was confirmed later, the consumer
/// sees a transaction that is no longer held.
/// </para>
/// <para>
/// <b>Completed once.</b> The consumer, the release and the scan write the same
/// <c>RowVersion</c>-guarded row; the one that comes second fails its save, reads
/// again and finds COMPLETED. The payout and completion notices are not sent
/// here: they belong to the one <c>PayoutCompletedEvent</c> of the payout, which
/// its consumers handle whether the transaction is held or not. Publishing it
/// again would send them twice.
/// </para>
/// <para>
/// <b>The scan</b> (<see cref="Execute"/>, every minute) picks up what the release
/// did not finish — the process stopped in between, a database error — and the
/// transactions already stuck when this code was installed. It waits
/// <see cref="ScanGrace"/> so that the ordinary path stays the event's.
/// </para>
/// <para>
/// <b>T172t.</b> Nothing is queued or sent. COMPLETED is final, so the
/// payout-or-refund rule (<see cref="PayoutRefundExclusivity"/>) is not loosened.
/// </para>
/// </remarks>
public sealed class PaidTransactionCompleter : IPaidTransactionCompleter
{
    public const string RecurringJobId = "paid-transaction-completion";

    public const string Cron = "* * * * *";

    /// <summary>Name of the lock that keeps two runs apart, across instances.</summary>
    public const string ConcurrencyLockResource = "skinora:paid-transaction-completion";

    /// <summary>Transactions completed per scan; a completed one leaves the set.</summary>
    public const int BatchSize = 50;

    /// <summary>How long a confirmed payout is left to its own event.</summary>
    public static readonly TimeSpan ScanGrace = TimeSpan.FromMinutes(2);

    private const int MaxAttempts = 3;

    private readonly AppDbContext _db;
    private readonly ITransactionReputationRefresher _reputation;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaidTransactionCompleter> _logger;

    public PaidTransactionCompleter(
        AppDbContext db,
        ITransactionReputationRefresher reputation,
        TimeProvider clock,
        ILogger<PaidTransactionCompleter> logger)
    {
        _db = db;
        _reputation = reputation;
        _clock = clock;
        _logger = logger;
    }

    public async Task<bool> CompleteAfterCommitAsync(Guid transactionId)
    {
        Transaction? completed;
        try
        {
            completed = await RetryOnConflictAsync(() => CompleteIfPaidAsync(transactionId));
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogError(
                ex, "Paid transaction {TransactionId} could not be completed now; the periodic scan tries again.",
                transactionId);
            return false;
        }
        if (completed is null) return false;

        _logger.LogInformation(
            "Transaction {TransactionId} → COMPLETED: its payout had been confirmed while it could not be completed.",
            transactionId);
        await RefreshReputationAsync(completed);
        return true;
    }

    /// <summary>
    /// A commit of its own, like the consumer's: a recompute reads the parties'
    /// other transactions, and holding this row's lock over that read would
    /// deadlock with a second completion of the same seller. The score is
    /// computed from the transactions, so the next recompute of either party
    /// makes up for one that failed (06 §8.2).
    /// </summary>
    private async Task RefreshReputationAsync(Transaction completed)
    {
        try
        {
            await RetryOnConflictAsync(async () =>
            {
                await _reputation.RefreshAsync(
                    completed.SellerId, completed.BuyerId, evaluateCooldown: false, CancellationToken.None);
                return await _db.SaveChangesAsync(CancellationToken.None);
            });
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogError(
                ex, "Reputation of the parties of completed transaction {TransactionId} was not refreshed.",
                completed.Id);
        }
    }

    /// <summary>The periodic scan.</summary>
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        // One table at a time, like PayoutRefundExclusivity.ReadBlockedRowsAsync:
        // a join would take its shared locks in the opposite order to a ruling.
        // The two settlement columns are the Complete guard: without them the
        // transaction cannot be completed and must not take a slot every minute.
        var waiting = await _db.Set<Transaction>()
            .AsNoTracking()
            .Where(t => t.Status == TransactionStatus.ITEM_DELIVERED
                && !t.IsOnHold
                && t.SettlementVerifiedAt != null
                && t.DeliveryReversedAt == null)
            .Select(t => t.Id)
            .ToListAsync(cancellationToken);
        if (waiting.Count == 0) return;

        var confirmedBefore = _clock.GetUtcNow().UtcDateTime - ScanGrace;
        var paid = await ConfirmedPayouts()
            .Where(b => waiting.Contains(b.TransactionId) && b.ConfirmedAt <= confirmedBefore)
            .OrderBy(b => b.ConfirmedAt)
            .Select(b => b.TransactionId)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        foreach (var transactionId in paid)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await CompleteAfterCommitAsync(transactionId);
        }
    }

    // A run that finds the previous one still going ends at once; the next tick
    // is the retry.
    [SkipWhenRunning(ConcurrencyLockResource)]
    [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
    public void Execute() => ExecuteAsync().GetAwaiter().GetResult();

    /// <returns>The transaction this call completed; null when there was nothing to do.</returns>
    private async Task<Transaction?> CompleteIfPaidAsync(Guid transactionId)
    {
        if (!await ConfirmedPayouts().AnyAsync(b => b.TransactionId == transactionId)) return null;

        var transaction = await _db.Set<Transaction>().FirstOrDefaultAsync(t => t.Id == transactionId);
        if (transaction is not { Status: TransactionStatus.ITEM_DELIVERED, IsOnHold: false }) return null;

        return await TransactionCompletion.CompleteAsync(_db, transaction, _logger, CancellationToken.None)
            ? transaction
            : null;
    }

    private IQueryable<BlockchainTransaction> ConfirmedPayouts() =>
        _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .Where(b => b.Type == BlockchainTransactionType.SELLER_PAYOUT
                && b.Status == BlockchainTransactionStatus.CONFIRMED);

    /// <summary>Starts every attempt with an empty context: what is committed now counts.</summary>
    private async Task<T> RetryOnConflictAsync<T>(Func<Task<T>> attempt)
    {
        for (var tries = 1; ; tries++)
        {
            _db.ChangeTracker.Clear();
            try
            {
                return await attempt();
            }
            catch (DbUpdateConcurrencyException) when (tries < MaxAttempts)
            {
            }
        }
    }
}
