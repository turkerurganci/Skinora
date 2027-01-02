using System.Data;
using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.Users.Application.Account;

/// <summary>An account as it stands while its row is held (<see cref="AccountRowLock.WhileHeldAsync"/>).</summary>
public sealed record HeldAccount(Guid Id, bool IsDeactivated, bool IsSuspended)
{
    /// <summary>The account may open or accept a transaction (02 §14.0, §19).</summary>
    public bool MayTrade => !IsDeactivated && !IsSuspended;
}

/// <summary>
/// T227 (⚠ PARA, 02 §19, 05 §4.6) — closing an account and giving it a transaction
/// meet on the account's <c>Users</c> row, so one of them always sees the other's
/// result: the closing counts the transaction, or the transaction finds the account
/// closed.
/// </summary>
/// <remarks>
/// <para>
/// The closing takes the row for itself (<see cref="LockForClosingAsync"/>); an
/// opening or an acceptance only keeps it as it is until its own commit
/// (<see cref="WhileHeldAsync"/>), so two sellers never wait for each other and the
/// row's version does not move. Neither depends on whether plain reads wait for
/// locks (READ_COMMITTED_SNAPSHOT).
/// </para>
/// <para>
/// Lock order: <c>Users</c> before <c>Transactions</c>, and only the rows of the accounts
/// that were asked for. A cancellation is the exception: it writes the listing first and then
/// the reputation of its own parties. Whichever of them loses a deadlock (an opening, an
/// acceptance, a closing or a cancellation) runs again (<see cref="DeadlockRetry"/>); the
/// cancellation then reads the listing and checks its conditions anew (T231).
/// </para>
/// </remarks>
public static class AccountRowLock
{
    /// <summary>
    /// Takes the account's row until the caller's database transaction ends. An update
    /// that changes nothing: it waits for every transaction being saved for the account
    /// and holds off the next ones.
    /// </summary>
    public static Task LockForClosingAsync(AppDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The account row is locked inside a database transaction.");

        return db.Set<User>()
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, x => x.UpdatedAt), cancellationToken);
    }

    /// <summary>
    /// Runs <paramref name="step"/> and commits it while the accounts cannot be closed.
    /// The step gets them as they are now; a deleted account is missing.
    /// </summary>
    /// <remarks>
    /// Repeated from the start when it is a deadlock victim: what the caller staged
    /// in the context is saved again, so the step must not stage anything twice.
    /// </remarks>
    public static Task<T> WhileHeldAsync<T>(
        AppDbContext db,
        IReadOnlyCollection<Guid> userIds,
        Func<IReadOnlyDictionary<Guid, HeldAccount>, CancellationToken, Task<T>> step,
        CancellationToken cancellationToken)
        => DeadlockRetry.RunAsync(async ct =>
        {
            // One connection for the work and for what follows it.
            await db.Database.OpenConnectionAsync(ct);
            try
            {
                // REPEATABLE READ: the rows read here stay locked against a change until the commit.
                // EF.Constant (T228): the ids are written into the query, so SQL Server searches
                // for them. As a parameter list it scanned a small table and held every account.
                await using var dbTx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
                var accounts = await db.Set<User>()
                    .Where(u => EF.Constant(userIds).Contains(u.Id))
                    .Select(u => new HeldAccount(u.Id, u.IsDeactivated, u.IsSuspended))
                    .ToDictionaryAsync(u => u.Id, ct);
                var result = await step(accounts, ct);
                await dbTx.CommitAsync(ct);
                return result;
            }
            finally
            {
                await RestoreIsolationAsync(db);
                await db.Database.CloseConnectionAsync();
            }
        }, cancellationToken);

    /// <summary>
    /// SQL Server keeps the isolation level on a connection that goes back to the
    /// pool, and the next, unrelated query would read under it. An empty READ
    /// COMMITTED transaction puts the default back.
    /// </summary>
    private static async Task RestoreIsolationAsync(AppDbContext db)
    {
        try
        {
            await using var dbTx = await db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted, CancellationToken.None);
            await dbTx.CommitAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // A connection that cannot do even this is broken and is not pooled again;
            // the caller's own error is the one worth reporting.
        }
    }
}
