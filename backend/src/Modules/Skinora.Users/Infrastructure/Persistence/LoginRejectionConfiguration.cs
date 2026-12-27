using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Users.Domain.Entities;

namespace Skinora.Users.Infrastructure.Persistence;

/// <summary>EF Core configuration for <see cref="LoginRejection"/> — 06 §3.27, §5.2.</summary>
public class LoginRejectionConfiguration : IEntityTypeConfiguration<LoginRejection>
{
    public const int DetailMaxLength = 200;
    public const int UserAgentMaxLength = 256;
    public const int IpAddressMaxLength = 45;
    public const int SteamIdMaxLength = 20;

    public void Configure(EntityTypeBuilder<LoginRejection> builder)
    {
        builder.ToTable("LoginRejections");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedOnAdd();

        builder.Property(r => r.Reason).IsRequired().HasMaxLength(30);
        builder.Property(r => r.SteamId).HasMaxLength(SteamIdMaxLength);
        builder.Property(r => r.Detail).HasMaxLength(DetailMaxLength);
        builder.Property(r => r.IpAddress).IsRequired().HasMaxLength(IpAddressMaxLength);
        builder.Property(r => r.CountryCode).HasMaxLength(2).IsFixedLength().IsUnicode(false);
        builder.Property(r => r.UserAgent).HasMaxLength(UserAgentMaxLength);
        builder.Property(r => r.CreatedAt).IsRequired();

        builder.HasIndex(r => r.CreatedAt)
            .HasDatabaseName("IX_LoginRejections_CreatedAt");
        builder.HasIndex(r => r.SteamId)
            .HasFilter("[SteamId] IS NOT NULL")
            .HasDatabaseName("IX_LoginRejections_SteamId");
    }
}
