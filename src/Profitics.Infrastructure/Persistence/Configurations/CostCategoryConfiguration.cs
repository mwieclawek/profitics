using Profitics.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Profitics.Infrastructure.Persistence.Configurations;

public sealed class CostCategoryConfiguration : IEntityTypeConfiguration<CostCategory>
{
    public void Configure(EntityTypeBuilder<CostCategory> builder)
    {
        builder.ToTable("CostCategories");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Code)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(x => x.Name)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(x => x.SalesGroupCorrelation).IsRequired();
        builder.Property(x => x.IsSystem).IsRequired();
        builder.Property(x => x.DisplayOrder).IsRequired();

        builder.HasIndex(x => x.Code)
            .IsUnique()
            .HasDatabaseName("UX_CostCategories_Code");

        builder.HasData(
            new CostCategory(CostCategory.KitchenId, CostCategory.KitchenCode, "Kuchnia", 1, true, 1),
            new CostCategory(CostCategory.BarId, CostCategory.BarCode, "Bar", 2, true, 2),
            new CostCategory(CostCategory.UtilitiesId, CostCategory.UtilitiesCode, "Media", 0, true, 3),
            new CostCategory(CostCategory.RentFixedId, CostCategory.RentFixedCode, "Czynsz i stałe", 0, true, 4),
            new CostCategory(CostCategory.ChemicalsPackagingId, CostCategory.ChemicalsPackagingCode, "Chemia i opakowania", 0, true, 5),
            new CostCategory(CostCategory.OtherId, CostCategory.OtherCode, "Inne", 0, true, 6),
            new CostCategory(CostCategory.UnassignedId, CostCategory.UnassignedCode, "Do przypisania", 0, true, 99));
    }
}
