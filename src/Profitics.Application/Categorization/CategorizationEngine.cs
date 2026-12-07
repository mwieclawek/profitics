using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Profitics.Application.Categorization;

/// <summary>
/// Evaluates ordered <see cref="ICategorizationStrategy"/> implementations against active categorization rules.
/// </summary>
public sealed class CategorizationEngine : ICategorizationEngine
{
    private readonly ICategorizationRuleRepository _ruleRepository;
    private readonly IReadOnlyList<ICategorizationStrategy> _orderedStrategies;
    private readonly ILogger<CategorizationEngine> _logger;

    public CategorizationEngine(
        ICategorizationRuleRepository ruleRepository,
        IEnumerable<ICategorizationStrategy> strategies,
        ILogger<CategorizationEngine>? logger = null)
    {
        _ruleRepository = ruleRepository ?? throw new ArgumentNullException(nameof(ruleRepository));
        ArgumentNullException.ThrowIfNull(strategies);

        _orderedStrategies = strategies.OrderBy(s => s.Order).ToList();
        _logger = logger ?? NullLogger<CategorizationEngine>.Instance;
    }

    public async Task<CategorizationDecisionDto> CategorizeAsync(
        Invoice invoice,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invoice);

        var loadedRules = await _ruleRepository.GetAllAsync(activeOnly: true, cancellationToken);
        var activeRules = loadedRules.Where(rule => rule.IsActive).ToList();

        foreach (var strategy in _orderedStrategies)
        {
            var decision = await strategy.TryCategorizeAsync(invoice, activeRules, cancellationToken);
            if (decision is not null)
            {
                _logger.LogDebug(
                    "Categorized invoice {InvoiceNumber} (NIP {SupplierNip}) to category {CategoryId} via {Source}: {Reason}",
                    invoice.InvoiceNumber.Value,
                    invoice.SupplierNip?.Value ?? "none",
                    decision.CategoryId,
                    decision.Source,
                    decision.MatchedReason);

                return decision;
            }
        }

        return new CategorizationDecisionDto(
            CostCategory.UnassignedId,
            CategorizationSource.FallbackUnassigned,
            "No categorization strategy matched; assigned to fallback category.");
    }
}
