using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Infrastructure.Persistence;

/// <summary>T182 — 06 §3.30.</summary>
public class MarketplaceAccountConfiguration : IEntityTypeConfiguration<MarketplaceAccount>
{
    public void Configure(EntityTypeBuilder<MarketplaceAccount> builder)
    {
        builder.ToTable("MarketplaceAccounts");

        builder.HasKey(a => a.UserId);
        builder.Property(a => a.UserId).ValueGeneratedNever();
        builder.Property(a => a.PublicId).ValueGeneratedNever();
        builder.Property(a => a.IsSelling).HasDefaultValue(true);
        builder.Property(a => a.TradeEligibility)
            .HasMaxLength(20)
            .HasDefaultValue(TradeEligibilitySnapshot.UNKNOWN);
        builder.Property(a => a.ApprovalSampleCount).HasDefaultValue(0);
        builder.Property(a => a.DeliverySampleCount).HasDefaultValue(0);
        builder.Property(a => a.DeliveryRate).HasPrecision(5, 4);
        builder.Property(a => a.CompletedSaleCount).HasDefaultValue(0);

        builder.HasOne<User>().WithOne().HasForeignKey<MarketplaceAccount>(a => a.UserId);
        builder.HasOne<MarketplaceReview>().WithMany().HasForeignKey(a => a.ActiveSellerReviewId);

        builder.HasIndex(a => a.PublicId)
            .IsUnique()
            .HasDatabaseName("UQ_MarketplaceAccounts_PublicId");

        // The background scan's order.
        builder.HasIndex(a => a.InventoryReadAt)
            .HasDatabaseName("IX_MarketplaceAccounts_InventoryReadAt");
    }
}
