using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Sales;

/// <summary>
/// Returns configured GoPOS product categorization rules.
/// </summary>
public sealed class GetSalesProductRulesQueryHandler : IQueryHandler<GetSalesProductRulesQuery, IReadOnlyList<SalesProductRuleDto>>
{
    private readonly ISalesRepository _salesRepository;

    public GetSalesProductRulesQueryHandler(ISalesRepository salesRepository)
    {
        _salesRepository = salesRepository;
    }

    public async Task<Result<IReadOnlyList<SalesProductRuleDto>>> HandleAsync(
        GetSalesProductRulesQuery query,
        CancellationToken cancellationToken = default)
    {
        var rules = await _salesRepository.GetProductRulesAsync(query.ActiveOnly, cancellationToken);

        IReadOnlyList<SalesProductRuleDto> dtos = rules
            .Select(rule => new SalesProductRuleDto(
                rule.Id,
                rule.MatchType,
                rule.Pattern,
                rule.TargetSalesCategory,
                rule.Priority,
                rule.IsActive,
                rule.CreatedAtUtc))
            .ToList();

        return Result.Success(dtos);
    }
}
