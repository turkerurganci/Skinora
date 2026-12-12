using Skinora.Shared.Persistence;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T172i (doğrulama tur 3 S4-1) — the item name for a notification body whose
/// event does not carry it. An injectable seam over
/// <see cref="TransactionItemNameLookup"/> so consumers that build their
/// request from the event alone stay unit-testable.
/// </summary>
public interface ITransactionItemNameSource
{
    /// <summary>
    /// The transaction's item name; the transaction id when the row is missing
    /// or the name is blank, so the template never renders an empty slot.
    /// </summary>
    Task<string> ResolveAsync(Guid transactionId, CancellationToken cancellationToken);
}

internal sealed class TransactionItemNameSource : ITransactionItemNameSource
{
    private readonly AppDbContext _dbContext;

    public TransactionItemNameSource(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<string> ResolveAsync(Guid transactionId, CancellationToken cancellationToken)
        => TransactionItemNameLookup.ResolveAsync(_dbContext, transactionId, cancellationToken);
}
