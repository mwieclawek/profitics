using Profitics.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Profitics.Infrastructure.Persistence.Configurations;

public sealed class KsefSyncLogConfiguration : IEntityTypeConfiguration<KsefSyncLog>
{
    public void Configure(EntityTypeBuilder<KsefSyncLog> builder)
    {
        builder.ToTable("KsefSyncLogs");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.StartedAtUtc).HasPrecision(3).IsRequired();
        builder.Property(x => x.CompletedAtUtc).HasPrecision(3).IsRequired(false);
        builder.Property(x => x.Status).HasConversion<int>().IsRequired();
        builder.Property(x => x.FetchedCount).IsRequired();
        builder.Property(x => x.ImportedCount).IsRequired();
        builder.Property(x => x.SkippedDuplicateCount).IsRequired();
        builder.Property(x => x.ErrorMessage).HasMaxLength(2000).IsRequired(false);

        builder.HasIndex(x => x.StartedAtUtc)
            .IsDescending()
            .HasDatabaseName("IX_KsefSyncLogs_StartedAtUtc");
    }
}
