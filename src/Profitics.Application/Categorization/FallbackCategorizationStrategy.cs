using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Application.Categorization;

/// <summary>
/// Final fallback strategy assigning unmatched invoices to <see cref="CostCategory.UnassignedId"/>.
/// </summary>
public sealed class FallbackCategorizationStrategy : ICategorizationStrategy
{
    public int Order => 3;

    public Task<CategorizationDecisionDto?> TryCategorizeAsync(
        Invoice invoice,
        IReadOnlyList<CategorizationRule> activeRules,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invoice);

        var decision = new CategorizationDecisionDto(
            CostCategory.UnassignedId,
            CategorizationSource.FallbackUnassigned,
            "No supplier NIP or product keyword rule matched; assigned to fallback category.");

        return Task.FromResult<CategorizationDecisionDto?>(decision);
    }
}
