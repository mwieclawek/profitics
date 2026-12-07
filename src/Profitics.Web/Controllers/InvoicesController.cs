using Microsoft.AspNetCore.Mvc;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;
using Profitics.Web.Models;

namespace Profitics.Web.Controllers;

/// <summary>
/// Manages invoice filtering, manual non-KSeF expense entry, detail inspection,
/// payment registration with payment methods, CSV/PDF exports, and manual category assignment.
/// </summary>
public sealed class InvoicesController : Controller
{
    private readonly TimeProvider _timeProvider;
    private readonly IQueryHandler<GetInvoicesListQuery, PagedResult<InvoiceSummaryDto>> _listHandler;
    private readonly IQueryHandler<GetInvoiceDetailQuery, InvoiceDetailDto> _detailHandler;
    private readonly IQueryHandler<GetCostCategoriesQuery, IReadOnlyList<CostCategoryDto>> _categoriesHandler;
    private readonly ICommandHandler<MarkInvoiceAsPaidCommand, UnitValue> _markAsPaidHandler;
    private readonly ICommandHandler<RecordPartialPaymentCommand, UnitValue> _partialPaymentHandler;
    private readonly ICommandHandler<AssignInvoiceCategoryCommand, UnitValue> _assignCategoryHandler;
    private readonly ICommandHandler<CreateManualExpenseCommand, ImportInvoiceResultDto> _createManualHandler;
    private readonly IQueryHandler<ExportInvoicesCsvQuery, FileExportDto> _exportCsvHandler;
    private readonly IQueryHandler<GenerateInvoicePdfQuery, FileExportDto> _pdfHandler;

