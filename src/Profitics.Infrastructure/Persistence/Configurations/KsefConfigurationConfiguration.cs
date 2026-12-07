using Profitics.Domain.Entities;
using Profitics.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Profitics.Infrastructure.Persistence.Configurations;

public sealed class KsefConfigurationConfiguration : IEntityTypeConfiguration<KsefConfiguration>
{
    public void Configure(EntityTypeBuilder<KsefConfiguration> builder)
    {
        builder.ToTable("KsefConfigurations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.CompanyNip)
            .HasConversion(
                v => v.Value,
                v => Nip.FromTrusted(v))
            .HasMaxLength(10)
            .IsFixedLength()
            .IsUnicode(false)
            .IsRequired();

        builder.Property(x => x.Environment).HasConversion<int>().IsRequired();
        builder.Property(x => x.AuthMode).HasConversion<int>().IsRequired();
        builder.Property(x => x.EncryptedToken).HasMaxLength(2000).IsRequired(false);
        builder.Property(x => x.TokenLast4).HasMaxLength(8).IsRequired(false);
        builder.Property(x => x.CertificateBlobPath).HasMaxLength(500).IsRequired(false);
        builder.Property(x => x.EncryptedCertificatePassword).HasMaxLength(1000).IsRequired(false);
        builder.Property(x => x.AutoSyncEnabled).IsRequired();
        builder.Property(x => x.SyncIntervalMinutes).IsRequired();
        builder.Property(x => x.ConnectionStatus).HasConversion<int>().IsRequired();
        builder.Property(x => x.LastConnectionTestAtUtc).HasPrecision(3).IsRequired(false);
        builder.Property(x => x.LastErrorMessage).HasMaxLength(1000).IsRequired(false);
        builder.Property(x => x.LastSyncedKsefTimestampUtc).HasPrecision(3).IsRequired(false);
        builder.Property(x => x.UpdatedAtUtc).HasPrecision(3).IsRequired();
    }
}
