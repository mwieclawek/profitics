using FluentValidation;
using Profitics.Application.Common.Requests;

namespace Profitics.Application.Invoices.Manual;

/// <summary>
/// Validates manual (non-KSeF) expense creation commands prior to domain execution.
/// </summary>
public sealed class CreateManualExpenseCommandValidator : AbstractValidator<CreateManualExpenseCommand>
{
    public const int MaxAttachmentSizeBytes = 10 * 1024 * 1024;

    private static readonly string[] AllowedExtensions = [".pdf", ".jpg", ".jpeg", ".png"];

    public CreateManualExpenseCommandValidator()
    {
        RuleFor(x => x.InvoiceNumber)
            .NotEmpty()
            .WithMessage("Numer faktury lub rachunku jest wymagany.")
            .MaximumLength(128)
            .WithMessage("Numer dokumentu nie może przekraczać 128 znaków.");

        RuleFor(x => x.SupplierName)
            .NotEmpty()
            .WithMessage("Nazwa kontrahenta jest wymagana.")
            .MaximumLength(256)
            .WithMessage("Nazwa kontrahenta nie może przekraczać 256 znaków.");

        RuleFor(x => x.TotalNet)
            .GreaterThanOrEqualTo(0.00m)
            .WithMessage("Kwota netto nie może być ujemna.");

        RuleFor(x => x.TotalGross)
            .GreaterThanOrEqualTo(x => x.TotalNet)
            .WithMessage("Kwota brutto nie może być mniejsza niż kwota netto.");

        RuleFor(x => x.CategoryId)
            .GreaterThan(0)
            .WithMessage("Wybierz prawidłową kategorię kosztową.");

        RuleFor(x => x.AttachmentBytes)
            .Must(bytes => bytes is null || bytes.Length <= MaxAttachmentSizeBytes)
            .WithMessage($"Załącznik nie może przekraczać {MaxAttachmentSizeBytes / (1024 * 1024)} MB.");

        RuleFor(x => x.AttachmentFileName)
            .Must(HasAllowedExtension)
            .When(x => !string.IsNullOrWhiteSpace(x.AttachmentFileName) || x.AttachmentBytes is { Length: > 0 })
            .WithMessage("Dozwolone formaty załącznika to: .pdf, .jpg, .jpeg, .png.");
    }

    private static bool HasAllowedExtension(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        var ext = Path.GetExtension(fileName.Trim());
        return AllowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }
}
