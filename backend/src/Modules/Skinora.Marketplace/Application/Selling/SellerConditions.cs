using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T190 — whether this seller may open listings, and what hides them (02 §24.2 "Kim
/// açabilir", 03 §13.2 step 2, 07 §13.5). Read from the database, uncached; also read
/// again under the account lock.
/// </summary>
public interface ISellerConditions
{
    /// <summary>Null when the account is closed or deleted, or has no marketplace row yet.</summary>
    Task<SellerState?> ReadAsync(Guid sellerId, MarketplaceTerms terms, CancellationToken cancellationToken);

    /// <summary>False when the account is closed or deleted.</summary>
    Task<bool> IsUserPresentAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>The seller's payout addresses that can be used, on any network (02 §12.3).</summary>
    Task<IReadOnlyList<PayoutAddress>> ReadAddressesAsync(Guid sellerId, CancellationToken cancellationToken);

    /// <summary>
    /// Whether Steam lets the account trade (02 §9.1a), and keeps the answer for the
    /// publication rule. ⚠ Asks Steam unless a clear answer is younger than a day; call
    /// it outside a database transaction, after everything that costs nothing.
    /// </summary>
    /// <returns>Null when the account may trade.</returns>
    Task<SellerBlocker?> CheckTradeAsync(SellerState seller, CancellationToken cancellationToken);
}

/// <summary>A reason that stops the whole request (07 §13.5).</summary>
public sealed record SellerBlocker(string Code, object? Details = null);

public sealed record PayoutAddress(BlockchainNetwork Network, string Address, DateTime? ChangedAt, bool IsSanctioned);

/// <param name="ReviewStatus">The seller review in force, if any.</param>
/// <param name="OpenListings">On sale, hidden, reserved or in review; one whose time has run out is not counted.</param>
/// <param name="UndeliveredOrders">Approved and not delivered yet.</param>
public sealed record SellerState(
    User User,
    MarketplaceAccount Account,
    bool IsFlagged,
    MarketplaceReviewStatus? ReviewStatus,
    int OpenListings,
    int UndeliveredOrders)
{
    public bool IsNew(MarketplaceTerms terms) => User.CreatedAt > terms.NewAccountSince;

    public int ListingLimit(MarketplaceTerms terms) => IsNew(terms) ? terms.ListingLimitNewAccount : terms.ListingLimit;

    public bool HasRoom(MarketplaceTerms terms) => OpenListings < ListingLimit(terms);

    /// <summary>Everything about the account itself; the listing limit and the networks are asked apart.</summary>
    public IEnumerable<SellerBlocker> AccountBlockers(MarketplaceTerms terms)
    {
        if (User.IsSuspended)
            yield return new SellerBlocker(TransactionErrorCodes.AccountSuspended);
        if (Account.SalesBannedUntil > terms.Now)
            yield return new SellerBlocker(SellingCodes.SalesBanned, new { bannedUntil = Account.SalesBannedUntil });
        if (Account.ActiveSellerReviewId is not null)
            yield return new SellerBlocker(ReviewStatus == MarketplaceReviewStatus.REJECTED
                ? SellingCodes.ReviewRejected
                : SellingCodes.UnderReview);
        if (!User.MobileAuthenticatorVerified)
            yield return new SellerBlocker(TransactionErrorCodes.MobileAuthenticatorRequired);
        if (IsFlagged)
            yield return new SellerBlocker(TransactionErrorCodes.AccountFlagged);
    }

    public SellerBlocker LimitBlocker(MarketplaceTerms terms) =>
        new(SellingCodes.ListingLimitReached, new { limit = ListingLimit(terms), current = OpenListings });
}

/// <inheritdoc cref="ISellerConditions"/>
public sealed class SellerConditions : ISellerConditions
{
    /// <summary>As long as Steam's own clean record is trusted (08 §2.2a).</summary>
    public static readonly TimeSpan ClearFor = TimeSpan.FromHours(24);

    /// <summary>As long as a buyer's "cannot trade" is kept (05 §12.9).</summary>
    public static readonly TimeSpan RestrictedFor = TimeSpan.FromMinutes(10);

    private readonly AppDbContext _db;
    private readonly IFlaggedAccountsQuery _flaggedAccounts;
    private readonly IWalletAddressValidator _addressValidator;
    private readonly IWalletSanctionsCheck _sanctions;
    private readonly ISteamTradeEligibilityChecker _trade;
    private readonly ListingsHiddenNotices _notices;
    private readonly TimeProvider _clock;

    public SellerConditions(
        AppDbContext db,
        IFlaggedAccountsQuery flaggedAccounts,
        IWalletAddressValidator addressValidator,
        IWalletSanctionsCheck sanctions,
        ISteamTradeEligibilityChecker trade,
        ListingsHiddenNotices notices,
        TimeProvider clock)
    {
        _db = db;
        _flaggedAccounts = flaggedAccounts;
        _addressValidator = addressValidator;
        _sanctions = sanctions;
        _trade = trade;
        _notices = notices;
        _clock = clock;
    }

    public async Task<SellerState?> ReadAsync(
        Guid sellerId, MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var flagged = _flaggedAccounts.FlaggedUserIds();
        // A deleted user is left out by the global filter.
        var row = await (
            from account in _db.Set<MarketplaceAccount>().AsNoTracking()
            join user in _db.Set<User>().AsNoTracking() on account.UserId equals user.Id
            where user.Id == sellerId && !user.IsDeactivated
            select new
            {
                User = user,
                Account = account,
                IsFlagged = flagged.Contains(user.Id),
                ReviewStatus = _db.Set<MarketplaceReview>()
                    .Where(r => r.Id == account.ActiveSellerReviewId)
                    .Select(r => (MarketplaceReviewStatus?)r.Status).FirstOrDefault(),
                OpenListings = _db.Set<MarketplaceListing>().Count(l => l.SellerId == user.Id
                    && l.Status != MarketplaceListingStatus.CLOSED
                    && !(l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt <= terms.Now)),
                // The publication rule's count (IListingPublication).
                UndeliveredOrders = _db.Set<Transaction>().Count(t => t.SellerId == user.Id
                    && t.Channel == TransactionChannel.MARKETPLACE
                    && (t.Status == TransactionStatus.SELLER_CONFIRMED || t.Status == TransactionStatus.PAYMENT_RECEIVED)),
            }).SingleOrDefaultAsync(cancellationToken);
        return row is null
            ? null
            : new SellerState(
                row.User, row.Account, row.IsFlagged, row.ReviewStatus, row.OpenListings, row.UndeliveredOrders);
    }

    public Task<bool> IsUserPresentAsync(Guid userId, CancellationToken cancellationToken) =>
        _db.Set<User>().AnyAsync(u => u.Id == userId && !u.IsDeactivated, cancellationToken);

    public async Task<IReadOnlyList<PayoutAddress>> ReadAddressesAsync(
        Guid sellerId, CancellationToken cancellationToken)
    {
        var rows = await _db.Set<UserWalletAddress>().AsNoTracking()
            .Where(w => w.UserId == sellerId && w.Type == WalletAddressType.PAYOUT)
            .Select(w => new { w.Network, w.Address, w.ChangedAt })
            .ToListAsync(cancellationToken);
        var usable = new List<PayoutAddress>();
        foreach (var row in rows.OrderBy(r => r.Network))
        {
            // The same two questions as when a P2P sale opens: a row can reach the table
            // past the profile page, and the sanctions list grows after an address is saved.
            var address = _addressValidator.Validate(row.Network, row.Address);
            if (!address.IsUsable) continue;
            var sanctions = await _sanctions.EvaluateAsync(row.Network, address.CanonicalAddress!, cancellationToken);
            usable.Add(new PayoutAddress(row.Network, address.CanonicalAddress!, row.ChangedAt, sanctions.IsMatch));
        }
        return usable;
    }

    public async Task<SellerBlocker?> CheckTradeAsync(SellerState seller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(seller);
        var now = _clock.GetUtcNow().UtcDateTime;
        var age = now - seller.Account.TradeEligibilityCheckedAt;
        if (seller.Account.TradeEligibility == TradeEligibilitySnapshot.ELIGIBLE && age < ClearFor)
            return null;
        // Only a restricted account is spared here: the waiting time of a new one costs no read.
        if (seller.Account.TradeEligibility == TradeEligibilitySnapshot.NOT_ELIGIBLE && age < RestrictedFor
            && seller.User.SteamAccountCreatedAt?.AddDays(SteamTradeEligibilityChecker.SteamTradeEligibilityWaitDays)
                <= seller.Account.TradeEligibilityCheckedAt)
            return new SellerBlocker(TransactionErrorCodes.SteamAccountLimited);

        var result = await _trade.EvaluateAsync(seller.User, cancellationToken);
        // Not knowing changes nothing: what was last known stays for the listings on sale.
        if (result.Status == SteamTradeEligibilityStatus.Unknown)
            return new SellerBlocker(TransactionErrorCodes.SteamUnavailable);

        var snapshot = result.Status == SteamTradeEligibilityStatus.Eligible
            ? TradeEligibilitySnapshot.ELIGIBLE
            : TradeEligibilitySnapshot.NOT_ELIGIBLE;
        await KeepAsync(seller.User.Id, snapshot, now, cancellationToken);
        return result.Status switch
        {
            SteamTradeEligibilityStatus.Limited => new SellerBlocker(TransactionErrorCodes.SteamAccountLimited),
            SteamTradeEligibilityStatus.TooNew => new SellerBlocker(
                TransactionErrorCodes.SteamAccountTooNew, new { remainingDays = result.RemainingDays }),
            _ => null,
        };
    }

    /// <summary>Stores the answer; the one that takes "may trade" away also tells the seller (05 §12.12).</summary>
    private Task KeepAsync(
        Guid sellerId, TradeEligibilitySnapshot snapshot, DateTime now, CancellationToken cancellationToken) =>
        DeadlockRetry.RunAsync(async token =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(token);
            // The first statement of the transaction takes the account row, so of two checks
            // at once only one sees it change.
            var account = _db.Set<MarketplaceAccount>().Where(a => a.UserId == sellerId);
            var isLost = snapshot == TradeEligibilitySnapshot.NOT_ELIGIBLE
                && await account.Where(a => a.TradeEligibility == TradeEligibilitySnapshot.ELIGIBLE)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.TradeEligibility, snapshot), token) == 1;
            await account.ExecuteUpdateAsync(s => s
                .SetProperty(a => a.TradeEligibility, snapshot)
                .SetProperty(a => a.TradeEligibilityCheckedAt, now)
                .SetProperty(a => a.UpdatedAt, now), token);
            if (isLost)
            {
                await _notices.AnnounceAsync(
                    sellerId, MarketplaceListingsHiddenReason.ACCOUNT_CONDITION, null, now, token);
                await _db.SaveChangesAsync(token);
            }
            await transaction.CommitAsync(token);
            return true;
        }, cancellationToken, _db.ChangeTracker.Clear);
}
