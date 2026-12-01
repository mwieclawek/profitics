using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Profitics.Infrastructure.Persistence.Configurations;

public sealed class SalesProductRuleConfiguration : IEntityTypeConfiguration<SalesProductRule>
{
    private static readonly DateTime SeedTimestampUtc = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public void Configure(EntityTypeBuilder<SalesProductRule> builder)
    {
        builder.ToTable("SalesProductRules");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.MatchType).HasConversion<int>().IsRequired();
        builder.Property(x => x.Pattern).HasMaxLength(256).IsRequired();
        builder.Property(x => x.TargetSalesCategory).HasConversion<int>().IsRequired();
        builder.Property(x => x.Priority).IsRequired();
        builder.Property(x => x.IsActive).IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasPrecision(3).IsRequired();

        builder.HasIndex(x => new { x.IsActive, x.MatchType, x.Priority })
            .HasDatabaseName("IX_SalesProductRules_Active_MatchType_Priority");

        builder.HasData(
            SeedRule("20000000-0000-0000-0000-000000000001", SalesRuleMatchType.KeywordContains, "NAPIWEK", SalesCategory.Excluded, 1),
            SeedRule("20000000-0000-0000-0000-000000000002", SalesRuleMatchType.KeywordContains, "TIP", SalesCategory.Excluded, 2),
            SeedRule("20000000-0000-0000-0000-000000000003", SalesRuleMatchType.KeywordContains, "OPAKOWAN", SalesCategory.Packaging, 5),
            SeedRule("20000000-0000-0000-0000-000000000004", SalesRuleMatchType.KeywordContains, "KAWA", SalesCategory.Bar, 10),
            SeedRule("20000000-0000-0000-0000-000000000005", SalesRuleMatchType.KeywordContains, "HERBATA", SalesCategory.Bar, 11),
            SeedRule("20000000-0000-0000-0000-000000000006", SalesRuleMatchType.KeywordContains, "PIWO", SalesCategory.Bar, 12),
            SeedRule("20000000-0000-0000-0000-000000000007", SalesRuleMatchType.KeywordContains, "WINO", SalesCategory.Bar, 13),
            SeedRule("20000000-0000-0000-0000-000000000008", SalesRuleMatchType.KeywordContains, "WODA", SalesCategory.Bar, 14),
            SeedRule("20000000-0000-0000-0000-000000000009", SalesRuleMatchType.KeywordContains, "WODY", SalesCategory.Bar, 15),
            SeedRule("20000000-0000-0000-0000-000000000010", SalesRuleMatchType.KeywordContains, "SOK", SalesCategory.Bar, 16),
            SeedRule("20000000-0000-0000-0000-000000000011", SalesRuleMatchType.KeywordContains, "LEMONIAD", SalesCategory.Bar, 17),
            SeedRule("20000000-0000-0000-0000-000000000012", SalesRuleMatchType.KeywordContains, "DRINK", SalesCategory.Bar, 18),
            SeedRule("20000000-0000-0000-0000-000000000013", SalesRuleMatchType.KeywordContains, "APEROL", SalesCategory.Bar, 19),
            SeedRule("20000000-0000-0000-0000-000000000014", SalesRuleMatchType.KeywordContains, "DANIE", SalesCategory.Kitchen, 20),
            SeedRule("20000000-0000-0000-0000-000000000015", SalesRuleMatchType.KeywordContains, "ZUPA", SalesCategory.Kitchen, 21),
            SeedRule("20000000-0000-0000-0000-000000000016", SalesRuleMatchType.KeywordContains, "PIZZA", SalesCategory.Kitchen, 22),
            SeedRule("20000000-0000-0000-0000-000000000017", SalesRuleMatchType.KeywordContains, "BURGER", SalesCategory.Kitchen, 23),
            SeedRule("20000000-0000-0000-0000-000000000018", SalesRuleMatchType.KeywordContains, "SAŁAT", SalesCategory.Kitchen, 24),
            SeedRule("20000000-0000-0000-0000-000000000019", SalesRuleMatchType.KeywordContains, "ŁOSOŚ", SalesCategory.Kitchen, 25),
            SeedRule("20000000-0000-0000-0000-000000000020", SalesRuleMatchType.KeywordContains, "DESER", SalesCategory.Kitchen, 26));
    }

    private static SalesProductRule SeedRule(
        string guid,
        SalesRuleMatchType matchType,
        string pattern,
        SalesCategory target,
        int priority) =>
        new(
            Guid.Parse(guid),
            matchType,
            ProductNameNormalizer.NormalizeKey(pattern),
            target,
            priority,
            isActive: true,
            SeedTimestampUtc);
}
