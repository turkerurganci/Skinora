using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Marketplace.Domain.Entities;

namespace Skinora.Marketplace.Infrastructure.Persistence;

/// <summary>T182 — 06 §3.32a.</summary>
public class MarketplaceListingNetworkConfiguration : IEntityTypeConfiguration<MarketplaceListingNetwork>
{
    public void Configure(EntityTypeBuilder<MarketplaceListingNetwork> builder)
    {
        builder.ToTable("MarketplaceListingNetworks");

        builder.HasKey(n => new { n.ListingId, n.Network });
        builder.Property(n => n.Network).HasMaxLength(20);
        builder.HasOne<MarketplaceListing>()
            .WithMany(l => l.Networks)
            .HasForeignKey(n => n.ListingId);
    }
}
