using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// WP7 (F7Gate-OrphanNotificationTypes) — the producer for
/// <see cref="NotificationType.TRANSACTION_FLAGGED"/> (06 §2.13: "Satıcı ·
/// İşlem incelemeye alındı").
/// </summary>
/// <remarks>
/// <para>
/// The catalogue has promised this notification since T54 and nothing ever
/// sent it: <see cref="FraudFlagCreatedEvent"/> fed only the admin broadcast
/// (<see cref="FraudFlagCreatedAdminNotificationConsumer"/>). A seller whose
/// transaction was held for review learned about it by opening the page and
/// noticing the status had changed.
/// </para>
/// <para>
/// Scoped to TRANSACTION-level flags — the ones with a
/// <see cref="FraudFlagCreatedEvent.TransactionId"/>. An account-level flag has
/// none, and telling the user "your transaction is under review" for an
/// account-scope signal would name a transaction that does not exist. Those
/// flags reach the user through the suspension path instead (02 §14.0).
/// </para>
/// <para>
/// <c>UserId</c> is the flagged party, which for a pre-create flag is the
/// seller: <c>FraudPreCheckService</c> evaluates price deviation, high volume
/// and dormancy against the seller (02 §14.4).
/// </para>
/// <para>
/// T172i (doğrulama S4-5) — the body names the item, not the raw transaction
/// GUID: the event carries no item name, so the consumer does one read-only
/// <see cref="Transaction"/> lookup (the pattern
/// <see cref="BuyerAcceptedNotificationConsumer"/> uses for the buyer name).
/// The outbox dispatches after the creating unit of work commits, so the row
/// exists; if it somehow does not, the id stands in for the name.
/// </para>
/// </remarks>
public sealed class TransactionFlaggedNotificationConsumer
    : NotificationConsumerBase<FraudFlagCreatedEvent>
{
    private readonly AppDbContext _dbContext;

    public TransactionFlaggedNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        AppDbContext dbContext,
        ILogger<TransactionFlaggedNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
        _dbContext = dbContext;
    }

    protected override string ConsumerName => "notifications.transaction-flagged";

    protected override async Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        FraudFlagCreatedEvent domainEvent,
        CancellationToken cancellationToken)
    {
        // Gated on SCOPE, not merely on TransactionId being set: the scope is
        // what the flag MEANS, and reading it directly says so. The null check
        // rides along because TRANSACTION_PRE_CREATE always carries one.
        if (domainEvent.Scope != FraudFlagScope.TRANSACTION_PRE_CREATE
            || domainEvent.TransactionId is not { } transactionId)
        {
            return [];
        }

        var itemName = await _dbContext.Set<Transaction>()
            .Where(t => t.Id == transactionId)
            .Select(t => t.ItemName)
            .FirstOrDefaultAsync(cancellationToken);

        var transactionIdText = transactionId.ToString("D");

        return
        [
            new NotificationRequest
            {
                UserId = domainEvent.UserId,
                Type = NotificationType.TRANSACTION_FLAGGED,
                TransactionId = transactionId,
                // The template renders {ItemName}; the resolver substitutes
                // only what Parameters carries, so an unset key would reach the
                // user as the literal placeholder. TransactionId stays for
                // channels/templates that still reference it.
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ItemName"] = string.IsNullOrWhiteSpace(itemName) ? transactionIdText : itemName,
                    ["TransactionId"] = transactionIdText,
                },
            },
        ];
    }
}
