using Profitics.Application.Common.Models;

namespace Profitics.Web.Models;

public sealed class RulesViewModel
{
    public required IReadOnlyList<CostCategoryDto> CostCategories { get; init; }

    public required IReadOnlyList<CategorizationRuleDto> CategorizationRules { get; init; }

    public required IReadOnlyList<SalesProductRuleDto> SalesRules { get; init; }

    public required IReadOnlyList<UnmappedProductDto> UnmappedProducts { get; init; }
}
