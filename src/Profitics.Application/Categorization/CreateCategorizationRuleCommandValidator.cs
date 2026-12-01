using FluentValidation;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Enums;
using Profitics.Domain.ValueObjects;

namespace Profitics.Application.Categorization;

/// <summary>
/// Validates inputs for creating a new automated invoice categorization rule.
/// </summary>
public sealed class CreateCategorizationRuleCommandValidator : AbstractValidator<CreateCategorizationRuleCommand>
{
    public CreateCategorizationRuleCommandValidator()
    {
        RuleFor(x => x.RuleType)
            .IsInEnum()
            .WithMessage("Rule type must be valid.");

        RuleFor(x => x.Pattern)
            .NotEmpty()
            .WithMessage("Rule pattern cannot be empty.")
            .MaximumLength(200)
            .WithMessage("Rule pattern cannot exceed 200 characters.");

        RuleFor(x => x.Pattern)
            .Must(pattern => Nip.Create(pattern).IsSuccess)
            .When(x => x.RuleType == RuleType.SupplierNip && !string.IsNullOrWhiteSpace(x.Pattern))
            .WithMessage("Pattern must be a valid 10-digit Polish NIP for SupplierNip rules.");

        RuleFor(x => x.TargetCategoryId)
            .GreaterThan(0)
            .WithMessage("Target category ID must be positive.");

        RuleFor(x => x.Priority)
            .GreaterThanOrEqualTo(0)
            .WithMessage("Rule priority cannot be negative.");
    }
}
