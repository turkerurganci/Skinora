namespace Skinora.Transactions.Application.Lifecycle;

/// <summary>
/// T189 — the accounts <see cref="IAccountFlagChecker.HasActiveAccountFlagAsync"/>
/// answers true for, as a query. For lists: they leave out the flagged sellers
/// in the same statement instead of asking once per row. Implemented in
/// Skinora.Fraud, like the checker.
/// </summary>
public interface IFlaggedAccountsQuery
{
    IQueryable<Guid> FlaggedUserIds();
}
