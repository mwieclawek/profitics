using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Categorization;

/// <summary>
/// Activates or deactivates an existing <see cref="Domain.Entities.CategorizationRule"/>.
/// </summary>
public sealed class ToggleCategorizationRuleCommandHandler
    : ICommandHandler<ToggleCategorizationRuleCommand, UnitValue>
{
    private readonly ICategorizationRuleRepository _ruleRepository;
    private readonly IUnitOfWork _unitOfWork;

    public ToggleCategorizationRuleCommandHandler(
        ICategorizationRuleRepository ruleRepository,
        IUnitOfWork unitOfWork)
    {
        _ruleRepository = ruleRepository ?? throw new ArgumentNullException(nameof(ruleRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task<Result<UnitValue>> HandleAsync(
        ToggleCategorizationRuleCommand command,
        CancellationToken cancellationToken = default)
    {
        var rule = await _ruleRepository.GetByIdAsync(command.RuleId, cancellationToken);
        if (rule is null)
        {
            return DomainErrors.Categorization.RuleNotFound(command.RuleId);
        }

        if (!rule.IsActive && command.IsActive)
        {
            var duplicateExists = await _ruleRepository.ExistsActiveRuleAsync(
                rule.RuleType,
                rule.Pattern,
                cancellationToken);

            if (duplicateExists)
            {
                return DomainErrors.Categorization.DuplicateRule;
            }
        }

        rule.SetActive(command.IsActive);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return UnitValue.Value;
    }
}
