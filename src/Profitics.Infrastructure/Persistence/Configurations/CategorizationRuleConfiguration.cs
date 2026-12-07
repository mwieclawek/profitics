using Profitics.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Profitics.Infrastructure.Persistence.Configurations;

public sealed class CategorizationRuleConfiguration : IEntityTypeConfiguration<CategorizationRule>
{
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
    }
}
