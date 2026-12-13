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
/// Manages KSeF 2.0 integration settings (NIP, environment, encrypted token/certificate),
/// live connection tests, and KSeF synchronization triggers.
/// </summary>
public sealed class SettingsController : Controller
{
    private readonly IQueryHandler<GetKsefConfigurationQuery, KsefConfigurationDto> _getConfigHandler;
    private readonly ICommandHandler<SaveKsefConfigurationCommand, KsefConfigurationDto> _saveConfigHandler;
    private readonly ICommandHandler<TestKsefConnectionCommand, KsefConnectionTestResultDto> _testConnectionHandler;
    private readonly IQueryHandler<GetKsefSyncStatusQuery, KsefSyncStatusDto> _syncStatusHandler;
    private readonly IQueryHandler<GetKsefSyncLogsQuery, IReadOnlyList<KsefSyncLogDto>> _syncLogsHandler;
    private readonly ICommandHandler<StartKsefBackfillCommand, KsefSyncStatusDto> _startBackfillHandler;
    private readonly ICommandHandler<StartKsefIncrementalSyncCommand, KsefSyncStatusDto> _startIncrementalHandler;
    private readonly ICommandHandler<CancelKsefSyncCommand, KsefSyncStatusDto> _cancelSyncHandler;
    private readonly TimeProvider _timeProvider;

    public SettingsController(
        IQueryHandler<GetKsefConfigurationQuery, KsefConfigurationDto> getConfigHandler,
        ICommandHandler<SaveKsefConfigurationCommand, KsefConfigurationDto> saveConfigHandler,
        ICommandHandler<TestKsefConnectionCommand, KsefConnectionTestResultDto> testConnectionHandler,
        IQueryHandler<GetKsefSyncStatusQuery, KsefSyncStatusDto> syncStatusHandler,
        IQueryHandler<GetKsefSyncLogsQuery, IReadOnlyList<KsefSyncLogDto>> syncLogsHandler,
        ICommandHandler<StartKsefBackfillCommand, KsefSyncStatusDto> startBackfillHandler,
        ICommandHandler<StartKsefIncrementalSyncCommand, KsefSyncStatusDto> startIncrementalHandler,
        ICommandHandler<CancelKsefSyncCommand, KsefSyncStatusDto> cancelSyncHandler,
        TimeProvider timeProvider)
    {
        _getConfigHandler = getConfigHandler;
        _saveConfigHandler = saveConfigHandler;
        _testConnectionHandler = testConnectionHandler;
        _syncStatusHandler = syncStatusHandler;
        _syncLogsHandler = syncLogsHandler;
        _startBackfillHandler = startBackfillHandler;
        _startIncrementalHandler = startIncrementalHandler;
        _cancelSyncHandler = cancelSyncHandler;
        _timeProvider = timeProvider;
    }

    [HttpGet("/Settings/Ksef")]
    public async Task<IActionResult> Ksef(CancellationToken cancellationToken = default)
    {
        var result = await _getConfigHandler.HandleAsync(new GetKsefConfigurationQuery(), cancellationToken);
        if (result.IsFailure)
        {
            TempData["ErrorMessage"] = $"Nie udało się odczytać konfiguracji KSeF: {result.Error.Message}";
            var fallbackModel = new KsefSettingsViewModel();
            await PopulateSyncPanelAsync(fallbackModel, cancellationToken);
            return View(fallbackModel);
        }

        var model = MapToViewModel(result.Value);
        await PopulateSyncPanelAsync(model, cancellationToken);
        return View(model);
    }

