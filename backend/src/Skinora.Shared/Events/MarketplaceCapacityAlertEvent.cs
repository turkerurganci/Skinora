using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Shared.Events;

/// <summary>
/// T183 — a marketplace money alarm for admins (05 §12.12). The publisher decides how
/// often: one event is one alarm.
/// </summary>
/// <param name="EventId">Outbox / idempotency identity; one id per event, reused on redelivery.</param>
/// <param name="Network">The network the alarm is about.</param>
/// <param name="Reason">Which alarm.</param>
/// <param name="WaitReason">Why the queue waits, when the alarm is about waiting and the reason is known.</param>
/// <param name="TransactionId">The transaction, when the alarm is about a single one (written into the text; the link goes to the admin marketplace page).</param>
/// <param name="OccurredAt">UTC time of the state change.</param>
public record MarketplaceCapacityAlertEvent(
    Guid EventId,
    BlockchainNetwork Network,
    MarketplaceCapacityAlertReason Reason,
    MarketplacePayoutWaitReason? WaitReason,
    Guid? TransactionId,
    DateTime OccurredAt) : IDomainEvent;
