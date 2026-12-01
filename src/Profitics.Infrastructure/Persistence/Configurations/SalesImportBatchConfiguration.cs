using Profitics.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Profitics.Infrastructure.Persistence.Configurations;

public sealed class SalesImportBatchConfiguration : IEntityTypeConfiguration<SalesImportBatch>
{
    public void Configure(EntityTypeBuilder<SalesImportBatch> builder)
    {
        builder.ToTable("SalesImportBatches");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.FileName).HasMaxLength(260).IsRequired();

        builder.Property(x => x.CsvSha256Hash)
            .HasMaxLength(64)
            .IsFixedLength()
            .IsUnicode(false)
            .IsRequired();

        builder.Property(x => x.RawCsvBlobPath).HasMaxLength(500).IsRequired();
        builder.Property(x => x.DateFrom).HasColumnType("date").IsRequired();
        builder.Property(x => x.DateTo).HasColumnType("date").IsRequired();
        builder.Property(x => x.RowCount).IsRequired();
        builder.Property(x => x.ImportedAtUtc).HasPrecision(3).IsRequired();

        builder.HasMany(x => x.Records)
            .WithOne()
            .HasForeignKey(x => x.BatchId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(x => x.Records)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => x.CsvSha256Hash)
            .IsUnique()
            .HasDatabaseName("UX_SalesImportBatches_CsvSha256Hash");
    }
}
