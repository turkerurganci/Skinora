using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Persistence.Converters;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Infrastructure.Persistence;

/// <summary>T182 — 06 §3.33.</summary>
/// <remarks>
/// SQL Server accepts a row whose CHECK evaluates to UNKNOWN, so every condition
/// on a nullable column is written with an explicit IS [NOT] NULL.
/// </remarks>
public class MarketplaceOrderConfiguration : IEntityTypeConfiguration<MarketplaceOrder>
{
    public void Configure(EntityTypeBuilder<MarketplaceOrder> builder)
    {
        builder.ToTable("MarketplaceOrders", t =>
        {
            // CLOSED ⇔ CloseReason and ClosedAt.
            t.HasCheckConstraint("CK_MarketplaceOrders_Closed",
                "([Status] = 'CLOSED' AND [CloseReason] IS NOT NULL AND [ClosedAt] IS NOT NULL) " +
                "OR ([Status] <> 'CLOSED' AND [CloseReason] IS NULL AND [ClosedAt] IS NULL)");
            // CONVERTED ⇔ ConvertedAt.
            t.HasCheckConstraint("CK_MarketplaceOrders_Converted",
                "([Status] = 'CONVERTED' AND [ConvertedAt] IS NOT NULL) " +
                "OR ([Status] <> 'CONVERTED' AND [ConvertedAt] IS NULL)");
            // ⚠ PARA — an order that can still be approved has both addresses and the trade link.
            t.HasCheckConstraint("CK_MarketplaceOrders_AwaitingSeller",
                "[Status] <> 'AWAITING_SELLER' " +
                "OR ([SellerPayoutAddress] IS NOT NULL AND [BuyerRefundAddress] IS NOT NULL AND [BuyerTradeUrl] IS NOT NULL)");
            // RestrictedParty ⇔ ACCOUNT_RESTRICTED.
            t.HasCheckConstraint("CK_MarketplaceOrders_RestrictedParty",
                "([RestrictedParty] IS NOT NULL AND [CloseReason] IS NOT NULL AND [CloseReason] = 'ACCOUNT_RESTRICTED') " +
                "OR ([RestrictedParty] IS NULL AND ([CloseReason] IS NULL OR [CloseReason] <> 'ACCOUNT_RESTRICTED'))");
            t.HasCheckConstraint("CK_MarketplaceOrders_Parties",
                "[SellerId] <> [BuyerId]");
            // ⚠ PARA — the total alone would accept a negative price balanced by another part.
            t.HasCheckConstraint("CK_MarketplaceOrders_Price",
                "[Price] > 0");
            t.HasCheckConstraint("CK_MarketplaceOrders_CommissionAmount",
                "[CommissionAmount] >= 0");
            t.HasCheckConstraint("CK_MarketplaceOrders_TotalAmount",
                "[TotalAmount] = [Price] + [CommissionAmount] + [NetworkFeeAmount]");
            // The freeze fields go together.
            t.HasCheckConstraint("CK_MarketplaceOrders_Freeze",
                "([TimeoutFrozenAt] IS NULL AND [TimeoutFreezeReason] IS NULL AND [TimeoutRemainingSeconds] IS NULL) " +
                "OR ([TimeoutFrozenAt] IS NOT NULL AND [TimeoutFreezeReason] IS NOT NULL AND [TimeoutRemainingSeconds] IS NOT NULL)");
            // CloseDetail ⇔ the three "block" reasons.
            t.HasCheckConstraint("CK_MarketplaceOrders_CloseDetail",
                "([CloseDetail] IS NOT NULL AND [CloseReason] IS NOT NULL " +
                "AND [CloseReason] IN ('SELLER_SIDE_BLOCK', 'SELLER_INVENTORY_PRIVATE', 'BUYER_SIDE_BLOCK')) " +
                "OR ([CloseDetail] IS NULL AND ([CloseReason] IS NULL " +
                "OR [CloseReason] NOT IN ('SELLER_SIDE_BLOCK', 'SELLER_INVENTORY_PRIVATE', 'BUYER_SIDE_BLOCK')))");
            // CloseNote ⇔ ADMIN_CANCELLED.
            t.HasCheckConstraint("CK_MarketplaceOrders_CloseNote",
                "([CloseNote] IS NOT NULL AND [CloseReason] IS NOT NULL AND [CloseReason] = 'ADMIN_CANCELLED') " +
                "OR ([CloseNote] IS NULL AND ([CloseReason] IS NULL OR [CloseReason] <> 'ADMIN_CANCELLED'))");
        });

        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Property(o => o.ItemAssetId).IsRequired().HasMaxLength(20);
        builder.Property(o => o.Status).HasMaxLength(20);
        builder.Property(o => o.CloseReason).HasMaxLength(40);
        builder.Property(o => o.CloseDetail).HasMaxLength(40);
        builder.Property(o => o.CloseNote).HasMaxLength(500);
        builder.Property(o => o.RestrictedParty).HasMaxLength(10);
        builder.Property(o => o.Price).HasPrecision(18, 6);
        builder.Property(o => o.CommissionRate).HasPrecision(5, 4);
        builder.Property(o => o.CommissionAmount).HasPrecision(18, 6);
        builder.Property(o => o.NetworkFeeAmount).HasPrecision(18, 6);
        builder.Property(o => o.TotalAmount).HasPrecision(18, 6);
        builder.Property(o => o.Network).HasMaxLength(20);
        builder.Property(o => o.SellerPayoutAddress)
            .HasMaxLength(50)
            .HasConversion(CanonicalChainIdentifierConverter.Instance);
        builder.Property(o => o.BuyerRefundAddress)
            .HasMaxLength(50)
            .HasConversion(CanonicalChainIdentifierConverter.Instance);
        builder.Property(o => o.BuyerTradeUrl).HasMaxLength(500);
        builder.Property(o => o.ApprovalAttempts).HasMaxLength(2000);
        builder.Property(o => o.TimeoutFreezeReason).HasMaxLength(30);

        // No FK to Transactions: the order exists first and most orders never become one (06 §4).
        builder.HasOne<MarketplaceListing>().WithMany().HasForeignKey(o => o.ListingId);
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.SellerId);
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.BuyerId);
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.ClosedByAdminId);

        builder.HasIndex(o => o.Number)
            .IsUnique()
            .HasDatabaseName("UQ_MarketplaceOrders_Number");
        builder.HasIndex(o => o.ListingId)
            .IsUnique()
            .HasFilter("[Status] = 'AWAITING_SELLER'")
            .HasDatabaseName("UQ_MarketplaceOrders_ListingId_Awaiting");
        builder.HasIndex(o => new { o.SellerId, o.ItemAssetId })
            .IsUnique()
            .HasFilter("[Status] = 'AWAITING_SELLER'")
            .HasDatabaseName("UQ_MarketplaceOrders_SellerId_ItemAssetId_Awaiting");
        builder.HasIndex(o => new { o.BuyerId, o.ClientRequestId })
            .IsUnique()
            .HasDatabaseName("UQ_MarketplaceOrders_BuyerId_ClientRequestId");

        builder.HasIndex(o => o.ApprovalDeadline)
            .HasFilter("[Status] = 'AWAITING_SELLER'")
            .HasDatabaseName("IX_MarketplaceOrders_ApprovalDeadline_Awaiting");
        builder.HasIndex(o => new { o.BuyerId, o.ClosedAt })
            .HasDatabaseName("IX_MarketplaceOrders_BuyerId_ClosedAt");
        builder.HasIndex(o => new { o.SellerId, o.CreatedAt })
            .HasDatabaseName("IX_MarketplaceOrders_SellerId_CreatedAt");
        builder.HasIndex(o => o.PayoutQueuedAt)
            .HasFilter("[PayoutQueuedAt] IS NOT NULL")
            .HasDatabaseName("IX_MarketplaceOrders_PayoutQueuedAt");
    }
}
