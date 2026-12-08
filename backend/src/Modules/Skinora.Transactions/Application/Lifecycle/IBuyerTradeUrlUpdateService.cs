namespace Skinora.Transactions.Application.Lifecycle;

/// <summary>
/// T172g — orchestrates <c>PUT /transactions/:id/buyer-trade-url</c>
/// (07 §7.6c, kabul kriteri 7): the buyer replaces the trade link stored at
/// acceptance after Steam started rejecting it (the buyer regenerated it).
/// </summary>
/// <remarks>
/// The platform reads the buyer's trade-offer partner inventory with the token
/// in this link, and the seller's delivery link is generated from the same
/// column (08 §2.4), so one write repairs both. Validation is the acceptance
/// path's (07 §7.6 md.2–md.3): the same parser, the same ownership rule and the
/// same Mobile Authenticator probe.
/// </remarks>
public interface IBuyerTradeUrlUpdateService
{
    Task<UpdateBuyerTradeUrlOutcome> UpdateAsync(
        Guid buyerId,
        Guid transactionId,
        UpdateBuyerTradeUrlRequest request,
        CancellationToken cancellationToken);
}
