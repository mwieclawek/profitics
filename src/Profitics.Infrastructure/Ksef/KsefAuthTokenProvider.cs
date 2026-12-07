using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Manages KSeF API 2.0 challenge-response authentication (XAdES or token) and in-memory JWT token caching/refresh.
/// </summary>
public sealed class KsefAuthTokenProvider : IDisposable
{
    public const string HttpClientName = "KsefAuth";
    private static readonly TimeSpan RefreshLeeway = TimeSpan.FromSeconds(60);

    private readonly HttpClient _httpClient;
    private readonly KsefXadesSigner _signer;
    private readonly KsefOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<KsefAuthTokenProvider> _logger;
    private readonly X509Certificate2? _certificateOverride;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly IBlobStorageService? _blobStorageService;
    private readonly ISecretProtector? _secretProtector;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

    private string? _accessToken;
    private DateTime _accessTokenExpiresAtUtc;
    private string? _refreshToken;
    private DateTime _refreshTokenExpiresAtUtc;
    private string? _cachedConfigFingerprint;

    [ActivatorUtilitiesConstructor]
    public KsefAuthTokenProvider(
        IHttpClientFactory httpClientFactory,
        KsefXadesSigner signer,
        IOptions<KsefOptions> options,
        TimeProvider timeProvider,
        ILogger<KsefAuthTokenProvider> logger,
        IServiceScopeFactory? scopeFactory = null,
        IBlobStorageService? blobStorageService = null,
        ISecretProtector? secretProtector = null)
        : this(httpClientFactory.CreateClient(HttpClientName), signer, options, timeProvider, logger, null)
    {
        _scopeFactory = scopeFactory;
        _blobStorageService = blobStorageService;
        _secretProtector = secretProtector;
    }

    public KsefAuthTokenProvider(
        HttpClient httpClient,
        KsefXadesSigner signer,
        IOptions<KsefOptions> options,
        TimeProvider timeProvider,
        ILogger<KsefAuthTokenProvider> logger,
        X509Certificate2? certificateOverride = null)
    {
        _httpClient = httpClient;
        _signer = signer;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _certificateOverride = certificateOverride;
    }

    /// <summary>
    /// Returns a valid KSeF API 2.0 JWT access token, refreshing or re-authenticating as needed.
    /// </summary>
    public async Task<Result<string>> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        var dbConfig = await TryLoadActiveDbConfigAsync(cancellationToken);
        var configFingerprint = BuildConfigFingerprint(dbConfig);

        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (!string.Equals(configFingerprint, _cachedConfigFingerprint, StringComparison.Ordinal))
            {
                ClearCachedTokens();
                _cachedConfigFingerprint = configFingerprint;
            }

            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            if (!string.IsNullOrWhiteSpace(_accessToken)
                && utcNow < _accessTokenExpiresAtUtc - RefreshLeeway)
            {
                return Result.Success(_accessToken);
            }

            var baseUri = ResolveBaseUri(dbConfig);

            if (!string.IsNullOrWhiteSpace(_refreshToken)
                && utcNow < _refreshTokenExpiresAtUtc - RefreshLeeway)
            {
                var refreshResult = await TryRefreshTokenAsync(baseUri, _refreshToken, utcNow, cancellationToken);
                if (refreshResult.IsSuccess)
                {
                    return refreshResult;
                }

                _logger.LogWarning("KSeF refresh token rejected ({Error}); falling back to full challenge auth.", refreshResult.Error.Message);
            }

