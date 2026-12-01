using FluentValidation;
using Profitics.Application.Common.Requests;

namespace Profitics.Application.Payments;

/// <summary>
/// Validates partial payment commands prior to domain execution.
/// </summary>
public sealed class RecordPartialPaymentCommandValidator : AbstractValidator<RecordPartialPaymentCommand>
{
    public RecordPartialPaymentCommandValidator()
    {
        RuleFor(x => x.InvoiceId)
            .NotEmpty()
            .WithMessage("Invoice ID is required.");

        RuleFor(x => x.Amount)
            .GreaterThan(0.00m)
            .WithMessage("Payment amount must be greater than zero.");
    }
}
