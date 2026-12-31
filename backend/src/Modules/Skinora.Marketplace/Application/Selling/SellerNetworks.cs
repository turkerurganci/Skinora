using Skinora.Marketplace.Application.Listings;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>T190 — the seller's payout addresses against the networks open on the marketplace (03 §13.2 steps 2, 5).</summary>
public static class SellerNetworks
{
    /// <summary>Why this seller cannot sell on any of <paramref name="wanted"/>.</summary>
    /// <param name="wanted">
    /// The networks chosen in the request, which must all have an address
    /// (<paramref name="allNeedAddress"/>); otherwise every network open on the marketplace.
    /// </param>
    public static IEnumerable<SellerBlocker> Blockers(
        MarketplaceTerms terms, IReadOnlyList<PayoutAddress> addresses,
        IReadOnlyCollection<BlockchainNetwork> wanted, bool allNeedAddress)
    {
        ArgumentNullException.ThrowIfNull(terms);
        // Every address on an open network, chosen or not: it is the person who is sanctioned.
        var sanctioned = addresses.FirstOrDefault(
            a => a.IsSanctioned && terms.Networks.Any(n => n.Network == a.Network));
        if (sanctioned is not null)
            yield return new SellerBlocker(
                TransactionErrorCodes.SanctionsMatch, new { network = sanctioned.Network.ToString() });

        var missing = wanted.Where(n => addresses.All(a => a.Network != n)).ToList();
        if (missing.Count > 0 && (allNeedAddress || missing.Count == wanted.Count))
        {
            yield return new SellerBlocker(
                TransactionErrorCodes.SellerWalletAddressMissing,
                new { networks = missing.Select(n => n.ToString()).ToList() });
        }
        else
        {
            // One usable address is enough; the other network joins when its wait ends.
            var chosen = addresses.Where(a => wanted.Contains(a.Network)).ToList();
            if (chosen.Count > 0 && chosen.All(a => IsWaiting(a, terms)))
            {
                var first = chosen.MinBy(a => AvailableAt(a, terms))!;
                yield return new SellerBlocker(
                    TransactionErrorCodes.PayoutAddressCooldownActive,
                    new { network = first.Network.ToString(), availableAt = AvailableAt(first, terms) });
            }
        }

        if (!terms.Networks.Any(n => n.HasRoom))
            yield return new SellerBlocker(SellingCodes.Congested);
    }

    /// <summary>The publication rule's condition (<see cref="IListingPublication"/>), turned around.</summary>
    public static bool IsWaiting(PayoutAddress address, MarketplaceTerms terms) =>
        address.ChangedAt > terms.PayoutAddressUsableSince;

    public static DateTime? AvailableAt(PayoutAddress address, MarketplaceTerms terms) =>
        IsWaiting(address, terms) ? address.ChangedAt + (terms.Now - terms.PayoutAddressUsableSince) : null;
}

/// <summary>
/// T190 — why a listing that is open is not on sale (07 §13.6). The same conditions as
/// <see cref="IListingPublication"/>, told apart: that rule decides, this one explains.
/// </summary>
public static class HiddenReasons
{
    public const string NoResponse = "NO_RESPONSE";
    public const string InventoryPrivate = "INVENTORY_PRIVATE";
    public const string OrderLimit = "ORDER_LIMIT";
    public const string SalesBan = "SALES_BAN";
    public const string AccountCondition = "ACCOUNT_CONDITION";
    public const string Congested = "CONGESTED";

    /// <summary>
    /// Nothing about the seller or the networks is wrong: the item is in another sale. No
    /// flow leaves a listing so; the answer must not say "hidden" without a reason.
    /// </summary>
    public const string ItemInSale = "ITEM_IN_SALE";

    /// <summary>The seller lifts these (MK18); every other reason ends by itself or with MK17.</summary>
    public static readonly IReadOnlyList<string> Reopenable = [NoResponse, InventoryPrivate];

    /// <param name="accepted">The networks the listing accepts.</param>
    public static IReadOnlyList<string> Of(
        SellerState seller, IReadOnlyList<PayoutAddress> addresses,
        decimal price, IReadOnlyCollection<BlockchainNetwork> accepted, MarketplaceTerms terms)
    {
        var reasons = OfSeller(seller, terms).ToList();
        if (OfListing(addresses, price, accepted, terms) is { } network) reasons.Add(network);
        return reasons;
    }

    /// <summary>What hides every listing of the seller.</summary>
    public static IReadOnlyList<string> OfSeller(SellerState seller, MarketplaceTerms terms)
    {
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(terms);
        var reasons = new List<string>();
        var account = seller.Account;
        if (!terms.IsOpen) reasons.Add(SellingCodes.Closed);
        if (account.NoResponseSince is not null) reasons.Add(NoResponse);
        if (account.InventoryPrivateSince is not null) reasons.Add(InventoryPrivate);
        if (!account.IsSelling) reasons.Add("NOT_SELLING");
        var limit = seller.IsNew(terms) ? terms.SellerOrderLimitNewAccount : terms.SellerOrderLimit;
        if (seller.UndeliveredOrders >= limit) reasons.Add(OrderLimit);
        if (account.SalesBannedUntil > terms.Now) reasons.Add(SalesBan);
        if (account.ActiveSellerReviewId is not null)
            reasons.Add(seller.ReviewStatus == MarketplaceReviewStatus.REJECTED ? "SELLER_REVIEW_REJECTED" : "SELLER_REVIEW");
        if (MissingConditions(seller, terms.Now).Count > 0) reasons.Add(AccountCondition);
        return reasons;
    }

    /// <summary>What is behind <see cref="AccountCondition"/>, in the codes of 07 §13.5.</summary>
    public static IReadOnlyList<string> MissingConditions(SellerState seller, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(seller);
        var (user, account) = (seller.User, seller.Account);
        var missing = new List<string>();
        if (user.IsSuspended) missing.Add(TransactionErrorCodes.AccountSuspended);
        if (!user.MobileAuthenticatorVerified) missing.Add(TransactionErrorCodes.MobileAuthenticatorRequired);
        if (seller.IsFlagged) missing.Add(TransactionErrorCodes.AccountFlagged);
        if (account.TradeEligibility == TradeEligibilitySnapshot.UNKNOWN)
            missing.Add(TransactionErrorCodes.SteamUnavailable);
        else if (account.TradeEligibility != TradeEligibilitySnapshot.ELIGIBLE)
            missing.Add(
                user.SteamAccountCreatedAt?.AddDays(SteamTradeEligibilityChecker.SteamTradeEligibilityWaitDays) > nowUtc
                    ? TransactionErrorCodes.SteamAccountTooNew
                    : TransactionErrorCodes.SteamAccountLimited);
        return missing;
    }

    /// <summary>Null when one network is enough to sell on; otherwise what is nearest to being over.</summary>
    public static string? OfListing(
        IReadOnlyList<PayoutAddress> addresses, decimal price,
        IReadOnlyCollection<BlockchainNetwork> accepted, MarketplaceTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var possible = (
            from network in terms.Networks
            join address in addresses on network.Network equals address.Network
            where accepted.Contains(network.Network) && price >= network.MinPrice
            select new { network.HasRoom, IsWaiting = SellerNetworks.IsWaiting(address, terms) }).ToList();
        if (possible.Any(n => n.HasRoom && !n.IsWaiting)) return null;
        if (possible.Any(n => !n.IsWaiting)) return Congested;
        return possible.Count > 0 ? "PAYOUT_ADDRESS_COOLDOWN" : "NO_SELLABLE_NETWORK";
    }
}
