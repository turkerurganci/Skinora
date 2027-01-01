using System.Text.Json;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;

namespace Skinora.Marketplace.Tests.Common;

/// <summary>
/// The outbox as the table itself: an event lives and dies with its transaction. The real
/// service lives in the API project, with the same row.
/// </summary>
public sealed class TableOutbox(AppDbContext db, TimeProvider clock) : IOutboxService
{
    public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        db.Set<OutboxMessage>().Add(new OutboxMessage
        {
            Id = domainEvent.EventId,
            EventType = domainEvent.GetType().Name,
            Payload = JsonSerializer.Serialize(domainEvent, domainEvent.GetType()),
            Status = OutboxMessageStatus.PENDING,
            CreatedAt = clock.GetUtcNow().UtcDateTime,
            Sequence = 1,
        });
        return Task.CompletedTask;
    }
}
