using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Domain.Entities;

/// <summary>T182 — a network a listing accepts (06 §3.32a). No payment address is kept here (02 §24.4).</summary>
public class MarketplaceListingNetwork
{
    public Guid ListingId { get; set; }
    public BlockchainNetwork Network { get; set; }
}
