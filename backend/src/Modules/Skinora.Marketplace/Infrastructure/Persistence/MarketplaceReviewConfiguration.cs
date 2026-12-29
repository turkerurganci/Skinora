using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Infrastructure.Persistence;

/// <summary>T182 — 06 §3.35.</summary>
/// <remarks>
/// SQL Server accepts a row whose CHECK evaluates to UNKNOWN, so every condition
/// on a nullable column is written with an explicit IS [NOT] NULL.
/// </remarks>
public class MarketplaceReviewConfiguration : IEntityTypeConfiguration<MarketplaceReview>
{
    public void Configure(EntityTypeBuilder<MarketplaceReview> builder)
    {
        builder.ToTable("MarketplaceReviews", t =>
        {
            t.HasCheckConstraint("CK_MarketplaceReviews_Reasons",
                "[Reasons] > 0");
            // A decision has a time and an admin.
            t.HasCheckConstraint("CK_MarketplaceReviews_Decided",
                "[Status] NOT IN ('APPROVED', 'REJECTED') " +
                "OR ([DecidedAt] IS NOT NULL AND [DecidedByAdminId] IS NOT NULL)");
            // A rejection has a reason.
            t.HasCheckConstraint("CK_MarketplaceReviews_DecisionNote",
                "[Status] <> 'REJECTED' OR [DecisionNote] IS NOT NULL");
        });

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Reasons).HasConversion<int>();
        builder.Property(r => r.Status).HasMaxLength(20);
        builder.Property(r => r.PriceAtOpen).HasPrecision(18, 6);
        builder.Property(r => r.SteamPriceAtOpen).HasPrecision(18, 6);
        builder.Property(r => r.VolumeAmountAtOpen).HasPrecision(18, 6);
        builder.Property(r => r.DecisionNote).HasMaxLength(500);

        builder.HasOne<User>().WithMany().HasForeignKey(r => r.SellerId);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.DecidedByAdminId);
        builder.HasOne<MarketplaceListing>().WithMany().HasForeignKey(r => r.ListingId);

        // One pending review per listing, and one per seller.
        builder.HasIndex(r => r.ListingId)
            .IsUnique()
            .HasFilter("[Status] = 'PENDING' AND [ListingId] IS NOT NULL")
            .HasDatabaseName("UQ_MarketplaceReviews_ListingId_Pending");
        builder.HasIndex(r => r.SellerId)
            .IsUnique()
            .HasFilter("[Status] = 'PENDING' AND [ListingId] IS NULL")
            .HasDatabaseName("UQ_MarketplaceReviews_SellerId_Pending");
    }
}