    [HttpPost("/Settings/Ksef")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> Ksef(KsefSettingsViewModel model, CancellationToken cancellationToken = default)
    {
        await PopulateStatusFromCurrentConfigAsync(model, cancellationToken);
        await PopulateSyncPanelAsync(model, cancellationToken);

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        byte[]? certificateBytes = null;
        string? certificateFileName = null;
        if (model.CertificateFile is { Length: > 0 })
        {
            using var ms = new MemoryStream();
            await model.CertificateFile.CopyToAsync(ms, cancellationToken);
            certificateBytes = ms.ToArray();
            certificateFileName = model.CertificateFile.FileName;
        }

        var command = new SaveKsefConfigurationCommand(
            model.CompanyNip,
            model.Environment,
            model.AuthMode,
            model.PlaintextToken,
            certificateBytes,
            certificateFileName,
            model.CertificatePassword,
            model.AutoSyncEnabled,
            model.SyncIntervalMinutes);

        var result = await _saveConfigHandler.HandleAsync(command, cancellationToken);
        if (result.IsFailure)
        {
            ModelState.AddModelError(string.Empty, result.Error.Message);
            return View(model);
        }

        TempData["SuccessMessage"] = "Konfiguracja KSeF 2.0 została bezpiecznie zapisana.";
        return RedirectToAction(nameof(Ksef));
    }

    [HttpPost("/Settings/Ksef/Test")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TestKsef(CancellationToken cancellationToken = default)
    {
        var result = await _testConnectionHandler.HandleAsync(new TestKsefConnectionCommand(), cancellationToken);
        if (result.IsFailure)
        {
            TempData["ErrorMessage"] = $"Nie można przetestować połączenia KSeF: {result.Error.Message}";
            return RedirectToAction(nameof(Ksef));
        }

        var testResult = result.Value;
        if (testResult.Succeeded)
        {
            TempData["SuccessMessage"] = string.IsNullOrWhiteSpace(testResult.Message)
                ? "Połączenie z bramką KSeF 2.0 działa prawidłowo."
                : $"Test połączenia KSeF zakończony sukcesem: {testResult.Message}";
        }
        else
        {
            TempData["ErrorMessage"] = string.IsNullOrWhiteSpace(testResult.Message)
                ? "Test połączenia z KSeF 2.0 nie powiódł się."
                : $"Test połączenia KSeF nie powiódł się: {testResult.Message}";
        }

        return RedirectToAction(nameof(Ksef));
    }

    [HttpPost("/Settings/Ksef/StartBackfill")]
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
            return RedirectToAction(nameof(Ksef));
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

        return RedirectToAction(nameof(Ksef));
    }

    [HttpPost("/Settings/Ksef/CheckNow")]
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

        return RedirectToAction(nameof(Ksef));
    }

    [HttpPost("/Settings/Ksef/CancelSync")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelSync(CancellationToken cancellationToken = default)
    {
        var result = await _cancelSyncHandler.HandleAsync(new CancelKsefSyncCommand(), cancellationToken);
        if (result.IsFailure)
        {
            TempData["ErrorMessage"] = result.Error.Message;
        }
        else
        {
            TempData["WarningMessage"] = "Anulowano bieżącą synchronizację KSeF i odblokowano panel.";
        }

        return RedirectToAction(nameof(Ksef));
    }

    private async Task PopulateStatusFromCurrentConfigAsync(
        KsefSettingsViewModel model,
        CancellationToken cancellationToken)
    {
        var current = await _getConfigHandler.HandleAsync(new GetKsefConfigurationQuery(), cancellationToken);
        if (current.IsSuccess)
        {
            model.HasToken = current.Value.HasToken;
            model.MaskedToken = current.Value.MaskedToken;
            model.HasCertificate = current.Value.HasCertificate;
            model.ConnectionStatus = current.Value.ConnectionStatus;
            model.LastConnectionTestAtUtc = current.Value.LastConnectionTestAtUtc;
            model.LastErrorMessage = current.Value.LastErrorMessage;
            model.LastSyncedKsefTimestampUtc = current.Value.LastSyncedKsefTimestampUtc;
        }
    }

    private async Task PopulateSyncPanelAsync(
        KsefSettingsViewModel model,
        CancellationToken cancellationToken)
    {
        var statusResult = await _syncStatusHandler.HandleAsync(new GetKsefSyncStatusQuery(), cancellationToken);
        var logsResult = await _syncLogsHandler.HandleAsync(new GetKsefSyncLogsQuery(20), cancellationToken);

        model.SyncPanel = new KsefSyncPanelViewModel
        {
            KsefStatus = model.ConnectionStatus,
            HasCredentials = model.HasToken || model.HasCertificate,
            ReturnController = "Settings",
            SyncStatus = statusResult.IsSuccess ? statusResult.Value : null,
            SyncLogs = logsResult.IsSuccess ? logsResult.Value : []
        };
    }

    private static KsefSettingsViewModel MapToViewModel(KsefConfigurationDto dto) => new()
    {
        CompanyNip = dto.CompanyNip,
        Environment = dto.Environment,
        AuthMode = dto.AuthMode,
        HasToken = dto.HasToken,
        MaskedToken = dto.MaskedToken,
        HasCertificate = dto.HasCertificate,
        AutoSyncEnabled = dto.AutoSyncEnabled,
        SyncIntervalMinutes = dto.SyncIntervalMinutes,
        ConnectionStatus = dto.ConnectionStatus,
        LastConnectionTestAtUtc = dto.LastConnectionTestAtUtc,
        LastErrorMessage = dto.LastErrorMessage,
        LastSyncedKsefTimestampUtc = dto.LastSyncedKsefTimestampUtc
    };
}
