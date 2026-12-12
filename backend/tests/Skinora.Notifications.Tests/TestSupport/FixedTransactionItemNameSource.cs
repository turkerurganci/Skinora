using Skinora.Notifications.Application.EventHandlers;

namespace Skinora.Notifications.Tests.TestSupport;

/// <summary>
/// T172i (doğrulama tur 3 S4-1) — a database-free
/// <see cref="ITransactionItemNameSource"/> for consumer unit tests. Returns
/// one fixed item name and records which transaction ids were asked for, so a
/// test can pin both the value and the lookup key.
/// </summary>
public sealed class FixedTransactionItemNameSource : ITransactionItemNameSource
{
    public const string DefaultItemName = "AK-47 | Redline";

    private readonly string _itemName;

    public FixedTransactionItemNameSource(string itemName = DefaultItemName)
    {
        _itemName = itemName;
    }

    public List<Guid> RequestedTransactionIds { get; } = [];

    public Task<string> ResolveAsync(Guid transactionId, CancellationToken cancellationToken)
    {
        RequestedTransactionIds.Add(transactionId);
        return Task.FromResult(_itemName);
    }
}
