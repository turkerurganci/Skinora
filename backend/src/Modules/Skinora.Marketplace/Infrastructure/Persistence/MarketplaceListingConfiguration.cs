using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Steam;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Infrastructure.Persistence;

/// <summary>T182 — 06 §3.32.</summary>
/// <remarks>
/// SQL Server accepts a row whose CHECK evaluates to UNKNOWN, so every condition
/// on a nullable column is written with an explicit IS [NOT] NULL.
/// </remarks>
public class MarketplaceListingConfiguration : IEntityTypeConfiguration<MarketplaceListing>
{
    public void Configure(EntityTypeBuilder<MarketplaceListing> builder)
    {
        builder.ToTable("MarketplaceListings", t =>
        {
            // CLOSED ⇔ CloseReason and ClosedAt.
            t.HasCheckConstraint("CK_MarketplaceListings_Closed",
                "([Status] = 'CLOSED' AND [CloseReason] IS NOT NULL AND [ClosedAt] IS NOT NULL) " +
                "OR ([Status] <> 'CLOSED' AND [CloseReason] IS NULL AND [ClosedAt] IS NULL)");
            // RESERVED ⇔ ActiveOrderId.
            t.HasCheckConstraint("CK_MarketplaceListings_Reserved",
                "([Status] = 'RESERVED' AND [ActiveOrderId] IS NOT NULL) " +
                "OR ([Status] <> 'RESERVED' AND [ActiveOrderId] IS NULL)");
            // ACTIVE and RESERVED have an end.
            t.HasCheckConstraint("CK_MarketplaceListings_ExpiresAt",
                "[Status] NOT IN ('ACTIVE', 'RESERVED') OR [ExpiresAt] IS NOT NULL");
            t.HasCheckConstraint("CK_MarketplaceListings_Price",
                "[Price] > 0");
            t.HasCheckConstraint("CK_MarketplaceListings_WearValue",
                "[WearValue] >= 0 AND [WearValue] <= 1");
            // Closed by an admin → who and why.
            t.HasCheckConstraint("CK_MarketplaceListings_AdminClose",
                "[CloseReason] IS NULL OR [CloseReason] NOT IN ('ADMIN_REMOVED', 'REVIEW_REJECTED') " +
                "OR ([ClosedByAdminId] IS NOT NULL AND [CloseNote] IS NOT NULL)");
        });

        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.Status).HasMaxLength(20);
        builder.Property(l => l.CloseReason).HasMaxLength(40);
        builder.Property(l => l.PendingCloseReason).HasMaxLength(40);
        builder.Property(l => l.CloseNote).HasMaxLength(500);
        builder.Property(l => l.Price).HasPrecision(18, 6);
        builder.Property(l => l.ItemAssetId).IsRequired().HasMaxLength(20);
        builder.Property(l => l.ItemClassId).IsRequired().HasMaxLength(20);
        builder.Property(l => l.ItemInstanceId).HasMaxLength(20);
        builder.Property(l => l.ItemCertificate).IsRequired().HasMaxLength(ItemCertificateDecoder.MaxHexLength);
        builder.Property(l => l.ItemTraceKey).IsRequired().HasMaxLength(ItemTrace.MaxKeyLength);
        builder.Property(l => l.WearValue).HasPrecision(10, 9);
        builder.Property(l => l.PhaseName).HasMaxLength(30);
        builder.Property(l => l.Stickers).HasMaxLength(2000);
        builder.Property(l => l.PriceCheckedPrice).HasPrecision(18, 6);
        builder.Property(l => l.ApprovedPriceCeiling).HasPrecision(18, 6);
        builder.Property(l => l.ApprovedReasons)
            .HasConversion<int>()
            .HasDefaultValue((MarketplaceReviewReason)0);

        builder.HasOne<User>().WithMany().HasForeignKey(l => l.SellerId);
        builder.HasOne<User>().WithMany().HasForeignKey(l => l.ClosedByAdminId);
        builder.HasOne<MarketplaceProduct>().WithMany().HasForeignKey(l => l.ProductId);

        // ⚠ One open listing per item.
        builder.HasIndex(l => new { l.SellerId, l.ItemAssetId })
            .IsUnique()
            .HasFilter("[Status] <> 'CLOSED'")
            .HasDatabaseName("UQ_MarketplaceListings_SellerId_ItemAssetId_Open");

        // Product page, cheapest offer.
        builder.HasIndex(l => new { l.ProductId, l.Price })
            .HasFilter("[Status] = 'ACTIVE'")
            .HasDatabaseName("IX_MarketplaceListings_ProductId_Price_Active");
        builder.HasIndex(l => new { l.SellerId, l.Status })
            .HasDatabaseName("IX_MarketplaceListings_SellerId_Status");
        builder.HasIndex(l => l.ExpiresAt)
            .HasFilter("[Status] = 'ACTIVE'")
            .HasDatabaseName("IX_MarketplaceListings_ExpiresAt_Active");

        // "Removed before": the trace key is compared on the rows, it is too long to index.
        builder.HasIndex(l => new { l.SellerId, l.CloseReason })
            .HasFilter("[CloseReason] = 'ADMIN_REMOVED'")
            .HasDatabaseName("IX_MarketplaceListings_SellerId_CloseReason_AdminRemoved");
    }
}
