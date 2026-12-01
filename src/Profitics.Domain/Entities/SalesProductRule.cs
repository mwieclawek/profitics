using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Domain.Entities;

/// <summary>
/// Maps normalized GoPOS product names or keywords to <see cref="SalesCategory"/>.
/// </summary>
public sealed class SalesProductRule : Entity<Guid>
{
    private SalesProductRule() { }

    public SalesProductRule(
        Guid id,
        SalesRuleMatchType matchType,
        string pattern,
        SalesCategory targetSalesCategory,
        int priority,
        bool isActive,
        DateTime createdAtUtc)
    {
        Id = id;
        MatchType = matchType;
        Pattern = pattern;
        TargetSalesCategory = targetSalesCategory;
        Priority = priority;
        IsActive = isActive;
        CreatedAtUtc = createdAtUtc;
    }

    public SalesRuleMatchType MatchType { get; private set; }

    public string Pattern { get; private set; } = string.Empty;

    public SalesCategory TargetSalesCategory { get; private set; }

    public int Priority { get; private set; }

    public bool IsActive { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public static Result<SalesProductRule> Create(
        SalesRuleMatchType matchType,
        string? rawPattern,
        SalesCategory targetCategory,
        int priority,
        DateTime utcNow)
    {
        var normalized = matchType == SalesRuleMatchType.ExactNormalizedName
            ? ProductNameNormalizer.NormalizeKey(rawPattern)
            : ProductNameNormalizer.NormalizeKey(rawPattern);

        if (string.IsNullOrWhiteSpace(normalized))
        {
            return new Error("SalesProductRule.EmptyPattern", "Product mapping pattern cannot be empty.", ErrorType.Validation);
        }

        if (normalized.Length > 256)
        {
            return new Error("SalesProductRule.PatternTooLong", "Pattern exceeds 256 characters.", ErrorType.Validation);
        }

        if (targetCategory == SalesCategory.Unmapped)
        {
            return new Error("SalesProductRule.InvalidCategory", "Target sales category cannot be Unmapped.", ErrorType.Validation);
        }

        return new SalesProductRule(
            Guid.NewGuid(),
            matchType,
            normalized,
            targetCategory,
            priority,
            isActive: true,
            utcNow);
    }

    public void UpdateTargetCategory(SalesCategory targetCategory, int priority, bool isActive)
    {
        if (targetCategory != SalesCategory.Unmapped)
        {
            TargetSalesCategory = targetCategory;
        }

        Priority = priority;
        IsActive = isActive;
    }
}
