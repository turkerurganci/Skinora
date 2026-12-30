using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Shared.Events;

/// <summary>
/// T183 — an order closed before approval (05 §12.3.2). Published on every close.
/// Told to the buyer as <c>MARKET_ORDER_CLOSED</c>, except when the buyer withdrew.
/// The seller is deliberately not on the event: the buyer-facing text never says
/// which account condition of the seller closed the order (07 §13.7).
/// </summary>
/// <param name="EventId">Outbox / idempotency identity; one id per event, reused on redelivery.</param>
/// <param name="OrderId">The marketplace order; notification target (07 §13.9 N1).</param>
/// <param name="BuyerId">Recipient: the buyer's user id.</param>
/// <param name="ItemName">The product's Steam market name (<c>MarketHashName</c>), never the item's name tag: a name tag is free text its owner can use to give out contact details.</param>
/// <param name="CloseReason">The stored reason, unfiltered; the consumer turns it into the buyer-facing text.</param>
/// <param name="RestrictedParty">Set with <c>ACCOUNT_RESTRICTED</c>. Decides whether the buyer reads about their own account or the generic text; <c>null</c> counts as the seller.</param>
/// <param name="BuyerBlockDetail">The closed-list detail code of <c>BUYER_SIDE_BLOCK</c> (07 §13.7), which belongs to the buyer. Leave <c>null</c> for every other reason: a seller-side detail must not travel towards the buyer.</param>
/// <param name="AdminNote">The staff note of <c>ADMIN_CANCELLED</c>, shown to the buyer as written.</param>
/// <param name="NextOfferPrice">Price (USDT) of the next offer for the same product, or <c>null</c>. Only the price: the offer's seller is not named. Leave <c>null</c> when the buyer is banned (03 §13.16).</param>
/// <param name="OccurredAt">UTC time of the state change.</param>
public record MarketplaceOrderClosedEvent(
    Guid EventId,
    Guid OrderId,
    Guid BuyerId,
    string ItemName,
    MarketplaceOrderCloseReason CloseReason,
    MarketplaceRestrictedParty? RestrictedParty,
    string? BuyerBlockDetail,
    string? AdminNote,
    decimal? NextOfferPrice,
    DateTime OccurredAt) : IDomainEvent;