    public InvoicesController(
        TimeProvider timeProvider,
        IQueryHandler<GetInvoicesListQuery, PagedResult<InvoiceSummaryDto>> listHandler,
        IQueryHandler<GetInvoiceDetailQuery, InvoiceDetailDto> detailHandler,
        IQueryHandler<GetCostCategoriesQuery, IReadOnlyList<CostCategoryDto>> categoriesHandler,
        ICommandHandler<MarkInvoiceAsPaidCommand, UnitValue> markAsPaidHandler,
        ICommandHandler<RecordPartialPaymentCommand, UnitValue> partialPaymentHandler,
        ICommandHandler<AssignInvoiceCategoryCommand, UnitValue> assignCategoryHandler,
        ICommandHandler<CreateManualExpenseCommand, ImportInvoiceResultDto> createManualHandler,
        IQueryHandler<ExportInvoicesCsvQuery, FileExportDto> exportCsvHandler,
        IQueryHandler<GenerateInvoicePdfQuery, FileExportDto> pdfHandler)
    {
        _timeProvider = timeProvider;
        _listHandler = listHandler;
        _detailHandler = detailHandler;
        _categoriesHandler = categoriesHandler;
        _markAsPaidHandler = markAsPaidHandler;
        _partialPaymentHandler = partialPaymentHandler;
        _assignCategoryHandler = assignCategoryHandler;
        _createManualHandler = createManualHandler;
        _exportCsvHandler = exportCsvHandler;
        _pdfHandler = pdfHandler;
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
    public async Task<IActionResult> CreateManual(CancellationToken cancellationToken = default)
    {
        var today = PolishTimeHelper.GetToday(_timeProvider);
        var categoriesResult = await _categoriesHandler.HandleAsync(new GetCostCategoriesQuery(), cancellationToken);
        var categories = categoriesResult.IsSuccess ? categoriesResult.Value : [];

        var viewModel = new CreateManualExpenseViewModel
        {
            IssueDate = today,
            DueDate = today.AddDays(14),
            Currency = "PLN",
            CategoryId = categories.FirstOrDefault()?.Id ?? 1,
            Categories = categories
        };

        return View(viewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(15 * 1024 * 1024)]
    public async Task<IActionResult> CreateManual(
        CreateManualExpenseViewModel model,
        CancellationToken cancellationToken = default)
    {
        var categoriesResult = await _categoriesHandler.HandleAsync(new GetCostCategoriesQuery(), cancellationToken);
        model.Categories = categoriesResult.IsSuccess ? categoriesResult.Value : [];

        if (!PolishUiFormatter.TryParseDecimalFlexible(model.TotalNet, out var totalNet) || totalNet < 0m)
        {
            ModelState.AddModelError(nameof(model.TotalNet), "Podaj poprawną, nieujemną kwotę netto (np. 250,00).");
        }

        if (!PolishUiFormatter.TryParseDecimalFlexible(model.TotalGross, out var totalGross) || totalGross < 0m)
        {
            ModelState.AddModelError(nameof(model.TotalGross), "Podaj poprawną, nieujemną kwotę brutto (np. 307,50).");
        }
        else if (ModelState.IsValid && totalGross < totalNet)
        {
            ModelState.AddModelError(nameof(model.TotalGross), "Kwota brutto nie może być mniejsza niż kwota netto.");
        }

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        byte[]? attachmentBytes = null;
        string? attachmentFileName = null;
        string? attachmentContentType = null;

        if (model.Attachment is { Length: > 0 })
        {
            using var ms = new MemoryStream();
            await model.Attachment.CopyToAsync(ms, cancellationToken);
            attachmentBytes = ms.ToArray();
            attachmentFileName = model.Attachment.FileName;
            attachmentContentType = model.Attachment.ContentType;
        }

        var command = new CreateManualExpenseCommand(
            model.InvoiceNumber,
            string.IsNullOrWhiteSpace(model.SupplierNip) ? null : model.SupplierNip.Trim(),
            model.SupplierName,
            model.IssueDate,
            model.DueDate,
            model.Currency,
            totalNet,
            totalGross,
            model.CategoryId,
            model.IsPaid,
            model.PaymentMethod,
            attachmentFileName,
            attachmentBytes,
            attachmentContentType);

        var result = await _createManualHandler.HandleAsync(command, cancellationToken);
        if (result.IsFailure)
        {
            ModelState.AddModelError(string.Empty, result.Error.Message);
            return View(model);
        }

        TempData["SuccessMessage"] =
            $"Dodano koszt ręczny {result.Value.InvoiceNumber} ({PolishUiFormatter.FormatPln(result.Value.TotalGross)}).";
        return RedirectToAction(nameof(Details), new { id = result.Value.InvoiceId });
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

    [HttpGet("/Invoices/ExportCsv")]
    public async Task<IActionResult> ExportCsv(
        PaymentStatus? status = null,
        int? categoryId = null,
        string? searchTerm = null,
        DateOnly? dateFrom = null,
        DateOnly? dateTo = null,
        CancellationToken cancellationToken = default)
    {
        if (dateFrom.HasValue && dateTo.HasValue && dateFrom.Value > dateTo.Value)
        {
            (dateFrom, dateTo) = (dateTo, dateFrom);
        }

        var result = await _exportCsvHandler.HandleAsync(
            new ExportInvoicesCsvQuery(status, categoryId, searchTerm, dateFrom, dateTo),
            cancellationToken);

        if (result.IsFailure)
        {
            TempData["ErrorMessage"] = $"Nie udało się wyeksportować listy faktur do CSV: {result.Error.Message}";
            return RedirectToAction(nameof(Index), new { status, categoryId, searchTerm, dateFrom, dateTo });
        }

        return File(result.Value.Content, result.Value.ContentType, result.Value.FileName);
    }

    [HttpGet("/Invoices/{id:guid}/Pdf")]
    public async Task<IActionResult> Pdf(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await _pdfHandler.HandleAsync(new GenerateInvoicePdfQuery(id), cancellationToken);
        if (result.IsFailure)
        {
            TempData["ErrorMessage"] = $"Nie udało się wygenerować podglądu PDF: {result.Error.Message}";
            return RedirectToAction(nameof(Index));
        }

        Response.Headers.ContentDisposition = $"inline; filename=\"{result.Value.FileName}\"";
        return File(result.Value.Content, result.Value.ContentType);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAsPaid(
        Guid id,
        PaymentMethod? paymentMethod = null,
        string? returnUrl = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _markAsPaidHandler.HandleAsync(
            new MarkInvoiceAsPaidCommand(id, paymentMethod),
            cancellationToken);

        if (result.IsSuccess)
        {
            TempData["SuccessMessage"] = paymentMethod.HasValue
                ? $"Faktura została oznaczona jako opłacona ({PolishUiFormatter.GetPaymentMethodLabel(paymentMethod)})."
                : "Faktura została oznaczona jako w pełni opłacona.";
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
        PaymentMethod? paymentMethod = null,
        string? returnUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (!PolishUiFormatter.TryParseDecimalFlexible(amount, out var parsedAmount) || parsedAmount <= 0m)
        {
            TempData["ErrorMessage"] = "Podaj poprawną kwotę wpłaty częściowej większą od zera (np. 250,00).";
            return RedirectToLocalOrIndex(returnUrl);
        }

        var result = await _partialPaymentHandler.HandleAsync(
            new RecordPartialPaymentCommand(id, parsedAmount, paymentMethod),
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
