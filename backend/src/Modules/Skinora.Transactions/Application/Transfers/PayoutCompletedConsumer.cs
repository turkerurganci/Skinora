using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// WP1 completion leg — MediatR notification handler that consumes
/// <see cref="PayoutCompletedEvent"/> (published by
/// <see cref="OutgoingTransferConfirmationJob"/> when a SELLER_PAYOUT row
/// confirms on chain) and fires <c>TransactionTrigger.Complete</c> to advance
/// the transaction ITEM_DELIVERED → COMPLETED (03 §2.4 step 6). COMPLETED's
/// OnEntry stamps <c>CompletedAt</c>.
/// </summary>
/// <remarks>
/// Idempotency is domain-level (status guard), not <c>IProcessedEventStore</c>:
/// the handler mutates Transaction state and owns its own
/// <c>SaveChangesAsync</c>, so an outbox redelivery simply finds the
/// transaction already past ITEM_DELIVERED and no-ops. A transaction that is
/// on emergency hold cannot be completed (the state machine rejects every
/// trigger while held); it is logged and left to
/// <see cref="IPaidTransactionCompleter"/>, which the hold release calls. A
/// concurrent-modification failure propagates so the outbox retries.
/// </remarks>
public sealed class PayoutCompletedConsumer
    : INotificationHandler<PayoutCompletedEvent>
{
    private readonly AppDbContext _db;
    private readonly ITransactionReputationRefresher _reputation;
    private readonly ILogger<PayoutCompletedConsumer> _logger;

    public PayoutCompletedConsumer(
        AppDbContext db,
        ITransactionReputationRefresher reputation,
        ILogger<PayoutCompletedConsumer> logger)
    {
        _db = db;
        _reputation = reputation;
        _logger = logger;
    }

    public async Task Handle(
        PayoutCompletedEvent notification, CancellationToken cancellationToken)
    {
        var transaction = await _db.Set<Transaction>()
            .FirstOrDefaultAsync(t => t.Id == notification.TransactionId, cancellationToken);
        if (transaction is null)
        {
            _logger.LogWarning(
                "PayoutCompleted: transaction {TransactionId} not found — cannot complete.",
                notification.TransactionId);
            return;
        }

        // Domain idempotency — a redelivered event (or a transaction already
        // advanced by an earlier tick) finds it past ITEM_DELIVERED. No-op.
        if (transaction.Status != TransactionStatus.ITEM_DELIVERED)
        {
            _logger.LogInformation(
                "PayoutCompleted: transaction {TransactionId} is {Status}, not ITEM_DELIVERED — already handled, skipping.",
                transaction.Id, transaction.Status);
            return;
        }

        // A held transaction cannot be completed (state machine rejects all
        // triggers while IsOnHold). T178: the release completes it
        // (IPaidTransactionCompleter), and that job's scan if the release fails.
        if (transaction.IsOnHold)
        {
            _logger.LogWarning(
                "PayoutCompleted: transaction {TransactionId} is on emergency hold — completion deferred to hold release.",
                transaction.Id);
            return;
        }

        // COMPLETED + history are committed first; the reputation aggregator
        // reads Transaction rows AsNoTracking so it must observe the status.
        if (!await TransactionCompletion.CompleteAsync(_db, transaction, _logger, cancellationToken))
        {
            return;
        }

        // WP15 — recompute the denormalized reputation snapshot for both parties:
        // a successful trade bumps each side's CompletedTransactionCount and
        // SuccessfulTransactionRate (06 §8.2). No cooldown — completion is not a
        // cancellation. This consumer shares the AppDbContext with the outbox
        // dispatcher, so it deliberately avoids an explicit transaction; the
        // recompute is idempotent + eventual (06 §8.2) and self-heals on retry.
        await _reputation.RefreshAsync(
            transaction.SellerId, transaction.BuyerId, evaluateCooldown: false, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "PayoutCompleted: transaction {TransactionId} → COMPLETED (payout tx {TxHash}, net {Amount}).",
            transaction.Id, notification.PayoutTxHash, notification.NetAmount);
    }
}
