using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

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
        builder.Property(x => x.Mode).HasConversion<int>().HasDefaultValue(KsefSyncMode.Incremental).IsRequired();
        builder.Property(x => x.RequestedFromUtc).HasPrecision(3).IsRequired(false);
        builder.Property(x => x.RequestedToUtc).HasPrecision(3).IsRequired(false);
        builder.Property(x => x.CurrentChunkFromUtc).HasPrecision(3).IsRequired(false);
        builder.Property(x => x.CurrentChunkToUtc).HasPrecision(3).IsRequired(false);
        builder.Property(x => x.LastCompletedChunkEndUtc).HasPrecision(3).IsRequired(false);
        builder.Property(x => x.TotalChunks).HasDefaultValue(0).IsRequired();
        builder.Property(x => x.CompletedChunks).HasDefaultValue(0).IsRequired();
        builder.Property(x => x.FetchedCount).IsRequired();
        builder.Property(x => x.ImportedCount).IsRequired();
        builder.Property(x => x.SkippedDuplicateCount).IsRequired();
        builder.Property(x => x.FailedCount).HasDefaultValue(0).IsRequired();
        builder.Property(x => x.ResumeAttemptCount).HasDefaultValue(0).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasPrecision(3).IsRequired();
        builder.Property(x => x.ErrorMessage).HasMaxLength(2000).IsRequired(false);

        builder.HasIndex(x => x.StartedAtUtc)
            .IsDescending()
            .HasDatabaseName("IX_KsefSyncLogs_StartedAtUtc");

        builder.HasIndex(x => new { x.Status, x.UpdatedAtUtc })
            .HasDatabaseName("IX_KsefSyncLogs_Status_UpdatedAtUtc");
    }
}
