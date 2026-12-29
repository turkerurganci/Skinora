using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Infrastructure.Persistence;

/// <summary>T182 — 06 §3.36.</summary>
public class MarketplaceSellerFaultConfiguration : IEntityTypeConfiguration<MarketplaceSellerFault>
{
    public void Configure(EntityTypeBuilder<MarketplaceSellerFault> builder)
    {
        builder.ToTable("MarketplaceSellerFaults");

        builder.HasKey(f => f.Id);
        builder.Property(f => f.Kind).HasMaxLength(30);

        builder.HasOne<User>().WithMany().HasForeignKey(f => f.SellerId);
        builder.HasOne<User>().WithMany().HasForeignKey(f => f.BuyerId);
        builder.HasOne<MarketplaceOrder>().WithOne().HasForeignKey<MarketplaceSellerFault>(f => f.OrderId);

        builder.HasIndex(f => f.OrderId)
            .IsUnique()
            .HasDatabaseName("UQ_MarketplaceSellerFaults_OrderId");

        // A period counts once (06 §3.36).
        builder.HasIndex(f => new { f.SellerId, f.PeriodId })
            .IsUnique()
            .HasFilter("[PeriodId] IS NOT NULL")
            .HasDatabaseName("UQ_MarketplaceSellerFaults_SellerId_PeriodId");
        builder.HasIndex(f => new { f.SellerId, f.OccurredAt })
            .HasDatabaseName("IX_MarketplaceSellerFaults_SellerId_OccurredAt");
    }
}
