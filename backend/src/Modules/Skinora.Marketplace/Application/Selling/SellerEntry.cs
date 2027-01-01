using Microsoft.Data.SqlClient;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>T191 — when a request is let in all the same (07 §13.1 "Kapalı pazar yeri", "Askıdaki oturum").</summary>
[Flags]
public enum SellerDoor
{
    /// <summary>Open marketplace, account not suspended.</summary>
    Selling = 0,
    WhileClosed = 1,
    WhileSuspended = 2,
}

/// <summary>
/// T190 — what every request of the "put on sale" page passes first (07 §13.1): the
/// marketplace is open and the account is neither closed nor suspended. While it is
/// closed nothing is written and Steam is not asked.
/// </summary>
/// <remarks>
/// T193 (05 §12.5) — a purchase, a P2P sale being opened or another request of the seller
/// holds rows that are read here, and a plain read, too, may be made the deadlock's victim.
/// Every read a request makes outside a transaction is therefore in a
/// <see cref="DeadlockRetry"/>, and the whole request in <see cref="OrBusyAsync"/>.
/// </remarks>
/// <seealso cref="SellerDoor"/>
public sealed class SellerEntry
{
    /// <summary>The database did not let the request through; it is over in seconds.</summary>
    public const int BusyRetrySeconds = 5;

    /// <summary>SqlClient's number for a command that ran out of time.</summary>
    private const int CommandTimeout = -2;

    private readonly IMarketplaceTermsProvider _terms;
    private readonly IMarketplaceAccounts _accounts;
    private readonly ISellerConditions _conditions;

    public SellerEntry(IMarketplaceTermsProvider terms, IMarketplaceAccounts accounts, ISellerConditions conditions)
    {
        _terms = terms;
        _accounts = accounts;
        _conditions = conditions;
    }

    public Task<Result> EnterAsync(
        Guid userId, CancellationToken cancellationToken, SellerDoor door = SellerDoor.Selling) =>
        DeadlockRetry.RunAsync(ct => LookAsync(userId, door, ct), cancellationToken);

    private async Task<Result> LookAsync(Guid userId, SellerDoor door, CancellationToken cancellationToken)
    {
        var terms = await _terms.GetAsync(cancellationToken);
        if (!terms.IsOpen && !door.HasFlag(SellerDoor.WhileClosed))
            return new Result(terms, null, new SellerBlocker(SellingCodes.Closed));

        var seller = await _conditions.ReadAsync(userId, terms, cancellationToken);
        if (seller is null)
        {
            // Either the account is gone or its marketplace row was never opened (06 §9.12).
            if (!await _conditions.IsUserPresentAsync(userId, cancellationToken))
                return new Result(terms, null, null);
            await _accounts.EnsureAsync(userId, cancellationToken);
            seller = await _conditions.ReadAsync(userId, terms, cancellationToken);
        }
        return new Result(
            terms, seller,
            seller?.User.IsSuspended == true && !door.HasFlag(SellerDoor.WhileSuspended) ? new SellerBlocker(TransactionErrorCodes.AccountSuspended) : null);
    }

    /// <summary>
    /// The request's own answer, or 503 <c>MARKET_BUSY</c> when the database did not let it
    /// through (05 §12.5). Any other database error stays an error.
    /// </summary>
    internal static async Task<SellingAnswer<T>> OrBusyAsync<T>(Func<Task<SellingAnswer<T>>> request) where T : class
    {
        try
        {
            return await request();
        }
        catch (Exception ex) when (IsBusy(ex))
        {
            return SellingAnswer<T>.Refused(new SellerBlocker(SellingCodes.Busy), BusyRetrySeconds);
        }
    }

    /// <summary>
    /// The database did not let the request through: it was the deadlock victim once too
    /// often, or somebody held a row for longer than a query waits.
    /// </summary>
    internal static bool IsBusy(Exception exception) =>
        IsTimeout(exception) || DeadlockRetry.IsDeadlockVictim(exception);

    /// <summary>EF wraps the driver's error, so the whole chain is read.</summary>
    internal static bool IsTimeout(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is SqlException { Number: CommandTimeout }) return true;
        }
        return false;
    }

    /// <param name="Seller">Null when refused, or when the account is closed or deleted.</param>
    public sealed record Result(MarketplaceTerms Terms, SellerState? Seller, SellerBlocker? Refusal)
    {
        /// <summary>The answer when the request ends here; null when it goes on.</summary>
        public SellingAnswer<T>? Ended<T>() where T : class =>
            Refusal is not null ? SellingAnswer<T>.Refused(Refusal)
            : Seller is null ? SellingAnswer<T>.Gone
            : null;
    }
}
