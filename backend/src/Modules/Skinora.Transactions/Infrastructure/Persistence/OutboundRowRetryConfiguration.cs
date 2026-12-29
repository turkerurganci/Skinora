using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Shared.Persistence.Converters;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Transactions.Infrastructure.Persistence;

/// <summary>
/// EF Core configuration for <see cref="OutboundRowRetry"/> — 06 §3.8c, §4.1,
/// §5.1 (T179). The database repeats the rules the money tool must not break.
/// </summary>
public class OutboundRowRetryConfiguration : IEntityTypeConfiguration<OutboundRowRetry>
{
    public void Configure(EntityTypeBuilder<OutboundRowRetry> builder)
    {
        builder.ToTable("OutboundRowRetries", t =>
        {
            t.HasCheckConstraint("CK_OutboundRowRetries_Network_Known",
                "[Network] IN ('TRON', 'ETHEREUM')");

            t.HasCheckConstraint("CK_OutboundRowRetries_Approved_DifferentAdmin",
                "([Status] <> 'APPROVED') " +
                "OR ([DecidedByAdminId] IS NOT NULL AND [DecidedByAdminId] <> [ProposedByAdminId])");

            // The evidence is read twice; an approval without the second reading is not one.
            t.HasCheckConstraint("CK_OutboundRowRetries_Approved_Evidence",
                "([Status] <> 'APPROVED') OR ([DecisionEvidence] IS NOT NULL)");

            t.HasCheckConstraint("CK_OutboundRowRetries_Decision_Fields",
                "([Status] = 'PROPOSED' AND [DecidedByAdminId] IS NULL AND [DecidedAt] IS NULL) " +
                "OR ([Status] <> 'PROPOSED' AND [DecidedByAdminId] IS NOT NULL AND [DecidedAt] IS NOT NULL)");
        });

        builder.Property(r => r.BlockchainTransactionId).IsRequired();

        builder.Property(r => r.Network)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(r => r.PreviousTxHash)
            .HasMaxLength(100)
            .HasConversion(CanonicalChainIdentifierConverter.Instance);

        builder.Property(r => r.RowFingerprint)
            .IsRequired()
            .HasMaxLength(64);

        builder.Property(r => r.Reason)
            .IsRequired()
            .HasMaxLength(2000);

        builder.Property(r => r.ProposalEvidence)
            .IsRequired()
            .HasMaxLength(4000);

        builder.Property(r => r.DecisionEvidence)
            .HasMaxLength(4000);

        builder.Property(r => r.Status)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(r => r.ProposedByAdminId).IsRequired();

        builder.Property(r => r.DecisionNote)
            .HasMaxLength(2000);

        // --- Relationships (NO ACTION cascade, 06 §4.1) ---
        builder.HasOne(r => r.BlockchainTransaction)
            .WithMany()
            .HasForeignKey(r => r.BlockchainTransactionId);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(r => r.ProposedByAdminId);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(r => r.DecidedByAdminId);

        // One open request per row. Decided ones may repeat: a row sent again can revert again.
        builder.HasIndex(r => r.BlockchainTransactionId)
            .IsUnique()
            .HasFilter("[Status] = 'PROPOSED'")
            .HasDatabaseName("UQ_OutboundRowRetries_Row_Open");

        // The dispatcher asks for a row's latest approved request before every Ethereum send.
        builder.HasIndex(r => new { r.BlockchainTransactionId, r.DecidedAt })
            .HasDatabaseName("IX_OutboundRowRetries_BlockchainTransactionId_DecidedAt");

        builder.HasIndex(r => r.Status)
            .HasDatabaseName("IX_OutboundRowRetries_Status");
    }
}
