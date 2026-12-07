using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Application.Categorization;

/// <summary>
/// Categorizes invoices by matching normalized supplier NIP against active <see cref="RuleType.SupplierNip"/> rules.
/// </summary>
public sealed class SupplierNipCategorizationStrategy : ICategorizationStrategy
{
    public int Order => 1;

    public Task<CategorizationDecisionDto?> TryCategorizeAsync(
        Invoice invoice,
        IReadOnlyList<CategorizationRule> activeRules,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentNullException.ThrowIfNull(activeRules);

        if (invoice.SupplierNip is null)
        {
            return Task.FromResult<CategorizationDecisionDto?>(null);
        }

        var supplierNipValue = invoice.SupplierNip.Value;
        var matchedRule = activeRules
            .Where(rule => rule.IsActive && rule.RuleType == RuleType.SupplierNip)
            .OrderBy(rule => rule.Priority)
            .ThenBy(rule => rule.CreatedAtUtc)
            .FirstOrDefault(rule => string.Equals(rule.Pattern, supplierNipValue, StringComparison.Ordinal));

        if (matchedRule is null)
        {
            return Task.FromResult<CategorizationDecisionDto?>(null);
        }

        var decision = new CategorizationDecisionDto(
            matchedRule.TargetCategoryId,
            CategorizationSource.SupplierNipRule,
            $"Matched supplier NIP rule '{matchedRule.Pattern}' (priority {matchedRule.Priority}).");

        return Task.FromResult<CategorizationDecisionDto?>(decision);
    }
}
