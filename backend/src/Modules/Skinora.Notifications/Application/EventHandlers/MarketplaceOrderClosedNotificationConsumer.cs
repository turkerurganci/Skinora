using System.Globalization;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Notifications.Application.Templates;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// T183 (⚠ GÜVENLİK) — tells the buyer why their order closed before approval, with the
/// filtering of 07 §13.7 "Kapanış kodları". Every reason that comes from the seller's
/// account state gives the same text, so a restriction cannot be told apart from an
/// ordinary limit.
/// </summary>
public sealed class MarketplaceOrderClosedNotificationConsumer
    : NotificationConsumerBase<MarketplaceOrderClosedEvent>
{
    public MarketplaceOrderClosedNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        ILogger<MarketplaceOrderClosedNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, logger)
    {
    }

    protected override string ConsumerName => "notifications.market-order-closed";

    protected override Task<IReadOnlyCollection<NotificationRequest>> BuildRequestsAsync(
        MarketplaceOrderClosedEvent domainEvent,
        CancellationToken cancellationToken)
    {
        // The buyer closed it themselves; nothing to tell (03 §12.4).
        if (domainEvent.CloseReason == MarketplaceOrderCloseReason.BUYER_WITHDREW)
            return Task.FromResult<IReadOnlyCollection<NotificationRequest>>([]);

        return Task.FromResult<IReadOnlyCollection<NotificationRequest>>(
        [
            new NotificationRequest
            {
                UserId = domainEvent.BuyerId,
                Type = NotificationType.MARKET_ORDER_CLOSED,
                MarketplaceOrderId = domainEvent.OrderId,
                Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ItemName"] = domainEvent.ItemName,
                },
                Phrases = new Dictionary<string, IReadOnlyList<NotificationPhrase>>(StringComparer.Ordinal)
                {
                    ["Reason"] = BuildReason(domainEvent),
                },
            },
        ]);
    }

    private static List<NotificationPhrase> BuildReason(MarketplaceOrderClosedEvent domainEvent)
    {
        var buyerSide = domainEvent.CloseReason == MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED
            && domainEvent.RestrictedParty is MarketplaceRestrictedParty.BUYER or MarketplaceRestrictedParty.BOTH;

        var phrases = new List<NotificationPhrase>
        {
            new(domainEvent.CloseReason switch
            {
                MarketplaceOrderCloseReason.SELLER_NO_RESPONSE => "OrderClosed_SellerNoResponse",
                MarketplaceOrderCloseReason.SELLER_REJECTED => "OrderClosed_SellerRejected",
                MarketplaceOrderCloseReason.SELLER_SIDE_BLOCK
                    or MarketplaceOrderCloseReason.SELLER_INVENTORY_PRIVATE => "OrderClosed_SellerCannotComplete",
                MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED when buyerSide => "OrderClosed_OwnAccountRestricted",
                MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED
                    or MarketplaceOrderCloseReason.SELLER_LIMIT_REACHED
                    or MarketplaceOrderCloseReason.SELLER_SALES_BAN
                    or MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW => "OrderClosed_SellerUnavailable",
                MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK => BuyerBlockKey(domainEvent.BuyerBlockDetail),
                MarketplaceOrderCloseReason.STEAM_UNAVAILABLE => "OrderClosed_SteamUnavailable",
                MarketplaceOrderCloseReason.MARKETPLACE_CLOSED => "OrderClosed_MarketplaceClosed",
                MarketplaceOrderCloseReason.ADMIN_CANCELLED => "OrderClosed_AdminCancelled",
                _ => "OrderClosed_Other",
            }),
        };

        // Read only where it belongs, whatever the publisher filled in.
        if (domainEvent.CloseReason == MarketplaceOrderCloseReason.ADMIN_CANCELLED
            && !string.IsNullOrWhiteSpace(domainEvent.AdminNote))
        {
            phrases.Add(new NotificationPhrase("StaffNote", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Note"] = domainEvent.AdminNote,
            }));
        }

        if (domainEvent.NextOfferPrice is { } price && CanOfferNext(domainEvent.CloseReason, buyerSide))
        {
            phrases.Add(new NotificationPhrase("OrderClosed_NextOffer", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Price"] = price.ToString("0.00", CultureInfo.InvariantCulture),
            }));
        }

        return phrases;
    }

    // 07 §13.7 "nextOffer": seller-side closes and Steam not answering; never when
    // the obstacle is the buyer's own.
    private static bool CanOfferNext(MarketplaceOrderCloseReason reason, bool buyerSide) => reason switch
    {
        MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED => !buyerSide,
        MarketplaceOrderCloseReason.SELLER_NO_RESPONSE
            or MarketplaceOrderCloseReason.SELLER_REJECTED
            or MarketplaceOrderCloseReason.SELLER_SIDE_BLOCK
            or MarketplaceOrderCloseReason.SELLER_INVENTORY_PRIVATE
            or MarketplaceOrderCloseReason.SELLER_LIMIT_REACHED
            or MarketplaceOrderCloseReason.SELLER_SALES_BAN
            or MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW
            or MarketplaceOrderCloseReason.STEAM_UNAVAILABLE => true,
        _ => false,
    };

    private static string BuyerBlockKey(string? detail) => detail switch
    {
        "BUYER_TRADE_URL_INVALID" => "OrderClosed_BuyerTradeUrlInvalid",
        "MOBILE_AUTHENTICATOR_REQUIRED" => "OrderClosed_BuyerMobileAuthenticator",
        "STEAM_ACCOUNT_LIMITED" => "OrderClosed_BuyerAccountLimited",
        "STEAM_ACCOUNT_TOO_NEW" => "OrderClosed_BuyerAccountTooNew",
        _ => "OrderClosed_BuyerSideBlock",
    };
}
