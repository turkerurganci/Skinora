using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;

namespace Skinora.Notifications.Tests.TestSupport;

/// <summary>
/// T183 — one event per branch of the marketplace consumers. Linked into
/// Skinora.API.Tests, so the unit and the end-to-end tests see the same set.
/// </summary>
/// <remarks>
/// The order-closed samples are over-filled on purpose: fields that belong to
/// another reason carry <see cref="Forbidden"/> markers, which must not reach the
/// buyer whatever a publisher puts there.
/// </remarks>
public static class MarketplaceEventSamples
{
    public const string ItemName = "AK-47 | Redline (Field-Tested)";
    public const string StaffNote = "Fiyat <çok> yüksek & hatalı";
    public const string LeakedDetail = "LEAK-DETAIL-SALES-BAN";
    public const string LeakedNote = "LEAK-NOTE-SELLER-FLAGGED";

    public static readonly string[] Forbidden = [LeakedDetail, LeakedNote];

    public static readonly Guid TransactionId = Guid.Parse("7d0c5c26-6a0a-4b7e-9d2e-1f0c6a5b4d01");
    private static readonly DateTime At = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    /// <param name="Name">Readable, unique case name.</param>
    /// <param name="Event">The event.</param>
    /// <param name="UserType">What the seller or buyer gets; null = nothing.</param>
    /// <param name="AdminType">What every admin gets; null = nothing.</param>
    /// <param name="BeforeApproval">The order has no approval yet: identities are hidden.</param>
    public sealed record Sample(
        string Name,
        IDomainEvent Event,
        NotificationType? UserType,
        NotificationType? AdminType,
        bool BeforeApproval,
        bool ToBuyer);

