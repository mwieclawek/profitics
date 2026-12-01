using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Categorization;

/// <summary>
/// Handles retrieval of categorization rules ordered by priority.
/// </summary>
public sealed class GetCategorizationRulesQueryHandler
    : IQueryHandler<GetCategorizationRulesQuery, IReadOnlyList<CategorizationRuleDto>>
{
    private readonly ICategorizationRuleRepository _ruleRepository;

    public GetCategorizationRulesQueryHandler(ICategorizationRuleRepository ruleRepository)
    {
        _ruleRepository = ruleRepository ?? throw new ArgumentNullException(nameof(ruleRepository));
    }

    public async Task<Result<IReadOnlyList<CategorizationRuleDto>>> HandleAsync(
        GetCategorizationRulesQuery query,
        CancellationToken cancellationToken = default)
    {
        var rules = await _ruleRepository.GetAllAsync(query.ActiveOnly, cancellationToken);

        IReadOnlyList<CategorizationRuleDto> dtos = rules
            .OrderBy(rule => rule.Priority)
            .ThenBy(rule => rule.RuleType)
            .ThenBy(rule => rule.CreatedAtUtc)
            .Select(rule => new CategorizationRuleDto(
                rule.Id,
                rule.RuleType,
                rule.Pattern,
                rule.TargetCategoryId,
                rule.TargetCategory?.Name ?? string.Empty,
                rule.Priority,
                rule.IsActive,
                rule.CreatedAtUtc))
            .ToList();

        return Result.Success(dtos);
    }
}
