using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;
using Profitics.Application.Common.Models;
using Profitics.Domain.Enums;

namespace Profitics.Web.Models;

public sealed class InvoicesIndexViewModel
{
    public PaymentStatus? Status { get; init; }

    public int? CategoryId { get; init; }

    public string? SearchTerm { get; init; }

    public DateOnly? DateFrom { get; init; }

    public DateOnly? DateTo { get; init; }

    public required PagedResult<InvoiceSummaryDto> Invoices { get; init; }

    public required IReadOnlyList<CostCategoryDto> Categories { get; init; }
}

public sealed class InvoiceDetailsViewModel
{
    public required InvoiceDetailDto Invoice { get; init; }

    public required IReadOnlyList<CostCategoryDto> Categories { get; init; }
}

public sealed class CreateManualExpenseViewModel
{
    [Required(ErrorMessage = "Podaj numer dokumentu lub faktury.")]
    [MaxLength(128, ErrorMessage = "Numer dokumentu nie może przekraczać 128 znaków.")]
    [Display(Name = "Numer dokumentu / faktury")]
    public string InvoiceNumber { get; set; } = string.Empty;

    [Required(ErrorMessage = "Podaj nazwę kontrahenta.")]
    [MaxLength(256, ErrorMessage = "Nazwa kontrahenta nie może przekraczać 256 znaków.")]
    [Display(Name = "Nazwa kontrahenta / dostawcy")]
    public string SupplierName { get; set; } = string.Empty;

    [Display(Name = "NIP kontrahenta (opcjonalnie)")]
    public string? SupplierNip { get; set; }

    [Required(ErrorMessage = "Podaj datę wystawienia.")]
    [Display(Name = "Data wystawienia")]
    public DateOnly IssueDate { get; set; }

    [Required(ErrorMessage = "Podaj termin płatności.")]
    [Display(Name = "Termin płatności")]
    public DateOnly DueDate { get; set; }

    [Required(ErrorMessage = "Podaj kod waluty (np. PLN).")]
    [StringLength(3, MinimumLength = 3, ErrorMessage = "Kod waluty musi składać się z 3 liter (np. PLN).")]
    [Display(Name = "Waluta")]
    public string Currency { get; set; } = "PLN";

    [Required(ErrorMessage = "Podaj kwotę netto.")]
    [Display(Name = "Kwota netto")]
    public string TotalNet { get; set; } = string.Empty;

    [Required(ErrorMessage = "Podaj kwotę brutto.")]
    [Display(Name = "Kwota brutto")]
    public string TotalGross { get; set; } = string.Empty;

    [Range(1, int.MaxValue, ErrorMessage = "Wybierz kategorię kosztów.")]
    [Display(Name = "Kategoria kosztów")]
    public int CategoryId { get; set; }

    [Display(Name = "Wydatek już opłacony")]
    public bool IsPaid { get; set; }

    [Display(Name = "Metoda płatności")]
    public PaymentMethod? PaymentMethod { get; set; }

    [Display(Name = "Załącznik (PDF / JPG / PNG, maks. 10 MB)")]
    public IFormFile? Attachment { get; set; }

    public IReadOnlyList<CostCategoryDto> Categories { get; set; } = [];
}
