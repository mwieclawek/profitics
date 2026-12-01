using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Categorization;

/// <summary>
/// Deletes an existing categorization rule.
/// </summary>
public sealed class DeleteCategorizationRuleCommandHandler
    : ICommandHandler<DeleteCategorizationRuleCommand, UnitValue>
{
    private readonly ICategorizationRuleRepository _ruleRepository;
    private readonly IUnitOfWork _unitOfWork;

    public DeleteCategorizationRuleCommandHandler(
        ICategorizationRuleRepository ruleRepository,
        IUnitOfWork unitOfWork)
    {
        _ruleRepository = ruleRepository ?? throw new ArgumentNullException(nameof(ruleRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task<Result<UnitValue>> HandleAsync(
        DeleteCategorizationRuleCommand command,
        CancellationToken cancellationToken = default)
    {
        var rule = await _ruleRepository.GetByIdAsync(command.RuleId, cancellationToken);
        if (rule is null)
        {
            return DomainErrors.Categorization.RuleNotFound(command.RuleId);
        }

        _ruleRepository.Remove(rule);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return UnitValue.Value;
    }
}
