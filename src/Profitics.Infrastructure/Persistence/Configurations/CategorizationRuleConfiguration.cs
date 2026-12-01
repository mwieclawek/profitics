using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Profitics.Infrastructure.Persistence.Configurations;

public sealed class CategorizationRuleConfiguration : IEntityTypeConfiguration<CategorizationRule>
{
    private static readonly DateTime SeedTimestampUtc = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public void Configure(EntityTypeBuilder<CategorizationRule> builder)
    {
        builder.ToTable("CategorizationRules");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RuleType)
            .HasConversion<int>()
            .IsRequired();

        builder.Property(x => x.Pattern)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(x => x.Priority).IsRequired();
        builder.Property(x => x.IsActive).IsRequired();
        builder.Property(x => x.CreatedAtUtc)
            .HasPrecision(3)
            .IsRequired();

        builder.HasOne(x => x.TargetCategory)
            .WithMany()
            .HasForeignKey(x => x.TargetCategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.RuleType, x.IsActive, x.Priority })
            .HasDatabaseName("IX_CategorizationRules_Type_Active_Priority");

        builder.HasData(
            SeedKeyword("10000000-0000-0000-0000-000000000001", "łosoś", CostCategory.KitchenId, 10),
            SeedKeyword("10000000-0000-0000-0000-000000000002", "masło", CostCategory.KitchenId, 11),
            SeedKeyword("10000000-0000-0000-0000-000000000003", "wołowin", CostCategory.KitchenId, 12),
            SeedKeyword("10000000-0000-0000-0000-000000000004", "mąka", CostCategory.KitchenId, 13),
            SeedKeyword("10000000-0000-0000-0000-000000000005", "oliwa", CostCategory.KitchenId, 14),
            SeedKeyword("10000000-0000-0000-0000-000000000006", "kawa", CostCategory.BarId, 20),
            SeedKeyword("10000000-0000-0000-0000-000000000007", "piwo", CostCategory.BarId, 21),
            SeedKeyword("10000000-0000-0000-0000-000000000008", "wino", CostCategory.BarId, 22),
            SeedKeyword("10000000-0000-0000-0000-000000000009", "tonik", CostCategory.BarId, 23),
            SeedKeyword("10000000-0000-0000-0000-000000000010", "rękawiczk", CostCategory.ChemicalsPackagingId, 30),
            SeedKeyword("10000000-0000-0000-0000-000000000011", "pojemnik", CostCategory.ChemicalsPackagingId, 31),
            SeedKeyword("10000000-0000-0000-0000-000000000012", "detergent", CostCategory.ChemicalsPackagingId, 32),
            SeedKeyword("10000000-0000-0000-0000-000000000013", "energia elektryczna", CostCategory.UtilitiesId, 40),
            SeedKeyword("10000000-0000-0000-0000-000000000014", "czynsz", CostCategory.RentFixedId, 50));
    }

    private static object SeedKeyword(string guid, string pattern, int categoryId, int priority) => new
    {
        Id = Guid.Parse(guid),
        RuleType = RuleType.ProductKeyword,
        Pattern = pattern,
        TargetCategoryId = categoryId,
        Priority = priority,
        IsActive = true,
        CreatedAtUtc = SeedTimestampUtc
    };
}
