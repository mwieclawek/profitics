using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Application.Sales;

/// <summary>
/// Resolves a normalized GoPOS product name to its <see cref="SalesCategory"/>
/// using explicit CSV column overrides first, then active product mapping rules.
/// </summary>
public sealed class SalesCategoryResolver : ISalesCategoryResolver
{
    public SalesCategory Resolve(
        string normalizedProductName,
        SalesCategory? explicitCsvCategory,
        IReadOnlyList<SalesProductRule> activeRules)
    {
        if (explicitCsvCategory.HasValue && explicitCsvCategory.Value != SalesCategory.Unmapped)
        {
            return explicitCsvCategory.Value;
        }

        var normalizedKey = ProductNameNormalizer.NormalizeKey(normalizedProductName);
        if (string.IsNullOrWhiteSpace(normalizedKey) || activeRules.Count == 0)
        {
            return SalesCategory.Unmapped;
        }

        SalesProductRule? bestExact = null;
        SalesProductRule? bestKeyword = null;

        foreach (var rule in activeRules)
        {
            if (!rule.IsActive || rule.TargetSalesCategory == SalesCategory.Unmapped)
            {
                continue;
            }

            var rulePattern = ProductNameNormalizer.NormalizeKey(rule.Pattern);
            if (string.IsNullOrWhiteSpace(rulePattern))
            {
                continue;
            }

            if (rule.MatchType == SalesRuleMatchType.ExactNormalizedName)
            {
                if (string.Equals(normalizedKey, rulePattern, StringComparison.OrdinalIgnoreCase) &&
                    (bestExact is null || IsHigherPriority(rule, bestExact)))
                {
                    bestExact = rule;
                }
            }
            else if (rule.MatchType == SalesRuleMatchType.KeywordContains)
            {
                if (normalizedKey.Contains(rulePattern, StringComparison.OrdinalIgnoreCase) &&
                    (bestKeyword is null || IsHigherPriority(rule, bestKeyword)))
                {
                    bestKeyword = rule;
                }
            }
        }

        if (bestExact is not null)
        {
            return bestExact.TargetSalesCategory;
        }

        if (bestKeyword is not null)
        {
            return bestKeyword.TargetSalesCategory;
        }

        return SalesCategory.Unmapped;
    }

    private static bool IsHigherPriority(SalesProductRule candidate, SalesProductRule currentBest) =>
        candidate.Priority < currentBest.Priority ||
        (candidate.Priority == currentBest.Priority && candidate.CreatedAtUtc < currentBest.CreatedAtUtc);
}
