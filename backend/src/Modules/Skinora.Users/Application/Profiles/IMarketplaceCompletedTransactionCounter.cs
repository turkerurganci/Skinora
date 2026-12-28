namespace Skinora.Users.Application.Profiles;

/// <summary>
/// T181 (07 §13.9 U2) — how many of a user's completed transactions are
/// marketplace orders. A port, like <c>IActiveTransactionCounter</c>: the
/// implementation lives in the Transactions module, which this module does not
/// reference.
/// </summary>
public interface IMarketplaceCompletedTransactionCounter
{
    Task<int> CountAsync(Guid userId, CancellationToken cancellationToken);
}
