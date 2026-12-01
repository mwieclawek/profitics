using Profitics.Domain.Common;
using Profitics.Domain.Enums;
using Profitics.Domain.ValueObjects;

namespace Profitics.Domain.Entities;

/// <summary>
/// Automated invoice categorization rule matching either supplier NIP or product keywords in FaWiersz.
/// </summary>
public sealed class CategorizationRule : Entity<Guid>
{
    private CategorizationRule() { }

    private CategorizationRule(
        Guid id,
        RuleType ruleType,
        string pattern,
        int targetCategoryId,
        int priority,
        bool isActive,
        DateTime createdAtUtc)
    {
        Id = id;
        RuleType = ruleType;
        Pattern = pattern;
        TargetCategoryId = targetCategoryId;
        Priority = priority;
        IsActive = isActive;
        CreatedAtUtc = createdAtUtc;
    }

    public RuleType RuleType { get; private set; }

    public string Pattern { get; private set; } = string.Empty;

    public int TargetCategoryId { get; private set; }

    public CostCategory? TargetCategory { get; private set; }

    public int Priority { get; private set; }

    public bool IsActive { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public static Result<CategorizationRule> Create(
        RuleType ruleType,
        string? rawPattern,
        int targetCategoryId,
        int priority,
        DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(rawPattern))
        {
            return new Error("CategorizationRule.EmptyPattern", "Rule pattern cannot be empty.", ErrorType.Validation);
        }

        string normalizedPattern;
        if (ruleType == RuleType.SupplierNip)
        {
            var nipResult = Nip.Create(rawPattern);
            if (nipResult.IsFailure)
            {
                return nipResult.Error;
            }

            normalizedPattern = nipResult.Value.Value;
        }
        else
        {
            normalizedPattern = rawPattern.Trim();
            if (normalizedPattern.Length > 200)
            {
                return new Error("CategorizationRule.PatternTooLong", "Keyword pattern cannot exceed 200 characters.", ErrorType.Validation);
            }
        }

        if (targetCategoryId <= 0)
        {
            return new Error("CategorizationRule.InvalidCategory", "Target category must be valid.", ErrorType.Validation);
        }

        return new CategorizationRule(
            Guid.NewGuid(),
            ruleType,
            normalizedPattern,
            targetCategoryId,
            priority,
            isActive: true,
            utcNow);
    }

    public void SetActive(bool isActive) => IsActive = isActive;
}
