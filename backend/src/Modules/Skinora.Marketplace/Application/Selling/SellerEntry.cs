using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T190 — what every request of the "put on sale" page passes first (07 §13.1): the
/// marketplace is open and the account is neither closed nor suspended. While it is
/// closed nothing is written and Steam is not asked.
/// </summary>
public sealed class SellerEntry
{
    private readonly IMarketplaceTermsProvider _terms;
    private readonly IMarketplaceAccounts _accounts;
    private readonly ISellerConditions _conditions;

    public SellerEntry(IMarketplaceTermsProvider terms, IMarketplaceAccounts accounts, ISellerConditions conditions)
    {
        _terms = terms;
        _accounts = accounts;
        _conditions = conditions;
    }

    public async Task<Result> EnterAsync(Guid userId, CancellationToken cancellationToken)
    {
        var terms = await _terms.GetAsync(cancellationToken);
        if (!terms.IsOpen)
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
            seller?.User.IsSuspended == true ? new SellerBlocker(TransactionErrorCodes.AccountSuspended) : null);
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
