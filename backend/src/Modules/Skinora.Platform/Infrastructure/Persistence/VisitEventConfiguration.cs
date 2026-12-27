using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Platform.Domain.Entities;

namespace Skinora.Platform.Infrastructure.Persistence;

/// <summary>EF Core configuration for <see cref="VisitEvent"/> — 06 §3.29, §5.2.</summary>
public class VisitEventConfiguration : IEntityTypeConfiguration<VisitEvent>
{
    public const int RouteKeyMaxLength = 100;
    public const int ActionKeyMaxLength = 60;
    public const int DetailMaxLength = 100;

    public void Configure(EntityTypeBuilder<VisitEvent> builder)
    {
        builder.ToTable("VisitEvents");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedOnAdd();

        builder.Property(e => e.Kind).IsRequired().HasMaxLength(10);
        builder.Property(e => e.RouteKey).IsRequired().HasMaxLength(RouteKeyMaxLength);
        builder.Property(e => e.ActionKey).HasMaxLength(ActionKeyMaxLength);
        builder.Property(e => e.Detail).HasMaxLength(DetailMaxLength);
        builder.Property(e => e.OccurredAt).IsRequired();

        builder.HasOne(e => e.Visit)
            .WithMany(v => v.Events)
            .HasForeignKey(e => e.VisitId);

        builder.HasIndex(e => new { e.VisitId, e.OccurredAt })
            .HasDatabaseName("IX_VisitEvents_VisitId_OccurredAt");
        builder.HasIndex(e => e.OccurredAt)
            .HasDatabaseName("IX_VisitEvents_OccurredAt");
        builder.HasIndex(e => e.TransactionId)
            .HasFilter("[TransactionId] IS NOT NULL")
            .HasDatabaseName("IX_VisitEvents_TransactionId");
    }
}
