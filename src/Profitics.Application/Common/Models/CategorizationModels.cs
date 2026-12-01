using Profitics.Domain.Enums;

namespace Profitics.Application.Common.Models;

public sealed record CategorizationDecisionDto(
    int CategoryId,
    CategorizationSource Source,
    string MatchedReason);

public sealed record CostCategoryDto(
    int Id,
    string Code,
    string Name,
    int SalesGroupCorrelation,
    bool IsSystem,
    int DisplayOrder);

public sealed record CategorizationRuleDto(
    Guid Id,
    RuleType RuleType,
    string Pattern,
    int TargetCategoryId,
    string TargetCategoryName,
    int Priority,
    bool IsActive,
    DateTime CreatedAtUtc);
