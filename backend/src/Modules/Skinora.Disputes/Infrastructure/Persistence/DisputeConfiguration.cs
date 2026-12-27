using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Disputes.Domain.Entities;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Disputes.Infrastructure.Persistence;

/// <summary>
/// EF Core configuration for <see cref="Dispute"/>.
/// 06 §3.11, §4.1, §4.2, §5.1, §5.2.
/// </summary>
public class DisputeConfiguration : IEntityTypeConfiguration<Dispute>
{
    public void Configure(EntityTypeBuilder<Dispute> builder)
    {
        builder.ToTable("Disputes");

        // --- Properties ---
        builder.Property(d => d.TransactionId)
            .IsRequired();

        builder.Property(d => d.OpenedByUserId)
            .IsRequired();

        builder.Property(d => d.Type)
            .IsRequired();

        builder.Property(d => d.Status)
            .IsRequired();

        builder.Property(d => d.UserDescription)
            .HasMaxLength(2000);

        builder.Property(d => d.AdminNote)
            .HasMaxLength(2000);

        // T130 — a Steam market name. The longest CS2 names (skin + wear +
        // StatTrak™/Souvenir prefix + name tag) sit well under this; the cap is
        // there so a hostile name tag cannot turn an admin evidence field into
        // unbounded storage.
        builder.Property(d => d.DeliveredItemName)
            .HasMaxLength(200);

        // T131 — same width as AdminNote (06 §3.11): both are admin prose, and
        // an override reason that had to be shorter than the note beside it
        // would push the justification into the note, which is exactly the
        // conflation 03 §6.4's "ayrıca kayda geçirilir" forbids.
        builder.Property(d => d.ResolutionOverrideReason)
            .HasMaxLength(2000);

        // --- Soft delete query filter ---
        builder.HasQueryFilter(d => !d.IsDeleted);

        // --- Relationships (06 §4.1, §4.2 — NO ACTION cascade) ---
        builder.HasOne<Transaction>()
            .WithMany()
            .HasForeignKey(d => d.TransactionId);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(d => d.OpenedByUserId);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(d => d.AdminId);

        // --- Unique constraints (06 §5.1) ---
        // Unfiltered unique — same dispute type cannot be reopened for a transaction,
        // even after closure or soft delete (02 §10.2).
        builder.HasIndex(d => new { d.TransactionId, d.Type })
            .IsUnique()
            .HasDatabaseName("UQ_Disputes_TransactionId_Type");

        // --- Performance indexes (06 §5.2) ---
        builder.HasIndex(d => d.TransactionId)
            .HasDatabaseName("IX_Disputes_TransactionId");

        // T172s — the monitoring screens read by time range (06 §5.2).
        builder.HasIndex(d => d.CreatedAt)
            .HasDatabaseName("IX_Disputes_CreatedAt");

        builder.HasIndex(d => d.Status)
            .HasFilter("[Status] IN ('OPEN', 'ESCALATED')")
            .HasDatabaseName("IX_Disputes_Status_Active");

        // --- State-dependent CHECK constraints (06 §3.11) ---
        // Any resolved terminal (CLOSED auto-resolution, or admin RESOLVED_FOR_*)
        // → ResolvedAt NOT NULL (WP5 admin dispute resolution).
        builder.ToTable(t => t.HasCheckConstraint("CK_Disputes_Resolved_ResolvedAt",
            "(Status <> 'CLOSED' AND Status <> 'RESOLVED_FOR_SELLER' AND Status <> 'RESOLVED_FOR_BUYER') " +
            "OR (ResolvedAt IS NOT NULL)"));
    }
}
