using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;
using Profitics.Web.Api;
using Profitics.Web.Models;

namespace Profitics.Web.Controllers;

/// <summary>
/// Handles manual KSeF XML uploads, GoPOS sales CSV imports, and KSeF 2.0 backfill/polling triggers.
/// </summary>
public sealed class UploadsController : Controller
{
    private const string XmlResultTempDataKey = "LastXmlBatchResultJson";
    private const string CsvResultTempDataKey = "LastCsvImportResultJson";
    private const string SyncResultTempDataKey = "LastKsefSyncResultJson";

    private readonly IQueryHandler<GetKsefSyncLogsQuery, IReadOnlyList<KsefSyncLogDto>> _syncLogsHandler;
    private readonly IQueryHandler<GetSalesImportBatchesQuery, IReadOnlyList<SalesImportBatchDto>> _salesBatchesHandler;
    private readonly IQueryHandler<GetKsefConfigurationQuery, KsefConfigurationDto> _ksefConfigHandler;
    private readonly IQueryHandler<GetKsefSyncStatusQuery, KsefSyncStatusDto> _syncStatusHandler;
    private readonly ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> _singleXmlHandler;
    private readonly ICommandHandler<UploadInvoiceBatchCommand, BatchImportInvoicesResultDto> _batchXmlHandler;
    private readonly ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto> _csvImportHandler;
    private readonly ICommandHandler<SyncKsefInvoicesCommand, KsefSyncResultDto> _syncKsefHandler;
    private readonly ICommandHandler<StartKsefBackfillCommand, KsefSyncStatusDto> _startBackfillHandler;
    private readonly ICommandHandler<StartKsefIncrementalSyncCommand, KsefSyncStatusDto> _startIncrementalHandler;
    private readonly TimeProvider _timeProvider;

    public UploadsController(
        IQueryHandler<GetKsefSyncLogsQuery, IReadOnlyList<KsefSyncLogDto>> syncLogsHandler,
        IQueryHandler<GetSalesImportBatchesQuery, IReadOnlyList<SalesImportBatchDto>> salesBatchesHandler,
        IQueryHandler<GetKsefConfigurationQuery, KsefConfigurationDto> ksefConfigHandler,
        IQueryHandler<GetKsefSyncStatusQuery, KsefSyncStatusDto> syncStatusHandler,
        ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> singleXmlHandler,
        ICommandHandler<UploadInvoiceBatchCommand, BatchImportInvoicesResultDto> batchXmlHandler,
        ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto> csvImportHandler,
        ICommandHandler<SyncKsefInvoicesCommand, KsefSyncResultDto> syncKsefHandler,
        ICommandHandler<StartKsefBackfillCommand, KsefSyncStatusDto> startBackfillHandler,
        ICommandHandler<StartKsefIncrementalSyncCommand, KsefSyncStatusDto> startIncrementalHandler,
        TimeProvider timeProvider)
    {
        _syncLogsHandler = syncLogsHandler;
        _salesBatchesHandler = salesBatchesHandler;
        _ksefConfigHandler = ksefConfigHandler;
        _syncStatusHandler = syncStatusHandler;
        _singleXmlHandler = singleXmlHandler;
        _batchXmlHandler = batchXmlHandler;
        _csvImportHandler = csvImportHandler;
        _syncKsefHandler = syncKsefHandler;
        _startBackfillHandler = startBackfillHandler;
        _startIncrementalHandler = startIncrementalHandler;
        _timeProvider = timeProvider;
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken = default)
    {
        var syncLogsResult = await _syncLogsHandler.HandleAsync(new GetKsefSyncLogsQuery(20), cancellationToken);
        var batchesResult = await _salesBatchesHandler.HandleAsync(new GetSalesImportBatchesQuery(20), cancellationToken);
        var ksefConfigResult = await _ksefConfigHandler.HandleAsync(new GetKsefConfigurationQuery(), cancellationToken);
        var syncStatusResult = await _syncStatusHandler.HandleAsync(new GetKsefSyncStatusQuery(), cancellationToken);

        var ksefStatus = ksefConfigResult.IsSuccess
            ? ksefConfigResult.Value.ConnectionStatus
            : KsefConnectionStatus.NotConfigured;

        var hasCredentials = ksefConfigResult.IsSuccess
            && (ksefConfigResult.Value.HasToken || ksefConfigResult.Value.HasCertificate);

        var syncLogs = syncLogsResult.IsSuccess ? syncLogsResult.Value : [];

        var viewModel = new UploadsViewModel
        {
            KsefStatus = ksefStatus,
            SyncLogs = syncLogs,
            SalesBatches = batchesResult.IsSuccess ? batchesResult.Value : [],
            LastXmlBatchResult = DeserializeTempData<BatchImportInvoicesResultDto>(XmlResultTempDataKey),
            LastCsvImportResult = DeserializeTempData<ImportSalesResultDto>(CsvResultTempDataKey),
            LastKsefSyncResult = DeserializeTempData<KsefSyncResultDto>(SyncResultTempDataKey),
            SyncPanel = new KsefSyncPanelViewModel
            {
                KsefStatus = ksefStatus,
                HasCredentials = hasCredentials,
                ReturnController = "Uploads",
                SyncStatus = syncStatusResult.IsSuccess ? syncStatusResult.Value : null,
                SyncLogs = syncLogs
            }
        };

        return View(viewModel);
    }

