using Profitics.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Profitics.Infrastructure.Persistence.Configurations;

public sealed class InvoiceLineConfiguration : IEntityTypeConfiguration<InvoiceLine>
{
    public void Configure(EntityTypeBuilder<InvoiceLine> builder)
    {
        builder.ToTable("InvoiceLines");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.InvoiceId).IsRequired();
        builder.Property(x => x.LineNumber).IsRequired();

        builder.Property(x => x.ProductName)
            .HasMaxLength(512)
            .IsRequired();

        builder.Property(x => x.NormalizedProductName)
            .HasMaxLength(512)
            .IsRequired();

        builder.Property(x => x.UnitOfMeasure)
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(x => x.Quantity).HasPrecision(18, 4).IsRequired();
        builder.Property(x => x.UnitNetPrice).HasPrecision(18, 4).IsRequired();
        builder.Property(x => x.NetAmount).HasPrecision(18, 2).IsRequired();

        builder.Property(x => x.VatRateCode)
            .HasMaxLength(10)
            .IsRequired();

        builder.Property(x => x.VatAmount).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.GrossAmount).HasPrecision(18, 2).IsRequired();

        builder.HasIndex(x => new { x.InvoiceId, x.NormalizedProductName, x.UnitOfMeasure })
            .IncludeProperties(x => new { x.ProductName, x.UnitNetPrice, x.LineNumber })
            .HasDatabaseName("IX_InvoiceLines_InvoiceId_Product");
    }
}
