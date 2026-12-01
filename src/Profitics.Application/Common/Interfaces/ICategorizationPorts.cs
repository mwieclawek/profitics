using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;

namespace Profitics.Application.Common.Interfaces;

public interface ICategorizationStrategy
{
    int Order { get; }

    Task<CategorizationDecisionDto?> TryCategorizeAsync(
        Invoice invoice,
        IReadOnlyList<CategorizationRule> activeRules,
        CancellationToken cancellationToken = default);
}

public interface ICategorizationEngine
{
    Task<CategorizationDecisionDto> CategorizeAsync(
        Invoice invoice,
        CancellationToken cancellationToken = default);
}
