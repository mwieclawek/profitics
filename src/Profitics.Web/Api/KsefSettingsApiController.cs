using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Enums;

namespace Profitics.Web.Api;

[ApiController]
[Route("api/settings/ksef")]
[Produces("application/json")]
public sealed class KsefSettingsApiController : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(KsefConfigurationDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetConfiguration(
        [FromServices] IQueryHandler<GetKsefConfigurationQuery, KsefConfigurationDto> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new GetKsefConfigurationQuery(), cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpPut]
    [RequestSizeLimit(10 * 1024 * 1024)]
    [ProducesResponseType(typeof(KsefConfigurationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SaveConfiguration(
        [FromServices] ICommandHandler<SaveKsefConfigurationCommand, KsefConfigurationDto> handler,
        CancellationToken cancellationToken = default)
    {
        SaveKsefConfigurationCommand? command;

        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync(cancellationToken);
            if (!TryParseEnum(form["environment"], KsefEnvironment.Test, out var environment) ||
                !TryParseEnum(form["authMode"], KsefAuthMode.Token, out var authMode))
            {
                return CreateValidationProblem("Nieprawidłowa wartość środowiska lub trybu uwierzytelniania KSeF.");
            }

            var autoSync = bool.TryParse(form["autoSyncEnabled"], out var parsedAutoSync) && parsedAutoSync;
            var syncInterval = int.TryParse(form["syncIntervalMinutes"], out var parsedInterval) ? parsedInterval : 15;

            byte[]? certBytes = null;
            string? certFileName = null;
            var certFile = form.Files.GetFile("certificateFile") ?? form.Files.FirstOrDefault();
            if (certFile is { Length: > 0 })
            {
                using var ms = new MemoryStream();
                await certFile.CopyToAsync(ms, cancellationToken);
                certBytes = ms.ToArray();
                certFileName = certFile.FileName;
            }

            command = new SaveKsefConfigurationCommand(
                form["companyNip"].ToString(),
                environment,
                authMode,
                NullIfWhiteSpace(form["plaintextToken"]),
                certBytes,
                certFileName,
                NullIfWhiteSpace(form["certificatePassword"]),
                autoSync,
                syncInterval);
        }
        else
        {
            SaveKsefSettingsJsonRequest? body;
            try
            {
                body = await Request.ReadFromJsonAsync<SaveKsefSettingsJsonRequest>(cancellationToken);
            }
            catch (JsonException)
            {
                return CreateValidationProblem("Nieprawidłowy format JSON żądania konfiguracji KSeF.");
            }

            if (body is null)
            {
                return CreateValidationProblem("Treść żądania konfiguracji KSeF nie może być pusta.");
            }

            command = new SaveKsefConfigurationCommand(
                body.CompanyNip,
                body.Environment,
                body.AuthMode,
                body.PlaintextToken,
                CertificateBytes: null,
                CertificateFileName: null,
                CertificatePassword: body.CertificatePassword,
                body.AutoSyncEnabled,
                body.SyncIntervalMinutes);
        }

        var result = await handler.HandleAsync(command, cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpPost("test")]
    [ProducesResponseType(typeof(KsefConnectionTestResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> TestConnection(
        [FromServices] ICommandHandler<TestKsefConnectionCommand, KsefConnectionTestResultDto> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new TestKsefConnectionCommand(), cancellationToken);
        return result.ToActionResult(this);
    }

    private IActionResult CreateValidationProblem(string detail)
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "Validation Error",
            Detail = detail,
            Type = "https://profitics.local/errors/KsefConfig.InvalidRequest",
            Instance = HttpContext.Request.Path.Value
        };

        return BadRequest(problem);
    }

    private static bool TryParseEnum<TEnum>(string? raw, TEnum defaultValue, out TEnum parsed)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            parsed = defaultValue;
            return true;
        }

        if (Enum.TryParse<TEnum>(raw, ignoreCase: true, out parsed) && Enum.IsDefined(parsed))
        {
            return true;
        }

        return false;
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed record SaveKsefSettingsJsonRequest(
    string CompanyNip,
    KsefEnvironment Environment = KsefEnvironment.Test,
    KsefAuthMode AuthMode = KsefAuthMode.Token,
    string? PlaintextToken = null,
    string? CertificatePassword = null,
    bool AutoSyncEnabled = false,
    int SyncIntervalMinutes = 15);
