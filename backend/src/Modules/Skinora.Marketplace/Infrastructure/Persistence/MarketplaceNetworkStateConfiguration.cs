using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Infrastructure.Persistence;

/// <summary>T182 — 06 §3.34.</summary>
public class MarketplaceNetworkStateConfiguration : IEntityTypeConfiguration<MarketplaceNetworkState>
{
    public void Configure(EntityTypeBuilder<MarketplaceNetworkState> builder)
    {
        builder.ToTable("MarketplaceNetworkStates");

        builder.HasKey(s => s.Network);
        builder.Property(s => s.Network)
            .HasMaxLength(20)
            .ValueGeneratedNever();
        builder.Property(s => s.PayoutWaitReason).HasMaxLength(30);

        // One row per network, always there: the lock is an UPDATE of the row.
        builder.HasData(Enum.GetValues<BlockchainNetwork>()
            .Select(n => new MarketplaceNetworkState { Network = n }));
    }
}
