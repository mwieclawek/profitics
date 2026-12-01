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
