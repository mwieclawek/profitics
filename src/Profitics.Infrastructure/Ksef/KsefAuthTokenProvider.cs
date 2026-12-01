using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Profitics.Application.Common.Errors;
using Profitics.Domain.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Manages KSeF API 2.0 challenge-response XAdES authentication and in-memory JWT token caching/refresh.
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
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

    private string? _accessToken;
    private DateTime _accessTokenExpiresAtUtc;
    private string? _refreshToken;
    private DateTime _refreshTokenExpiresAtUtc;

    [ActivatorUtilitiesConstructor]
    public KsefAuthTokenProvider(
        IHttpClientFactory httpClientFactory,
        KsefXadesSigner signer,
        IOptions<KsefOptions> options,
        TimeProvider timeProvider,
        ILogger<KsefAuthTokenProvider> logger)
        : this(httpClientFactory.CreateClient(HttpClientName), signer, options, timeProvider, logger, null)
    {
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
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        if (!string.IsNullOrWhiteSpace(_accessToken)
            && utcNow < _accessTokenExpiresAtUtc - RefreshLeeway)
        {
            return Result.Success(_accessToken);
        }

        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            if (!string.IsNullOrWhiteSpace(_accessToken)
                && utcNow < _accessTokenExpiresAtUtc - RefreshLeeway)
            {
                return Result.Success(_accessToken);
            }

            if (!string.IsNullOrWhiteSpace(_refreshToken)
                && utcNow < _refreshTokenExpiresAtUtc - RefreshLeeway)
            {
                var refreshResult = await TryRefreshTokenAsync(_refreshToken, utcNow, cancellationToken);
                if (refreshResult.IsSuccess)
                {
                    return refreshResult;
                }

                _logger.LogWarning("KSeF refresh token rejected ({Error}); falling back to full challenge auth.", refreshResult.Error.Message);
            }

            ClearCachedTokens();
            return await AuthenticateWithChallengeAsync(utcNow, cancellationToken);
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task<Result<string>> TryRefreshTokenAsync(
        string refreshToken,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "auth/token/refresh");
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
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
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
            // Step 1: Request challenge from POST /auth/challenge
            var challengePayload = new
            {
                contextIdentifier = new
                {
                    type = "Nip",
                    value = _options.ContextNip.Trim()
                }
            };

            using var challengeResponse = await _httpClient.PostAsJsonAsync("auth/challenge", challengePayload, cancellationToken);
            if (!challengeResponse.IsSuccessStatusCode)
            {
                return DomainErrors.KsefApi.SyncFailed(
                    $"KSeF /auth/challenge failed with HTTP {(int)challengeResponse.StatusCode} ({challengeResponse.ReasonPhrase}).");
            }

            var challengeJson = await challengeResponse.Content.ReadAsStringAsync(cancellationToken);
            var challenge = ExtractJsonStringProperty(challengeJson, "challenge");
            if (string.IsNullOrWhiteSpace(challenge))
            {
                return DomainErrors.KsefApi.SyncFailed("KSeF /auth/challenge response did not contain a 'challenge' value.");
            }

            // Step 2: Build and sign AuthTokenRequest XML with XAdES RSA-SHA256
            var unsignedXml = _signer.BuildAuthTokenRequestXml(challenge, _options.ContextNip);
            var signedResult = _signer.SignXml(unsignedXml, certificate);
            if (signedResult.IsFailure)
            {
                return signedResult.Error;
            }

            // Step 3: Submit signed XML to POST /auth/xades-signature
            using var signatureContent = new StringContent(signedResult.Value, Encoding.UTF8, "application/xml");
            using var authResponse = await _httpClient.PostAsync("auth/xades-signature", signatureContent, cancellationToken);
            if (!authResponse.IsSuccessStatusCode)
            {
                return DomainErrors.KsefApi.SyncFailed(
                    $"KSeF /auth/xades-signature failed with HTTP {(int)authResponse.StatusCode} ({authResponse.ReasonPhrase}).");
            }

            var authJson = await authResponse.Content.ReadAsStringAsync(cancellationToken);

            // Step 4: Redeem if KSeF returns an intermediate authenticationToken instead of direct accessToken
            using var doc = JsonDocument.Parse(authJson);
            if (!TryFindPropertyIgnoreCase(doc.RootElement, "accessToken", out _)
                && TryExtractTokenPair(doc.RootElement, "authenticationToken", utcNow, TimeSpan.FromMinutes(5), out var authToken, out _))
            {
                using var redeemRequest = new HttpRequestMessage(HttpMethod.Post, "auth/token/redeem");
                redeemRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authToken);

                using var redeemResponse = await _httpClient.SendAsync(redeemRequest, cancellationToken);
                if (!redeemResponse.IsSuccessStatusCode)
                {
                    return DomainErrors.KsefApi.SyncFailed(
                        $"KSeF /auth/token/redeem failed with HTTP {(int)redeemResponse.StatusCode}.");
                }

                authJson = await redeemResponse.Content.ReadAsStringAsync(cancellationToken);
            }

            return ApplyTokenResponse(authJson, utcNow, fallbackRefreshToken: null);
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

    private Result<string> ApplyTokenResponse(string json, DateTime utcNow, string? fallbackRefreshToken)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return DomainErrors.KsefApi.SyncFailed("Empty token response received from KSeF.");
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (!TryExtractTokenPair(root, "accessToken", utcNow, TimeSpan.FromMinutes(15), out var accessToken, out var accessExpiry)
            || string.IsNullOrWhiteSpace(accessToken))
        {
            return DomainErrors.KsefApi.SyncFailed("KSeF authentication response did not include an accessToken.");
        }

        if (!TryExtractTokenPair(root, "refreshToken", utcNow, TimeSpan.FromDays(7), out var refreshToken, out var refreshExpiry)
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

    private static bool TryExtractTokenPair(
        JsonElement root,
        string propertyName,
        DateTime utcNow,
        TimeSpan defaultLifetime,
        out string? token,
        out DateTime expiresAtUtc)
    {
        token = null;
        expiresAtUtc = utcNow.Add(defaultLifetime);

        if (!TryFindPropertyIgnoreCase(root, propertyName, out var element))
        {
            return false;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            token = element.GetString();
            if (!string.IsNullOrWhiteSpace(token))
            {
                if (TryFindPropertyIgnoreCase(root, $"{propertyName}ValidUntil", out var validUntilEl)
                    && validUntilEl.TryGetDateTime(out var validUntil))
                {
                    expiresAtUtc = DateTime.SpecifyKind(validUntil.ToUniversalTime(), DateTimeKind.Utc);
                }
                else if (TryFindPropertyIgnoreCase(root, "expiresIn", out var expiresInEl)
                    && expiresInEl.TryGetInt32(out var expiresInSeconds)
                    && expiresInSeconds > 0)
                {
                    expiresAtUtc = utcNow.AddSeconds(expiresInSeconds);
                }
                else if (TryExtractJwtExpiryUtc(token, out var jwtExpiry))
                {
                    expiresAtUtc = jwtExpiry;
                }
            }

            return !string.IsNullOrWhiteSpace(token);
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            if (TryFindPropertyIgnoreCase(element, "token", out var tokenEl))
            {
                token = tokenEl.GetString();
            }

            if (TryFindPropertyIgnoreCase(element, "validUntil", out var validUntilEl)
                && validUntilEl.TryGetDateTime(out var validUntil))
            {
                expiresAtUtc = DateTime.SpecifyKind(validUntil.ToUniversalTime(), DateTimeKind.Utc);
            }
            else if (!string.IsNullOrWhiteSpace(token) && TryExtractJwtExpiryUtc(token, out var jwtExpiry))
            {
                expiresAtUtc = jwtExpiry;
            }

            return !string.IsNullOrWhiteSpace(token);
        }

        return false;
    }

    private static bool TryExtractJwtExpiryUtc(string jwt, out DateTime expiryUtc)
    {
        expiryUtc = default;
        var parts = jwt.Split('.');
        if (parts.Length < 2)
        {
            return false;
        }

        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            var padding = payload.Length % 4;
            if (padding > 0)
            {
                payload = payload.PadRight(payload.Length + (4 - padding), '=');
            }

            var bytes = Convert.FromBase64String(payload);
            using var doc = JsonDocument.Parse(bytes);
            if (TryFindPropertyIgnoreCase(doc.RootElement, "exp", out var expEl)
                && expEl.TryGetInt64(out var unixSeconds))
            {
                expiryUtc = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;
                return true;
            }
        }
        catch
        {
            // Non-JWT opaque token string; caller keeps default lifetime.
        }

        return false;
    }

    private static string? ExtractJsonStringProperty(string json, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return TryFindPropertyIgnoreCase(document.RootElement, propertyName, out var prop)
            && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static bool TryFindPropertyIgnoreCase(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in element.EnumerateObject())
            {
                if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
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
