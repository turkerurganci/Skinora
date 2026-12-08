using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Shared.Steam;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Infrastructure.Persistence;

/// <summary>T172g — 06 §3.5c <c>PartnerInventoryObservations</c>.</summary>
public class PartnerInventoryObservationConfiguration
    : IEntityTypeConfiguration<PartnerInventoryObservation>
{
    public void Configure(EntityTypeBuilder<PartnerInventoryObservation> builder)
    {
        builder.ToTable("PartnerInventoryObservations", t =>
        {
            t.HasCheckConstraint("CK_PartnerInventoryObservations_Phase",
                "Phase IN ('BASELINE', 'DELIVERY', 'SETTLEMENT', 'SETTLEMENT_SELLER')");
            t.HasCheckConstraint("CK_PartnerInventoryObservations_Outcome",
                "Outcome IN ('READ', 'INVALID_LINK', 'UNREADABLE')");
        });

        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedOnAdd();

        builder.Property(o => o.TransactionId).IsRequired();
        builder.Property(o => o.Phase).IsRequired().HasMaxLength(20);
        builder.Property(o => o.ObservedAt).IsRequired();
        builder.Property(o => o.Outcome).IsRequired().HasMaxLength(20);
        builder.Property(o => o.MatchedAssetId).HasMaxLength(20);
        builder.Property(o => o.TraceKey).IsRequired().HasMaxLength(ItemTrace.MaxKeyLength);
        builder.Property(o => o.Detail).HasMaxLength(500);
        builder.Property(o => o.CreatedAt).IsRequired();

        builder.HasOne<Transaction>()
            .WithMany()
            .HasForeignKey(o => o.TransactionId)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(o => new { o.TransactionId, o.ObservedAt })
            .HasDatabaseName("IX_PartnerInventoryObservations_TransactionId_ObservedAt");
    }
}
