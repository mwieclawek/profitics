using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;
using Profitics.Web.Models;
using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Controllers;

/// <summary>
/// Manages invoice filtering, detail inspection, payment registration, and manual category assignment.
/// </summary>
public sealed class InvoicesController : Controller
{
    private readonly IQueryHandler<GetInvoicesListQuery, PagedResult<InvoiceSummaryDto>> _listHandler;
    private readonly IQueryHandler<GetInvoiceDetailQuery, InvoiceDetailDto> _detailHandler;
    private readonly IQueryHandler<GetCostCategoriesQuery, IReadOnlyList<CostCategoryDto>> _categoriesHandler;
    private readonly ICommandHandler<MarkInvoiceAsPaidCommand, UnitValue> _markAsPaidHandler;
    private readonly ICommandHandler<RecordPartialPaymentCommand, UnitValue> _partialPaymentHandler;
    private readonly ICommandHandler<AssignInvoiceCategoryCommand, UnitValue> _assignCategoryHandler;

    public InvoicesController(
        IQueryHandler<GetInvoicesListQuery, PagedResult<InvoiceSummaryDto>> listHandler,
        IQueryHandler<GetInvoiceDetailQuery, InvoiceDetailDto> detailHandler,
        IQueryHandler<GetCostCategoriesQuery, IReadOnlyList<CostCategoryDto>> categoriesHandler,
        ICommandHandler<MarkInvoiceAsPaidCommand, UnitValue> markAsPaidHandler,
        ICommandHandler<RecordPartialPaymentCommand, UnitValue> partialPaymentHandler,
        ICommandHandler<AssignInvoiceCategoryCommand, UnitValue> assignCategoryHandler)
    {
        _listHandler = listHandler;
        _detailHandler = detailHandler;
        _categoriesHandler = categoriesHandler;
        _markAsPaidHandler = markAsPaidHandler;
        _partialPaymentHandler = partialPaymentHandler;
        _assignCategoryHandler = assignCategoryHandler;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        PaymentStatus? status = null,
        int? categoryId = null,
        string? searchTerm = null,
        DateOnly? dateFrom = null,
        DateOnly? dateTo = null,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var normalizedPage = page < 1 ? 1 : page;
        var normalizedPageSize = pageSize is < 10 or > 100 ? 25 : pageSize;

        if (dateFrom.HasValue && dateTo.HasValue && dateFrom.Value > dateTo.Value)
        {
            (dateFrom, dateTo) = (dateTo, dateFrom);
        }

        var listResult = await _listHandler.HandleAsync(
            new GetInvoicesListQuery(status, categoryId, searchTerm, dateFrom, dateTo, normalizedPage, normalizedPageSize),
            cancellationToken);

        var categoriesResult = await _categoriesHandler.HandleAsync(new GetCostCategoriesQuery(), cancellationToken);

        var viewModel = new InvoicesIndexViewModel
        {
            Status = status,
            CategoryId = categoryId,
            SearchTerm = searchTerm,
            DateFrom = dateFrom,
            DateTo = dateTo,
            Invoices = listResult.IsSuccess
                ? listResult.Value
                : new PagedResult<InvoiceSummaryDto>([], 0, normalizedPage, normalizedPageSize),
            Categories = categoriesResult.IsSuccess ? categoriesResult.Value : []
        };

        return View(viewModel);
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id, CancellationToken cancellationToken = default)
    {
        var detailResult = await _detailHandler.HandleAsync(new GetInvoiceDetailQuery(id), cancellationToken);
        if (detailResult.IsFailure)
        {
            TempData["ErrorMessage"] = $"Nie znaleziono wskazanej faktury ({detailResult.Error.Message}).";
            return RedirectToAction(nameof(Index));
        }

        var categoriesResult = await _categoriesHandler.HandleAsync(new GetCostCategoriesQuery(), cancellationToken);

        var viewModel = new InvoiceDetailsViewModel
        {
            Invoice = detailResult.Value,
            Categories = categoriesResult.IsSuccess ? categoriesResult.Value : []
        };

        return View(viewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAsPaid(
        Guid id,
        string? returnUrl = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _markAsPaidHandler.HandleAsync(new MarkInvoiceAsPaidCommand(id), cancellationToken);
        if (result.IsSuccess)
        {
            TempData["SuccessMessage"] = "Faktura została oznaczona jako w pełni opłacona.";
        }
        else
        {
            TempData["ErrorMessage"] = $"Nie udało się oznaczyć faktury jako opłaconej: {result.Error.Message}";
        }

        return RedirectToLocalOrIndex(returnUrl);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordPartialPayment(
        Guid id,
        string? amount,
        string? returnUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (!PolishUiFormatter.TryParseDecimalFlexible(amount, out var parsedAmount) || parsedAmount <= 0m)
        {
            TempData["ErrorMessage"] = "Podaj poprawną kwotę wpłaty częściowej większą od zera (np. 250,00).";
            return RedirectToLocalOrIndex(returnUrl);
        }

        var result = await _partialPaymentHandler.HandleAsync(
            new RecordPartialPaymentCommand(id, parsedAmount),
            cancellationToken);

        if (result.IsSuccess)
        {
            TempData["SuccessMessage"] = $"Zarejestrowano wpłatę częściową w wysokości {PolishUiFormatter.FormatPln(parsedAmount)}.";
        }
        else
        {
            TempData["ErrorMessage"] = $"Nie udało się zarejestrować wpłaty: {result.Error.Message}";
        }

        return RedirectToLocalOrIndex(returnUrl);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AssignCategory(
        Guid id,
        int categoryId,
        bool createSupplierRule = false,
        string? returnUrl = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _assignCategoryHandler.HandleAsync(
            new AssignInvoiceCategoryCommand(id, categoryId, createSupplierRule),
            cancellationToken);

        if (result.IsSuccess)
        {
            TempData["SuccessMessage"] = createSupplierRule
                ? "Zmieniono kategorię faktury oraz zapisano stałą regułę dla NIP dostawcy."
                : "Zmieniono kategorię kosztów faktury.";
        }
        else
        {
            TempData["ErrorMessage"] = $"Nie udało się zmienić kategorii: {result.Error.Message}";
        }

        return RedirectToLocalOrIndex(returnUrl);
    }

    private IActionResult RedirectToLocalOrIndex(string? returnUrl)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }

        return RedirectToAction(nameof(Index));
    }
}
