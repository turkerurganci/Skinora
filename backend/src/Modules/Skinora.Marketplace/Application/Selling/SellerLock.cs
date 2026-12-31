using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T191 — the start of every change a seller makes to listings already there: the account
/// row is locked (05 §12.5), then what <see cref="SellerEntry"/> asked is asked again.
/// </summary>
public sealed class SellerLock
{
    private readonly AppDbContext _db;
    private readonly IMarketplaceAccounts _accounts;
    private readonly ISellerConditions _conditions;
    private readonly IMarketplaceTermsProvider _terms;

    public SellerLock(
        AppDbContext db, IMarketplaceAccounts accounts, ISellerConditions conditions, IMarketplaceTermsProvider terms)
    {
        _db = db;
        _accounts = accounts;
        _conditions = conditions;
        _terms = terms;
    }

    /// <summary>Takes the lock in the caller's transaction.</summary>
    /// <returns>The seller as it is now, or why nothing may be written.</returns>
    internal async Task<(SellerState? Seller, SellerRowWriter.Stop? Stop)> TakeAsync(
        Guid sellerId, MarketplaceTerms terms, SellerDoor door, CancellationToken cancellationToken)
    {
        await _accounts.LockAsync([sellerId], cancellationToken);
        if (await _conditions.ReadAsync(sellerId, terms, cancellationToken) is not { } seller)
            return (null, SellerRowWriter.Stop.AccountGone);
        if (!door.HasFlag(SellerDoor.WhileClosed) && !await _terms.IsOpenAsync(cancellationToken))
            return (null, new SellerRowWriter.Stop(new SellerBlocker(SellingCodes.Closed)));
        if (!door.HasFlag(SellerDoor.WhileSuspended) && seller.User.IsSuspended)
            return (null, new SellerRowWriter.Stop(new SellerBlocker(TransactionErrorCodes.AccountSuspended)));
        return (seller, null);
    }

    /// <summary>One change in one transaction. A refusal writes nothing.</summary>
    /// <param name="change">Runs again after a deadlock.</param>
    public async Task<SellingAnswer<T>> ChangeAsync<T>(
        Guid sellerId, MarketplaceTerms terms, SellerDoor door,
        Func<SellerState, CancellationToken, Task<SellingAnswer<T>>> change, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await DeadlockRetry.RunAsync(async token =>
            {
                await using var transaction = await _db.Database.BeginTransactionAsync(token);
                var (seller, stop) = await TakeAsync(sellerId, terms, door, token);
                if (stop is not null) return stop.To<T>();
                var answer = await change(seller!, token);
                if (answer.Value is not null) await transaction.CommitAsync(token);
                return answer;
            }, cancellationToken);
        }
        catch (Exception ex) when (DeadlockRetry.IsDeadlockVictim(ex) || SellerEntry.IsTimeout(ex))
        {
            return SellingAnswer<T>.Refused(new SellerBlocker(SellingCodes.Busy), SellerEntry.BusyRetrySeconds);
        }
    }
}
