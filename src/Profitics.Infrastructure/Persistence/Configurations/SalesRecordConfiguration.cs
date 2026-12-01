using Profitics.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Profitics.Infrastructure.Persistence.Configurations;

public sealed class SalesRecordConfiguration : IEntityTypeConfiguration<SalesRecord>
{
    public void Configure(EntityTypeBuilder<SalesRecord> builder)
    {
        builder.ToTable("SalesRecords");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.BatchId).IsRequired();
        builder.Property(x => x.SaleDate).HasColumnType("date").IsRequired();

        builder.Property(x => x.ReceiptNumber)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(x => x.ProductName)
            .HasMaxLength(256)
            .IsRequired();

        builder.Property(x => x.NormalizedProductName)
            .HasMaxLength(256)
            .IsRequired();

        builder.Property(x => x.Quantity).HasPrecision(10, 3).IsRequired();
        builder.Property(x => x.NetSales).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.GrossSales).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.DiscountAmount).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.GrossWithoutDiscount).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.PosProfit).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.TheoreticalCost).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.SalesCategory).HasConversion<int>().IsRequired();

        builder.HasIndex(x => new { x.SaleDate, x.ReceiptNumber, x.NormalizedProductName })
            .IsUnique()
            .HasDatabaseName("UX_SalesRecords_SaleDate_Receipt_Product");

        builder.HasIndex(x => new { x.SaleDate, x.SalesCategory })
            .IncludeProperties(x => new { x.NetSales, x.GrossSales, x.DiscountAmount, x.TheoreticalCost })
            .HasDatabaseName("IX_SalesRecords_SaleDate_SalesCategory");
    }
}
