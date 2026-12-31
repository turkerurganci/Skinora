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

    /// <summary>The flags behind that answer, one row each (T191).</summary>
    IQueryable<ActiveAccountFlag> ActiveFlags();
}

/// <summary>T191 — an account flag in force: whose, and since when.</summary>
public sealed class ActiveAccountFlag
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public DateTime CreatedAt { get; init; }
}
