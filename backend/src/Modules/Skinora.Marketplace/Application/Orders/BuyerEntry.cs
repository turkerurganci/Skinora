using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T193 (10) — what MK5 and MK19 pass first (07 §13.1): the marketplace is open and the
/// account is neither closed nor suspended. While it is closed nothing is written and
/// Steam is not asked.
/// </summary>
public sealed class BuyerEntry
{
    private readonly IMarketplaceTermsProvider _terms;
    private readonly IMarketplaceAccounts _accounts;
    private readonly BuyerStandingReader _buyers;

    public BuyerEntry(IMarketplaceTermsProvider terms, IMarketplaceAccounts accounts, BuyerStandingReader buyers)
    {
        _terms = terms;
        _accounts = accounts;
        _buyers = buyers;
    }

    public Task<Result> EnterAsync(Guid userId, CancellationToken cancellationToken) =>
        DeadlockRetry.RunAsync(ct => LookAsync(userId, ct), cancellationToken);

    private async Task<Result> LookAsync(Guid userId, CancellationToken cancellationToken)
    {
        var terms = await _terms.GetAsync(cancellationToken);
        if (!terms.IsOpen) return new Result(terms, null, Closed);

        var buyer = await _buyers.ReadAsync(userId, terms, cancellationToken);
        if (buyer is null)
        {
            // Either the account is gone or its marketplace row was never opened (06 §9.12).
            if (!await _buyers.IsUserPresentAsync(userId, cancellationToken)) return new Result(terms, null, null);
            await _accounts.EnsureAsync(userId, cancellationToken);
            buyer = await _buyers.ReadAsync(userId, terms, cancellationToken);
        }
        return new Result(terms, buyer, buyer?.User.IsSuspended == true ? Suspended : null);
    }

    public static readonly OrderRefusal Closed = new(SellingCodes.Closed);
    public static readonly OrderRefusal Suspended = new(TransactionErrorCodes.AccountSuspended);
    public static readonly OrderRefusal Busy = new(SellingCodes.Busy, RetryAfterSeconds: SellerEntry.BusyRetrySeconds);

    /// <summary>
    /// The database did not let the request through: it was the deadlock victim once too
    /// often, or somebody held a row for longer than a query waits (05 §12.5).
    /// </summary>
    public static bool IsBusy(Exception exception) =>
        SellerEntry.IsTimeout(exception) || DeadlockRetry.IsDeadlockVictim(exception);

    /// <param name="Buyer">Null when refused, or when the account is closed or deleted.</param>
    public sealed record Result(MarketplaceTerms Terms, BuyerStanding? Buyer, OrderRefusal? Refusal)
    {
        /// <summary>The answer when the request ends here; null when it goes on.</summary>
        public OrderAnswer<T>? Ended<T>() where T : class =>
            Refusal is not null ? OrderAnswer<T>.Refused(Refusal)
            : Buyer is null ? OrderAnswer<T>.Gone
            : null;
    }
}
