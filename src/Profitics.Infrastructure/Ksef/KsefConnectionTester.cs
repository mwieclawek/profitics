using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Performs a live KSeF API 2.0 challenge/authentication verification against the configured environment.
/// </summary>
public sealed class KsefConnectionTester : IKsefConnectionTester
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly KsefXadesSigner _signer;
    private readonly IBlobStorageService _blobStorageService;
    private readonly ISecretProtector _secretProtector;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<KsefConnectionTester> _logger;

    public KsefConnectionTester(
        IHttpClientFactory httpClientFactory,
        KsefXadesSigner signer,
        IBlobStorageService blobStorageService,
        ISecretProtector secretProtector,
        TimeProvider timeProvider,
        ILogger<KsefConnectionTester> logger)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _signer = signer ?? throw new ArgumentNullException(nameof(signer));
        _blobStorageService = blobStorageService ?? throw new ArgumentNullException(nameof(blobStorageService));
        _secretProtector = secretProtector ?? throw new ArgumentNullException(nameof(secretProtector));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<Result<string>> TestConnectionAsync(
        KsefConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration.AuthMode == KsefAuthMode.Token && string.IsNullOrWhiteSpace(configuration.EncryptedToken))
        {
            return DomainErrors.KsefConfig.MissingToken;
        }

        if (configuration.AuthMode == KsefAuthMode.XadesCertificate && string.IsNullOrWhiteSpace(configuration.CertificateBlobPath))
        {
            return DomainErrors.KsefConfig.MissingCertificate;
        }

        try
        {
            var baseUri = KsefAuthProtocolHelper.NormalizeBaseUri(configuration.GetBaseUrl());
            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            var httpClient = _httpClientFactory.CreateClient(KsefAuthTokenProvider.HttpClientName);

            var challengeResult = await KsefAuthProtocolHelper.RequestChallengeAsync(
                httpClient,
                baseUri,
                configuration.CompanyNip.Value,
                utcNow,
                cancellationToken);

            if (challengeResult.IsFailure)
            {
                return challengeResult.Error;
            }

            if (configuration.AuthMode == KsefAuthMode.XadesCertificate)
            {
                var certResult = await KsefAuthProtocolHelper.LoadCertificateFromBlobAsync(
                    configuration,
                    _blobStorageService,
                    _secretProtector,
                    cancellationToken);

                if (certResult.IsFailure)
                {
                    return certResult.Error;
                }

                using var certificate = certResult.Value;
                var authResult = await KsefAuthProtocolHelper.SubmitXadesSignatureAsync(
                    httpClient,
                    baseUri,
                    _signer,
                    challengeResult.Value.Challenge,
                    configuration.CompanyNip.Value,
                    certificate,
                    cancellationToken);

                if (authResult.IsFailure)
                {
                    return authResult.Error;
                }

                _logger.LogInformation(
                    "KSeF connection test succeeded for NIP {Nip} ({Environment}, XAdES).",
                    configuration.CompanyNip.Value,
                    configuration.Environment);

                return Result.Success($"Połączenie z KSeF ({configuration.Environment}, XAdES) zweryfikowane pomyślnie.");
            }

            string plaintextToken;
            try
            {
                plaintextToken = _secretProtector.Unprotect(configuration.EncryptedToken!);
            }
            catch (CryptographicException)
            {
                return DomainErrors.KsefApi.SyncFailed("Nie można odszyfrować zapisanego tokenu KSeF.");
            }

            if (string.IsNullOrWhiteSpace(plaintextToken))
            {
                return DomainErrors.KsefConfig.MissingToken;
            }

            var tokenAuthResult = await KsefAuthProtocolHelper.SubmitKsefTokenAuthAsync(
                httpClient,
                baseUri,
                challengeResult.Value.Challenge,
                challengeResult.Value.TimestampMs,
                configuration.CompanyNip.Value,
                plaintextToken,
                allowChallengeOnlyWhenTokenEndpointMissing: true,
                cancellationToken);

            if (tokenAuthResult.IsFailure)
            {
                return tokenAuthResult.Error;
            }

            _logger.LogInformation(
                "KSeF connection test succeeded for NIP {Nip} ({Environment}, Token).",
                configuration.CompanyNip.Value,
                configuration.Environment);

            return Result.Success($"Połączenie z KSeF ({configuration.Environment}, Token) zweryfikowane pomyślnie.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "KSeF connection test failed for NIP {Nip} ({Environment}): {ErrorMessage}.",
                configuration.CompanyNip.Value,
                configuration.Environment,
                ex.Message);

            return DomainErrors.KsefApi.SyncFailed($"Błąd połączenia z KSeF: {ex.Message}");
        }
    }
}