            ClearCachedTokens();
            return await AuthenticateWithChallengeAsync(dbConfig, baseUri, utcNow, cancellationToken);
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task<KsefConfiguration?> TryLoadActiveDbConfigAsync(CancellationToken cancellationToken)
    {
        if (_scopeFactory is null || _certificateOverride is not null)
        {
            return null;
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var configRepository = scope.ServiceProvider.GetService<IKsefConfigurationRepository>();
        if (configRepository is null)
        {
            return null;
        }

        var config = await configRepository.GetAsync(cancellationToken);
        return config is not null && (config.ConnectionStatus != KsefConnectionStatus.NotConfigured || config.HasStoredCredentials())
            ? config
            : null;
    }

    private Uri ResolveBaseUri(KsefConfiguration? dbConfig)
    {
        if (dbConfig is not null)
        {
            return KsefAuthProtocolHelper.NormalizeBaseUri(dbConfig.GetBaseUrl());
        }

        if (_httpClient.BaseAddress is not null)
        {
            return _httpClient.BaseAddress;
        }

        return KsefAuthProtocolHelper.NormalizeBaseUri(_options.BaseUrl);
    }

    private static string? BuildConfigFingerprint(KsefConfiguration? config) =>
        config is null
            ? null
            : $"{config.Environment}|{config.CompanyNip.Value}|{config.AuthMode}|{config.UpdatedAtUtc:O}";

    private async Task<Result<string>> TryRefreshTokenAsync(
        Uri baseUri,
        string refreshToken,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        try
        {
            var refreshUri = new Uri(baseUri, "auth/token/refresh");
            using var request = new HttpRequestMessage(HttpMethod.Post, refreshUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", refreshToken);

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return DomainErrors.KsefApi.SyncFailed($"Token refresh failed with HTTP {(int)response.StatusCode}.");
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            return ApplyTokenResponse(json, utcNow, fallbackRefreshToken: refreshToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DomainErrors.KsefApi.SyncFailed($"Token refresh error: {ex.Message}");
        }
    }

    private async Task<Result<string>> AuthenticateWithChallengeAsync(
        KsefConfiguration? dbConfig,
        Uri baseUri,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        if (dbConfig is not null)
        {
            return await AuthenticateWithDbConfigAsync(dbConfig, baseUri, utcNow, cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(_options.ContextNip))
        {
            return DomainErrors.KsefApi.SyncFailed("Ksef:ContextNip must be configured for HTTP authentication.");
        }

        X509Certificate2? loadedCertificate = null;
        var certificate = _certificateOverride;
        if (certificate is null)
        {
            var certResult = _signer.LoadCertificate(_options);
            if (certResult.IsFailure)
            {
                return certResult.Error;
            }

            loadedCertificate = certResult.Value;
            certificate = loadedCertificate;
        }

        try
        {
            var challengeResult = await KsefAuthProtocolHelper.RequestChallengeAsync(
                _httpClient,
                baseUri,
                _options.ContextNip,
                utcNow,
                cancellationToken);
            if (challengeResult.IsFailure)
            {
                return challengeResult.Error;
            }

            var xadesResult = await KsefAuthProtocolHelper.SubmitXadesSignatureAsync(
                _httpClient,
                baseUri,
                _signer,
                challengeResult.Value.Challenge,
                _options.ContextNip,
                certificate,
                cancellationToken);
            if (xadesResult.IsFailure)
            {
                return xadesResult.Error;
            }

            var redeemResult = await KsefAuthProtocolHelper.RedeemIfNeededAsync(
                _httpClient,
                baseUri,
                xadesResult.Value,
                utcNow,
                cancellationToken);
            if (redeemResult.IsFailure)
            {
                return redeemResult.Error;
            }

            return ApplyTokenResponse(redeemResult.Value, utcNow, fallbackRefreshToken: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DomainErrors.KsefApi.SyncFailed($"KSeF challenge authentication failed: {ex.Message}");
        }
        finally
        {
            loadedCertificate?.Dispose();
        }
    }

    private async Task<Result<string>> AuthenticateWithDbConfigAsync(
        KsefConfiguration dbConfig,
        Uri baseUri,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        if (_secretProtector is null)
        {
            return DomainErrors.KsefApi.SyncFailed("Secret protector is not configured for KSeF authentication.");
        }

        try
        {
            var challengeResult = await KsefAuthProtocolHelper.RequestChallengeAsync(
                _httpClient,
                baseUri,
                dbConfig.CompanyNip.Value,
                utcNow,
                cancellationToken);
            if (challengeResult.IsFailure)
            {
                return challengeResult.Error;
            }

            string authJson;
            if (dbConfig.AuthMode == KsefAuthMode.XadesCertificate)
            {
                if (_blobStorageService is null)
                {
                    return DomainErrors.KsefApi.SyncFailed("Blob storage service is not configured for KSeF certificate loading.");
                }

                var certResult = await KsefAuthProtocolHelper.LoadCertificateFromBlobAsync(
                    dbConfig,
                    _blobStorageService,
                    _secretProtector,
                    cancellationToken);
                if (certResult.IsFailure)
                {
                    return certResult.Error;
                }

                using var cert = certResult.Value;
                var xadesResult = await KsefAuthProtocolHelper.SubmitXadesSignatureAsync(
                    _httpClient,
                    baseUri,
                    _signer,
                    challengeResult.Value.Challenge,
                    dbConfig.CompanyNip.Value,
                    cert,
                    cancellationToken);
                if (xadesResult.IsFailure)
                {
                    return xadesResult.Error;
                }

                authJson = xadesResult.Value;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(dbConfig.EncryptedToken))
                {
                    return DomainErrors.KsefConfig.MissingToken;
                }

                string plaintextToken;
                try
                {
                    plaintextToken = _secretProtector.Unprotect(dbConfig.EncryptedToken);
                }
                catch (CryptographicException)
                {
                    return DomainErrors.KsefApi.SyncFailed("Unable to decrypt stored KSeF authorization token.");
                }

                var tokenAuthResult = await KsefAuthProtocolHelper.SubmitKsefTokenAuthAsync(
                    _httpClient,
                    baseUri,
                    challengeResult.Value.Challenge,
                    challengeResult.Value.TimestampMs,
                    dbConfig.CompanyNip.Value,
                    plaintextToken,
                    allowChallengeOnlyWhenTokenEndpointMissing: false,
                    cancellationToken);

                if (tokenAuthResult.IsFailure)
                {
                    return tokenAuthResult.Error;
                }

                authJson = tokenAuthResult.Value;
            }

            var redeemResult = await KsefAuthProtocolHelper.RedeemIfNeededAsync(
                _httpClient,
                baseUri,
                authJson,
                utcNow,
                cancellationToken);
            if (redeemResult.IsFailure)
            {
                return redeemResult.Error;
            }

            return ApplyTokenResponse(redeemResult.Value, utcNow, fallbackRefreshToken: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DomainErrors.KsefApi.SyncFailed($"KSeF authentication failed: {ex.Message}");
        }
    }

    private Result<string> ApplyTokenResponse(string json, DateTime utcNow, string? fallbackRefreshToken)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return DomainErrors.KsefApi.SyncFailed("Empty token response received from KSeF.");
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (!KsefAuthProtocolHelper.TryExtractTokenPair(root, "accessToken", utcNow, TimeSpan.FromMinutes(15), out var accessToken, out var accessExpiry)
            || string.IsNullOrWhiteSpace(accessToken))
        {
            return DomainErrors.KsefApi.SyncFailed("KSeF authentication response did not include an accessToken.");
        }

        if (!KsefAuthProtocolHelper.TryExtractTokenPair(root, "refreshToken", utcNow, TimeSpan.FromDays(7), out var refreshToken, out var refreshExpiry)
            || string.IsNullOrWhiteSpace(refreshToken))
        {
            refreshToken = fallbackRefreshToken;
            refreshExpiry = _refreshTokenExpiresAtUtc != default
                ? _refreshTokenExpiresAtUtc
                : utcNow.AddDays(7);
        }

        _accessToken = accessToken;
        _accessTokenExpiresAtUtc = accessExpiry;
        _refreshToken = refreshToken;
        _refreshTokenExpiresAtUtc = refreshExpiry;

        return Result.Success(_accessToken);
    }

    private void ClearCachedTokens()
    {
        _accessToken = null;
        _accessTokenExpiresAtUtc = default;
        _refreshToken = null;
        _refreshTokenExpiresAtUtc = default;
    }

    public void Dispose() => _tokenLock.Dispose();
}
