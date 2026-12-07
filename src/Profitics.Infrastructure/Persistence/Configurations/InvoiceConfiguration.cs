using Profitics.Domain.Entities;
using Profitics.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Profitics.Infrastructure.Persistence.Configurations;

public sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> builder)
    {
        builder.ToTable("Invoices");
        builder.HasKey(x => x.Id);

        builder.Ignore(x => x.RemainingAmount);

        builder.Property(x => x.KsefNumber)
            .HasConversion(
                v => v == null ? null : v.Value,
                v => v == null ? null : KsefReferenceNumber.FromTrusted(v))
            .HasMaxLength(64)
            .IsRequired(false);

        builder.Property(x => x.XmlSha256Hash)
            .HasMaxLength(64)
            .IsFixedLength()
            .IsUnicode(false)
            .IsRequired(false);

        builder.Property(x => x.InvoiceNumber)
            .HasConversion(
                v => v.Value,
                v => InvoiceNumber.FromTrusted(v))
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(x => x.SupplierNip)
            .HasConversion(
                v => v == null ? null : v.Value,
                v => v == null ? null : Nip.FromTrusted(v))
            .HasMaxLength(10)
            .IsFixedLength()
            .IsUnicode(false)
            .IsRequired(false);

        builder.Property(x => x.SupplierName)
            .HasMaxLength(256)
            .IsRequired();

        builder.Property(x => x.BuyerNip)
            .HasConversion(
                v => v == null ? null : v.Value,
                v => v == null ? null : Nip.FromTrusted(v))
            .HasMaxLength(10)
            .IsFixedLength()
            .IsUnicode(false)
            .IsRequired(false);

        builder.Property(x => x.IssueDate).HasColumnType("date").IsRequired();
        builder.Property(x => x.SaleDate).HasColumnType("date").IsRequired(false);
        builder.Property(x => x.DueDate).HasColumnType("date").IsRequired();
        builder.Property(x => x.IsDueDateEstimated).IsRequired();

        builder.Property(x => x.Currency)
            .HasMaxLength(3)
            .IsFixedLength()
            .IsUnicode(false)
            .IsRequired();

        builder.Property(x => x.TotalNet).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.TotalVat).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.TotalGross).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.PaidAmount).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.PaidAtUtc).HasPrecision(3).IsRequired(false);

        builder.Property(x => x.PaymentStatus).HasConversion<int>().IsRequired();
        builder.Property(x => x.PaymentMethod).HasConversion<int>().IsRequired(false);
        builder.Property(x => x.CategorizationSource).HasConversion<int>().IsRequired();
        builder.Property(x => x.IngestionSource).HasConversion<int>().IsRequired();

        builder.Property(x => x.RawXmlBlobPath)
            .HasMaxLength(500)
            .IsRequired(false);

        builder.Property(x => x.AttachmentBlobPath)
            .HasMaxLength(500)
            .IsRequired(false);

        builder.Property(x => x.AttachmentFileName)
            .HasMaxLength(260)
            .IsRequired(false);

        builder.Property(x => x.ImportedAtUtc).HasPrecision(3).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasPrecision(3).IsRequired();

        builder.HasOne(x => x.Category)
            .WithMany()
            .HasForeignKey(x => x.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Lines)
            .WithOne()
            .HasForeignKey(x => x.InvoiceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(x => x.Lines)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => x.XmlSha256Hash)
            .IsUnique()
            .HasFilter("[XmlSha256Hash] IS NOT NULL")
            .HasDatabaseName("UX_Invoices_XmlSha256Hash");

        builder.HasIndex(x => x.KsefNumber)
            .IsUnique()
            .HasFilter("[KsefNumber] IS NOT NULL")
            .HasDatabaseName("UX_Invoices_KsefNumber");

        builder.HasIndex(x => new { x.IssueDate, x.CategoryId })
            .IncludeProperties(x => new { x.TotalNet, x.TotalVat, x.TotalGross })
            .HasDatabaseName("IX_Invoices_IssueDate_CategoryId");

        builder.HasIndex(x => new { x.PaymentStatus, x.DueDate })
            .IncludeProperties(x => new { x.TotalGross, x.PaidAmount, x.SupplierName, x.InvoiceNumber })
            .HasDatabaseName("IX_Invoices_PaymentStatus_DueDate");

        builder.HasIndex(x => new { x.SupplierNip, x.IssueDate, x.ImportedAtUtc })
            .IncludeProperties(x => new { x.InvoiceNumber, x.SupplierName })
            .HasDatabaseName("IX_Invoices_SupplierNip_IssueDate");
    }
}
