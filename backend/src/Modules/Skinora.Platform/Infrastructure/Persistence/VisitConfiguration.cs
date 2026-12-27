using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Platform.Domain.Entities;

namespace Skinora.Platform.Infrastructure.Persistence;

/// <summary>EF Core configuration for <see cref="Visit"/> — 06 §3.28, §5.1, §5.2.</summary>
public class VisitConfiguration : IEntityTypeConfiguration<Visit>
{
    public const int DeviceMaxLength = 60;
    public const int ReferrerHostMaxLength = 100;

    public void Configure(EntityTypeBuilder<Visit> builder)
    {
        builder.ToTable("Visits");

        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).ValueGeneratedNever();

        builder.Property(v => v.VisitorKey).IsRequired().HasMaxLength(32).IsUnicode(false);
        builder.Property(v => v.EntryRouteKey).IsRequired().HasMaxLength(VisitEventConfiguration.RouteKeyMaxLength);
        builder.Property(v => v.ReferrerHost).HasMaxLength(ReferrerHostMaxLength);
        builder.Property(v => v.DeviceType).IsRequired().HasMaxLength(10);
        builder.Property(v => v.Device).HasMaxLength(DeviceMaxLength);
        builder.Property(v => v.CountryCode).HasMaxLength(2).IsFixedLength().IsUnicode(false);
        builder.Property(v => v.Locale).IsRequired().HasMaxLength(5);
        builder.Property(v => v.EndReason).HasMaxLength(10);

        // One visit per browser id and account; the unidentified visit is the
        // NULL account. EF would add "[UserId] IS NOT NULL" to a unique index
        // over a nullable column, which would let two concurrent first requests
        // both create the anonymous visit — so the filter is removed on purpose.
        builder.HasIndex(v => new { v.ClientVisitId, v.UserId })
            .IsUnique()
            .HasFilter(null)
            .HasDatabaseName("UQ_Visits_ClientVisitId_UserId");

        builder.HasIndex(v => v.StartedAt)
            .HasDatabaseName("IX_Visits_StartedAt");

        builder.HasIndex(v => new { v.UserId, v.StartedAt })
            .HasFilter("[UserId] IS NOT NULL")
            .HasDatabaseName("IX_Visits_UserId_StartedAt");
    }
}
