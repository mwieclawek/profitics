using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Application.KsefSettings;

/// <summary>
/// Validates and saves the singleton KSeF configuration, encrypting tokens/passwords at rest
/// and uploading PKCS#12 certificates to Blob Storage without logging plaintext secrets.
/// </summary>
public sealed class SaveKsefConfigurationCommandHandler
    : ICommandHandler<SaveKsefConfigurationCommand, KsefConfigurationDto>
{
    private readonly IKsefConfigurationRepository _configRepository;
    private readonly ISecretProtector _secretProtector;
    private readonly IBlobStorageService _blobStorageService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SaveKsefConfigurationCommandHandler> _logger;
    private readonly IKsefScheduleUpdater? _scheduleUpdater;

    public SaveKsefConfigurationCommandHandler(
        IKsefConfigurationRepository configRepository,
        ISecretProtector secretProtector,
        IBlobStorageService blobStorageService,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<SaveKsefConfigurationCommandHandler>? logger = null,
        IKsefScheduleUpdater? scheduleUpdater = null)
    {
        _configRepository = configRepository ?? throw new ArgumentNullException(nameof(configRepository));
        _secretProtector = secretProtector ?? throw new ArgumentNullException(nameof(secretProtector));
        _blobStorageService = blobStorageService ?? throw new ArgumentNullException(nameof(blobStorageService));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? NullLogger<SaveKsefConfigurationCommandHandler>.Instance;
        _scheduleUpdater = scheduleUpdater;
    }

    public async Task<Result<KsefConfigurationDto>> HandleAsync(
        SaveKsefConfigurationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!Enum.IsDefined(command.Environment))
        {
            return new Error("KsefConfig.InvalidEnvironment", "Wybrano nieprawidłowe środowisko KSeF.", ErrorType.Validation);
        }

        if (!Enum.IsDefined(command.AuthMode))
        {
            return new Error("KsefConfig.InvalidAuthMode", "Wybrano nieprawidłowy tryb uwierzytelniania KSeF.", ErrorType.Validation);
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var existing = await _configRepository.GetAsync(cancellationToken);

        var encryptedToken = existing?.EncryptedToken;
        var tokenLast4 = existing?.TokenLast4;
        if (!string.IsNullOrWhiteSpace(command.PlaintextToken))
        {
            var trimmedToken = command.PlaintextToken.Trim();
            encryptedToken = _secretProtector.Protect(trimmedToken);
            tokenLast4 = trimmedToken.Length >= 4 ? trimmedToken[^4..] : trimmedToken;
        }

        var certificateBlobPath = existing?.CertificateBlobPath;
        var encryptedCertificatePassword = existing?.EncryptedCertificatePassword;

        if (command.CertificateBytes is { Length: > 0 })
        {
            var blobName = $"ksef-cert-{utcNow:yyyyMMddHHmmss}.p12";
            var uploadResult = await _blobStorageService.UploadAsync(
                BlobContainers.KsefCertificates,
                blobName,
                command.CertificateBytes,
                "application/x-pkcs12",
                cancellationToken);

            if (uploadResult.IsFailure)
            {
                return uploadResult.Error;
            }

            certificateBlobPath = uploadResult.Value;
        }

        if (!string.IsNullOrWhiteSpace(command.CertificatePassword))
        {
            encryptedCertificatePassword = _secretProtector.Protect(command.CertificatePassword);
        }

        if (command.AuthMode == KsefAuthMode.Token && string.IsNullOrWhiteSpace(encryptedToken))
        {
            return DomainErrors.KsefConfig.MissingToken;
        }

        if (command.AuthMode == KsefAuthMode.XadesCertificate && string.IsNullOrWhiteSpace(certificateBlobPath))
        {
            return DomainErrors.KsefConfig.MissingCertificate;
        }

        KsefConfiguration configuration;
        if (existing is null)
        {
            var createResult = KsefConfiguration.Create(
                command.CompanyNip,
                command.Environment,
                command.AuthMode,
                encryptedToken,
                tokenLast4,
                certificateBlobPath,
                encryptedCertificatePassword,
                command.AutoSyncEnabled,
                command.SyncIntervalMinutes,
                utcNow);

            if (createResult.IsFailure)
            {
                return createResult.Error;
            }

            configuration = createResult.Value;
        }
        else
        {
            var updateResult = existing.Update(
                command.CompanyNip,
                command.Environment,
                command.AuthMode,
                encryptedToken,
                tokenLast4,
                certificateBlobPath,
                encryptedCertificatePassword,
                command.AutoSyncEnabled,
                command.SyncIntervalMinutes,
                utcNow);

            if (updateResult.IsFailure)
            {
                return updateResult.Error;
            }

            configuration = existing;
        }

        await _configRepository.UpsertAsync(configuration, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _scheduleUpdater?.SyncSchedule(configuration.AutoSyncEnabled, configuration.SyncIntervalMinutes);

        _logger.LogInformation(
            "Saved KSeF configuration for NIP {Nip}, environment {Environment}, auth mode {AuthMode}, auto-sync {AutoSyncEnabled}.",
            configuration.CompanyNip.Value,
            configuration.Environment,
            configuration.AuthMode,
            configuration.AutoSyncEnabled);

        return KsefConfigurationMapper.ToDto(configuration, _secretProtector);
    }
}
