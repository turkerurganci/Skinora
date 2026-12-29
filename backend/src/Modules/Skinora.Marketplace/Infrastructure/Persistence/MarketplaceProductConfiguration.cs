using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Marketplace.Domain.Entities;

namespace Skinora.Marketplace.Infrastructure.Persistence;

/// <summary>T182 — 06 §3.31.</summary>
public class MarketplaceProductConfiguration : IEntityTypeConfiguration<MarketplaceProduct>
{
    public void Configure(EntityTypeBuilder<MarketplaceProduct> builder)
    {
        builder.ToTable("MarketplaceProducts");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.MarketHashName).IsRequired().HasMaxLength(200);
        builder.Property(p => p.Slug).IsRequired().HasMaxLength(220);
        builder.Property(p => p.Category).HasMaxLength(20);
        builder.Property(p => p.Weapon).HasMaxLength(60);
        builder.Property(p => p.Exterior).HasMaxLength(20);
        builder.Property(p => p.Rarity).HasMaxLength(40);
        builder.Property(p => p.IconUrl).HasMaxLength(500);
        builder.Property(p => p.SteamPrice).HasPrecision(18, 6);

        builder.HasIndex(p => p.MarketHashName)
            .IsUnique()
            .HasDatabaseName("UQ_MarketplaceProducts_MarketHashName");
        builder.HasIndex(p => p.Slug)
            .IsUnique()
            .HasDatabaseName("UQ_MarketplaceProducts_Slug");
        builder.HasIndex(p => new { p.Category, p.Weapon })
            .HasDatabaseName("IX_MarketplaceProducts_Category_Weapon");
    }
}
