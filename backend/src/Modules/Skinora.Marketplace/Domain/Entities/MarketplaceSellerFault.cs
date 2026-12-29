using Skinora.Shared.Domain;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Domain.Entities;

/// <summary>T182 — one event counted towards the sales ban (06 §3.36). Append-only.</summary>
public class MarketplaceSellerFault : BaseEntity, IAppendOnly
{
    public Guid SellerId { get; set; }
    public Guid BuyerId { get; set; }

    /// <summary>Unique: an order produces at most one event.</summary>
    public Guid OrderId { get; set; }
    public MarketplaceSellerFaultKind Kind { get; set; }

    /// <summary>Set for the two kinds counted once per period (<c>NO_RESPONSE</c>, <c>INVENTORY_PRIVATE</c>).</summary>
    public Guid? PeriodId { get; set; }
    public DateTime OccurredAt { get; set; }
}
