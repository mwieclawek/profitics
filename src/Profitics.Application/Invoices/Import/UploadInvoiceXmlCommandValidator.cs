using FluentValidation;
using Profitics.Application.Common.Requests;

namespace Profitics.Application.Invoices.Import;

/// <summary>
/// Validates single KSeF XML upload commands before execution.
/// </summary>
public sealed class UploadInvoiceXmlCommandValidator : AbstractValidator<UploadInvoiceXmlCommand>
{
    public const int MaxXmlFileSizeBytes = 5 * 1024 * 1024;

    public UploadInvoiceXmlCommandValidator()
    {
        RuleFor(x => x.FileName)
            .NotEmpty()
            .MaximumLength(260);

        RuleFor(x => x.XmlBytes)
            .NotNull()
            .Must(bytes => bytes is { Length: > 0 })
            .WithMessage("Uploaded XML file cannot be empty.")
            .Must(bytes => bytes is null || bytes.Length <= MaxXmlFileSizeBytes)
            .WithMessage($"XML file exceeds maximum allowed size of {MaxXmlFileSizeBytes / (1024 * 1024)} MB.");

        RuleFor(x => x.ExplicitKsefNumber)
            .MaximumLength(64)
            .When(x => !string.IsNullOrWhiteSpace(x.ExplicitKsefNumber));
    }
}
