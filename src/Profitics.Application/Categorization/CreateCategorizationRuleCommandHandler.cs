using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;

namespace Profitics.Application.Categorization;

/// <summary>
/// Creates a new active <see cref="CategorizationRule"/> after validating category existence and uniqueness.
/// </summary>
public sealed class CreateCategorizationRuleCommandHandler
    : ICommandHandler<CreateCategorizationRuleCommand, CategorizationRuleDto>
{
    private readonly ICategorizationRuleRepository _ruleRepository;
    private readonly IInvoiceRepository _invoiceRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public CreateCategorizationRuleCommandHandler(
        ICategorizationRuleRepository ruleRepository,
        IInvoiceRepository invoiceRepository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _ruleRepository = ruleRepository ?? throw new ArgumentNullException(nameof(ruleRepository));
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<CategorizationRuleDto>> HandleAsync(
        CreateCategorizationRuleCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(command.RuleType))
        {
            return new Error("CategorizationRule.InvalidRuleType", "Rule type must be valid.", ErrorType.Validation);
        }

        if (command.Priority < 0)
        {
            return new Error("CategorizationRule.InvalidPriority", "Rule priority cannot be negative.", ErrorType.Validation);
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var ruleResult = CategorizationRule.Create(
            command.RuleType,
            command.Pattern,
            command.TargetCategoryId,
            command.Priority,
            utcNow);

        if (ruleResult.IsFailure)
        {
            return ruleResult.Error;
        }

        var categoryExists = await _invoiceRepository.CategoryExistsAsync(command.TargetCategoryId, cancellationToken);
        if (!categoryExists)
        {
            return DomainErrors.Categorization.CategoryNotFound(command.TargetCategoryId);
        }

        var rule = ruleResult.Value;
        var duplicateExists = await _ruleRepository.ExistsActiveRuleAsync(
            command.RuleType,
            rule.Pattern,
            cancellationToken);

        if (duplicateExists)
        {
            return DomainErrors.Categorization.DuplicateRule;
        }

        await _ruleRepository.AddAsync(rule, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var categoryName = await _invoiceRepository.GetCategoryNameAsync(command.TargetCategoryId, cancellationToken);

        return new CategorizationRuleDto(
            rule.Id,
            rule.RuleType,
            rule.Pattern,
            rule.TargetCategoryId,
            categoryName,
            rule.Priority,
            rule.IsActive,
            rule.CreatedAtUtc);
    }
}
