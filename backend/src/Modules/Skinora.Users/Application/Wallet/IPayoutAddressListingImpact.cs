using Skinora.Shared.Enums;

namespace Skinora.Users.Application.Wallet;

/// <summary>
/// T191 — what a new payout address does to the seller's marketplace listings (07 §13.9,
/// U3). Implemented by the marketplace, which this module may not reference.
/// </summary>
public interface IPayoutAddressListingImpact
{
    /// <summary>The open listings that cannot be sold on this network until the address may be used (02 §12.3).</summary>
    /// <returns>
    /// Null when there is nothing to say: no open listing, the marketplace is closed, or the
    /// count did not come in a short time. Never throws for a fault: the address is saved already.
    /// </returns>
    Task<int?> CountAsync(Guid userId, BlockchainNetwork network, CancellationToken cancellationToken);
}