    [HttpGet("/Invoices/Upload")]
    public IActionResult LegacyInvoicesUploadRedirect() => RedirectToAction(nameof(Index));

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(30 * 1024 * 1024)]
    public async Task<IActionResult> UploadXml(
        List<IFormFile>? files,
        string? explicitKsefNumber = null,
        CancellationToken cancellationToken = default)
    {
        var uploaded = files?.Where(f => f is not null).ToList() ?? [];
        if (uploaded.Count == 0)
        {
            TempData["ErrorMessage"] = "Wybierz co najmniej jeden plik XML z fakturą KSeF przed wysłaniem formularza.";
            return RedirectToAction(nameof(Index));
        }

        if (uploaded.Count == 1)
        {
            var file = uploaded[0];
            var bytes = await ReadFormFileBytesAsync(file, cancellationToken);
            var singleResult = await _singleXmlHandler.HandleAsync(
                new UploadInvoiceXmlCommand(file.FileName, bytes, explicitKsefNumber, IngestionSource.ManualUpload),
                cancellationToken);

            if (singleResult.IsSuccess)
            {
                var summary = new BatchImportInvoicesResultDto(
                    TotalFiles: 1,
                    ImportedCount: 1,
                    SkippedDuplicateCount: 0,
                    FailedCount: 0,
                    ImportedInvoices: [singleResult.Value],
                    Failures: []);

                StoreTempData(XmlResultTempDataKey, summary);
                TempData["SuccessMessage"] =
                    $"Zaimportowano fakturę {singleResult.Value.InvoiceNumber} (kategoria: {singleResult.Value.CategoryName}).";
            }
            else
            {
                var isDuplicate = singleResult.Error.Type == ErrorType.Conflict;
                var summary = new BatchImportInvoicesResultDto(
                    TotalFiles: 1,
                    ImportedCount: 0,
                    SkippedDuplicateCount: isDuplicate ? 1 : 0,
                    FailedCount: isDuplicate ? 0 : 1,
                    ImportedInvoices: [],
                    Failures: [new BatchImportItemFailureDto(file.FileName, singleResult.Error.Code, singleResult.Error.Message, isDuplicate)]);

                StoreTempData(XmlResultTempDataKey, summary);
                if (isDuplicate)
                {
                    TempData["WarningMessage"] = $"Plik '{file.FileName}' został pominięty — faktura istnieje już w systemie.";
                }
                else
                {
                    TempData["ErrorMessage"] = $"Błąd importu '{file.FileName}': {singleResult.Error.Message}";
                }
            }

            return RedirectToAction(nameof(Index));
        }

        var payloads = new List<UploadXmlFilePayload>(uploaded.Count);
        foreach (var file in uploaded)
        {
            var bytes = await ReadFormFileBytesAsync(file, cancellationToken);
            payloads.Add(new UploadXmlFilePayload(file.FileName, bytes));
        }

        var batchResult = await _batchXmlHandler.HandleAsync(
            new UploadInvoiceBatchCommand(payloads, IngestionSource.ManualUpload),
            cancellationToken);

        if (batchResult.IsFailure)
        {
            TempData["ErrorMessage"] = $"Błąd przetwarzania paczki XML: {batchResult.Error.Message}";
            return RedirectToAction(nameof(Index));
        }

        var batch = batchResult.Value;
        StoreTempData(XmlResultTempDataKey, batch);

        if (batch.FailedCount > 0 && batch.ImportedCount == 0)
        {
            TempData["ErrorMessage"] =
                $"Nie zaimportowano żadnej faktury (błędy: {batch.FailedCount}, pominięte duplikaty: {batch.SkippedDuplicateCount}).";
        }
        else if (batch.FailedCount > 0 || batch.SkippedDuplicateCount > 0)
        {
            TempData["WarningMessage"] =
                $"Zaimportowano {batch.ImportedCount} z {batch.TotalFiles} faktur XML (duplikaty: {batch.SkippedDuplicateCount}, błędy: {batch.FailedCount}).";
        }
        else
        {
            TempData["SuccessMessage"] = $"Pomyślnie zaimportowano wszystkie {batch.ImportedCount} faktury XML.";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(15 * 1024 * 1024)]
    public async Task<IActionResult> UploadCsv(
        IFormFile? file,
        string? saleDateColumn = null,
        string? receiptNumberColumn = null,
        string? productNameColumn = null,
        string? quantityColumn = null,
        string? grossSalesColumn = null,
        string? netSalesColumn = null,
        string? discountAmountColumn = null,
        string? grossWithoutDiscountColumn = null,
        string? posProfitColumn = null,
        string? theoreticalCostColumn = null,
        string? salesCategoryColumn = null,
        CancellationToken cancellationToken = default)
    {
        if (file is null || file.Length == 0)
        {
            TempData["ErrorMessage"] = "Wybierz niepusty plik CSV z raportem sprzedaży GoPOS.";
            return RedirectToAction(nameof(Index));
        }

        var hasOverrides =
            !string.IsNullOrWhiteSpace(saleDateColumn) ||
            !string.IsNullOrWhiteSpace(receiptNumberColumn) ||
            !string.IsNullOrWhiteSpace(productNameColumn) ||
            !string.IsNullOrWhiteSpace(quantityColumn) ||
            !string.IsNullOrWhiteSpace(grossSalesColumn) ||
            !string.IsNullOrWhiteSpace(netSalesColumn) ||
            !string.IsNullOrWhiteSpace(discountAmountColumn) ||
            !string.IsNullOrWhiteSpace(grossWithoutDiscountColumn) ||
            !string.IsNullOrWhiteSpace(posProfitColumn) ||
            !string.IsNullOrWhiteSpace(theoreticalCostColumn) ||
            !string.IsNullOrWhiteSpace(salesCategoryColumn);

        var mapping = hasOverrides
            ? new GoPosColumnMapping(
                saleDateColumn,
                receiptNumberColumn,
                productNameColumn,
                quantityColumn,
                grossSalesColumn,
                netSalesColumn,
                discountAmountColumn,
                grossWithoutDiscountColumn,
                posProfitColumn,
                theoreticalCostColumn,
                salesCategoryColumn)
            : null;

        var bytes = await ReadFormFileBytesAsync(file, cancellationToken);
        var result = await _csvImportHandler.HandleAsync(
            new ImportGoPosCsvCommand(file.FileName, bytes, mapping),
            cancellationToken);

        if (result.IsFailure)
        {
            TempData["ErrorMessage"] = $"Błąd importu raportu CSV GoPOS: {result.Error.Message}";
            return RedirectToAction(nameof(Index));
        }

        var imported = result.Value;
        StoreTempData(CsvResultTempDataKey, imported);

        if (imported.UnmappedProductCount > 0)
        {
            TempData["WarningMessage"] =
                $"Zaimportowano {imported.TotalRowsParsed} wierszy sprzedaży GoPOS (dodano: {imported.InsertedCount}, zaktualizowano: {imported.UpdatedCount}). Wykryto {imported.UnmappedProductCount} nieprzypisanych pozycji — przypisz je w zakładce Reguły.";
        }
        else
        {
            TempData["SuccessMessage"] =
                $"Zaimportowano raport GoPOS ({imported.TotalRowsParsed} wierszy: {imported.InsertedCount} nowych, {imported.UpdatedCount} zaktualizowanych).";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncKsef(CancellationToken cancellationToken = default)
    {
        var result = await _syncKsefHandler.HandleAsync(new SyncKsefInvoicesCommand(), cancellationToken);
        if (result.IsFailure)
        {
            TempData["ErrorMessage"] = $"Synchronizacja KSeF 2.0 nie powiodła się: {result.Error.Message}";
            return RedirectToAction(nameof(Index));
        }

        var sync = result.Value;
        StoreTempData(SyncResultTempDataKey, sync);

        if (sync.Status == SyncStatus.Failed)
        {
            TempData["ErrorMessage"] = $"Synchronizacja KSeF 2.0 zakończona błędem: {sync.ErrorMessage}";
        }
        else if (sync.Status == SyncStatus.PartiallyFailed)
        {
            TempData["WarningMessage"] =
                $"Synchronizacja KSeF częściowo udana: pobrano {sync.FetchedCount}, zaimportowano {sync.ImportedCount}, błędy {sync.FailedCount}.";
        }
        else
        {
            TempData["SuccessMessage"] =
                $"Synchronizacja KSeF 2.0 zakończona sukcesem: pobrano {sync.FetchedCount}, zaimportowano {sync.ImportedCount}, duplikaty {sync.SkippedDuplicateCount}.";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StartBackfill(
        string? preset = null,
        DateOnly? fromDate = null,
        DateOnly? toDate = null,
        CancellationToken cancellationToken = default)
    {
        var rangeResult = KsefSyncApiController.ResolveBackfillRangeUtc(
            new StartKsefBackfillRequest(preset, fromDate, toDate),
            _timeProvider);

        if (rangeResult.IsFailure)
        {
            TempData["ErrorMessage"] = rangeResult.Error.Message;
            return RedirectToAction(nameof(Index));
        }

        var result = await _startBackfillHandler.HandleAsync(
            new StartKsefBackfillCommand(rangeResult.Value.FromUtc, rangeResult.Value.ToUtc),
            cancellationToken);

        if (result.IsFailure)
        {
            TempData[result.Error.Type == ErrorType.Conflict ? "WarningMessage" : "ErrorMessage"] = result.Error.Message;
        }
        else
        {
            TempData["SuccessMessage"] = "Rozpoczęto pobieranie historii faktur z KSeF w tle.";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckNow(CancellationToken cancellationToken = default)
    {
        var result = await _startIncrementalHandler.HandleAsync(new StartKsefIncrementalSyncCommand(), cancellationToken);
        if (result.IsFailure)
        {
            TempData[result.Error.Type == ErrorType.Conflict ? "WarningMessage" : "ErrorMessage"] = result.Error.Message;
        }
        else
        {
            TempData["SuccessMessage"] = "Uruchomiono sprawdzanie nowych faktur w KSeF.";
        }

        return RedirectToAction(nameof(Index));
    }

    private static async Task<byte[]> ReadFormFileBytesAsync(IFormFile file, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, cancellationToken);
        return ms.ToArray();
    }

    private void StoreTempData<T>(string key, T value) =>
        TempData[key] = JsonSerializer.Serialize(value);

    private T? DeserializeTempData<T>(string key)
    {
        if (TempData.TryGetValue(key, out var raw) && raw is string json && !string.IsNullOrWhiteSpace(json))
        {
            return JsonSerializer.Deserialize<T>(json);
        }

        return default;
    }
}