    public static IReadOnlyList<Sample> All(Guid sellerId, Guid buyerId, string itemName = ItemName, string note = StaffNote)
    {
        var samples = new List<Sample>
        {
            Seller("order-created", new MarketplaceOrderCreatedEvent(Guid.NewGuid(), Guid.NewGuid(), sellerId, itemName, 30, At),
                NotificationType.MARKET_ORDER_RECEIVED),
            Seller("approval-reminder", new MarketplaceOrderApprovalReminderEvent(Guid.NewGuid(), Guid.NewGuid(), sellerId, itemName, 15, At),
                NotificationType.MARKET_ORDER_APPROVAL_REMINDER),
            Buyer("order-converted", new MarketplaceOrderConvertedEvent(Guid.NewGuid(), Guid.NewGuid(), buyerId, itemName, 60, At),
                NotificationType.MARKET_ORDER_APPROVED) with { BeforeApproval = false },
            Seller("listing-expiring", new MarketplaceListingExpiringEvent(Guid.NewGuid(), sellerId, 4, 3, At),
                NotificationType.MARKET_LISTING_EXPIRING),
            Seller("payout-queued", new MarketplacePayoutQueuedEvent(Guid.NewGuid(), Guid.NewGuid(), sellerId, itemName, At),
                NotificationType.MARKET_PAYOUT_QUEUED) with { BeforeApproval = false },
        };

        foreach (var reason in Enum.GetValues<MarketplaceOrderCloseReason>())
        {
            if (reason == MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED)
            {
                foreach (var party in Enum.GetValues<MarketplaceRestrictedParty>())
                    samples.Add(Closed($"closed-{reason}-{party}", reason, party));
                samples.Add(Closed($"closed-{reason}-unset", reason, null));
            }
            else
            {
                samples.Add(Closed($"closed-{reason}", reason, null));
            }
        }

        foreach (var detail in new[]
                 { "BUYER_TRADE_URL_INVALID", "MOBILE_AUTHENTICATOR_REQUIRED", "STEAM_ACCOUNT_LIMITED", "STEAM_ACCOUNT_TOO_NEW" })
        {
            samples.Add(Buyer($"closed-buyer-{detail}", new MarketplaceOrderClosedEvent(
                Guid.NewGuid(), Guid.NewGuid(), buyerId, itemName, MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK,
                null, detail, null, 41.5m, At), NotificationType.MARKET_ORDER_CLOSED));
        }

        samples.Add(Closed("closed-unknown-reason", (MarketplaceOrderCloseReason)999, null));

        foreach (var reason in Enum.GetValues<MarketplaceListingsHiddenReason>())
            samples.Add(Hidden($"hidden-{reason}", reason, null));
        samples.Add(Hidden("hidden-SALES_BAN-until", MarketplaceListingsHiddenReason.SALES_BAN, At.AddDays(1)));
        samples.Add(Hidden("hidden-unknown-reason", (MarketplaceListingsHiddenReason)999, null) with { UserType = null });

        const MarketplaceReviewReason all = MarketplaceReviewReason.PRICE_ABOVE | MarketplaceReviewReason.PRICE_BELOW
            | MarketplaceReviewReason.DORMANT_ACCOUNT | MarketplaceReviewReason.PREVIOUSLY_REMOVED
            | MarketplaceReviewReason.HIGH_VOLUME;
        samples.Add(Seller("review-opened-listing", new MarketplaceReviewOpenedEvent(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), sellerId, itemName, all, At),
            NotificationType.MARKET_LISTING_IN_REVIEW) with
        { AdminType = NotificationType.ADMIN_MARKET_REVIEW_PENDING });
        samples.Add(Seller("review-opened-dormant", new MarketplaceReviewOpenedEvent(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), sellerId, itemName, MarketplaceReviewReason.DORMANT_ACCOUNT, At),
            NotificationType.MARKET_LISTING_IN_REVIEW) with
        { AdminType = NotificationType.ADMIN_MARKET_REVIEW_PENDING });
        samples.Add(Admin("review-opened-seller", new MarketplaceReviewOpenedEvent(
                Guid.NewGuid(), Guid.NewGuid(), null, sellerId, null, MarketplaceReviewReason.HIGH_VOLUME, At),
            NotificationType.ADMIN_MARKET_REVIEW_PENDING));

        samples.Add(Resolved("listing-approved", MarketplaceReviewOutcome.LISTING_APPROVED, LeakedNote, NotificationType.MARKET_LISTING_APPROVED));
        samples.Add(Resolved("listing-rejected", MarketplaceReviewOutcome.LISTING_REJECTED, note, NotificationType.MARKET_LISTING_REJECTED));
        samples.Add(Resolved("listing-removed", MarketplaceReviewOutcome.LISTING_REMOVED, note, NotificationType.MARKET_LISTING_REMOVED));
        samples.Add(Resolved("listing-removed-no-note", MarketplaceReviewOutcome.LISTING_REMOVED, null, NotificationType.MARKET_LISTING_REMOVED));
        samples.Add(Resolved("seller-approved", MarketplaceReviewOutcome.SELLER_APPROVED, LeakedNote, NotificationType.MARKET_SELLER_REVIEW_APPROVED));
        samples.Add(Resolved("seller-rejected", MarketplaceReviewOutcome.SELLER_REJECTED, LeakedNote, NotificationType.MARKET_SELLER_REVIEW_REJECTED));
        samples.Add(Resolved("unknown-outcome", (MarketplaceReviewOutcome)999, LeakedNote, null));

        foreach (var reason in Enum.GetValues<MarketplaceCapacityAlertReason>())
            samples.Add(Capacity($"capacity-{reason}", reason, null, null));
        foreach (var wait in Enum.GetValues<MarketplacePayoutWaitReason>())
            samples.Add(Capacity($"capacity-wait-{wait}", MarketplaceCapacityAlertReason.PAYOUT_WAITING_TOO_LONG, wait, TransactionId));
        samples.Add(Capacity("capacity-unknown-reason", (MarketplaceCapacityAlertReason)999, null, null));

        return samples;

        static Sample Seller(string name, IDomainEvent e, NotificationType? type) => new(name, e, type, null, true, false);
        static Sample Buyer(string name, IDomainEvent e, NotificationType? type) => new(name, e, type, null, true, true);
        static Sample Admin(string name, IDomainEvent e, NotificationType type) => new(name, e, null, type, true, false);

        Sample Closed(string name, MarketplaceOrderCloseReason reason, MarketplaceRestrictedParty? party) =>
            Buyer(name, new MarketplaceOrderClosedEvent(
                    Guid.NewGuid(), Guid.NewGuid(), buyerId, itemName, reason, party,
                    BuyerBlockDetail: LeakedDetail,
                    AdminNote: reason == MarketplaceOrderCloseReason.ADMIN_CANCELLED ? note : LeakedNote,
                    NextOfferPrice: 41.5m,
                    At),
                reason == MarketplaceOrderCloseReason.BUYER_WITHDREW ? null : NotificationType.MARKET_ORDER_CLOSED);

        Sample Hidden(string name, MarketplaceListingsHiddenReason reason, DateTime? until) =>
            Seller(name, new MarketplaceListingsHiddenEvent(Guid.NewGuid(), sellerId, reason, until, At),
                NotificationType.MARKET_LISTINGS_HIDDEN);

        Sample Resolved(string name, MarketplaceReviewOutcome outcome, string? n, NotificationType? type) =>
            Seller($"resolved-{name}", new MarketplaceReviewResolvedEvent(
                Guid.NewGuid(), sellerId, outcome,
                outcome is MarketplaceReviewOutcome.SELLER_APPROVED or MarketplaceReviewOutcome.SELLER_REJECTED ? null : itemName,
                n, At), type);

        Sample Capacity(string name, MarketplaceCapacityAlertReason reason, MarketplacePayoutWaitReason? wait, Guid? tx) =>
            Admin(name, new MarketplaceCapacityAlertEvent(
                Guid.NewGuid(), BlockchainNetwork.ETHEREUM, reason, wait, tx, At), NotificationType.ADMIN_MARKET_CAPACITY_ALERT);
    }
}
