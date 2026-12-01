using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Application.Categorization;

/// <summary>
/// Categorizes invoices by evaluating active <see cref="RuleType.ProductKeyword"/> rules across invoice lines,
/// accumulating line net amounts per target category and selecting the highest-weighted category.
/// </summary>
public sealed class ProductKeywordCategorizationStrategy : ICategorizationStrategy
{
    public int Order => 2;

    public Task<CategorizationDecisionDto?> TryCategorizeAsync(
        Invoice invoice,
        IReadOnlyList<CategorizationRule> activeRules,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentNullException.ThrowIfNull(activeRules);

        if (invoice.Lines.Count == 0)
        {
            return Task.FromResult<CategorizationDecisionDto?>(null);
        }

        var keywordRules = activeRules
            .Where(rule => rule.IsActive
                           && rule.RuleType == RuleType.ProductKeyword
                           && !string.IsNullOrWhiteSpace(rule.Pattern))
            .OrderBy(rule => rule.Priority)
            .ThenBy(rule => rule.CreatedAtUtc)
            .ToList();

        if (keywordRules.Count == 0)
        {
            return Task.FromResult<CategorizationDecisionDto?>(null);
        }

        var categoryBuckets = new Dictionary<int, CategoryScoreBucket>();

        foreach (var line in invoice.Lines)
        {
            foreach (var rule in keywordRules)
            {
                if (!line.ProductName.Contains(rule.Pattern, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var weight = line.NetAmount > 0.00m ? line.NetAmount : 1.00m;
                var displayOrder = rule.TargetCategory?.DisplayOrder ?? rule.TargetCategoryId;

                if (categoryBuckets.TryGetValue(rule.TargetCategoryId, out var existing))
                {
                    var bestDisplayOrder = rule.TargetCategory is not null
                        ? rule.TargetCategory.DisplayOrder
                        : existing.DisplayOrder;

                    categoryBuckets[rule.TargetCategoryId] = existing with
                    {
                        Weight = existing.Weight + weight,
                        DisplayOrder = bestDisplayOrder
                    };
                }
                else
                {
                    categoryBuckets[rule.TargetCategoryId] = new CategoryScoreBucket(
                        rule.TargetCategoryId,
                        weight,
                        displayOrder,
                        rule.Pattern);
                }

                break;
            }
        }

        if (categoryBuckets.Count == 0)
        {
            return Task.FromResult<CategorizationDecisionDto?>(null);
        }

        var winner = categoryBuckets.Values
            .OrderByDescending(bucket => bucket.Weight)
            .ThenBy(bucket => bucket.DisplayOrder)
            .ThenBy(bucket => bucket.CategoryId)
            .First();

        var decision = new CategorizationDecisionDto(
            winner.CategoryId,
            CategorizationSource.KeywordRule,
            $"Matched product keyword rules (primary '{winner.FirstMatchedPattern}', weighted net total {winner.Weight:F2}).");

        return Task.FromResult<CategorizationDecisionDto?>(decision);
    }

    private readonly record struct CategoryScoreBucket(
        int CategoryId,
        decimal Weight,
        int DisplayOrder,
        string FirstMatchedPattern);
}
