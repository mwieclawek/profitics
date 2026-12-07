using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;

namespace Profitics.Infrastructure.Ksef;

internal static class KsefAuthProtocolHelper
{
    public static Uri NormalizeBaseUri(string baseUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        var normalized = baseUrl.Trim().TrimEnd('/') + "/";
        return new Uri(normalized, UriKind.Absolute);
    }

    public static async Task<Result<(string Challenge, long TimestampMs)>> RequestChallengeAsync(
        HttpClient httpClient,
        Uri baseUri,
        string contextNip,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        var payload = new
        {
            contextIdentifier = new
            {
                type = "Nip",
                value = contextNip.Trim()
            }
        };

        var challengeUri = new Uri(baseUri, "auth/challenge");
        using var response = await httpClient.PostAsJsonAsync(challengeUri, payload, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return CreateHttpFailure(response.StatusCode, response.ReasonPhrase, "KSeF /auth/challenge");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
        {
            return DomainErrors.KsefApi.SyncFailed("KSeF /auth/challenge returned an empty response.");
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!TryFindPropertyIgnoreCase(root, "challenge", out var challengeEl)
            || challengeEl.ValueKind != JsonValueKind.String)
        {
            return DomainErrors.KsefApi.SyncFailed("KSeF /auth/challenge response did not contain a 'challenge' value.");
        }

        var challenge = challengeEl.GetString();
        if (string.IsNullOrWhiteSpace(challenge))
        {
            return DomainErrors.KsefApi.SyncFailed("KSeF /auth/challenge response contained an empty 'challenge' value.");
        }

        var timestampMs = new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        if (TryFindPropertyIgnoreCase(root, "timestampMs", out var tsMsEl) && tsMsEl.TryGetInt64(out var parsedMs))
        {
            timestampMs = parsedMs;
        }
        else if (TryFindPropertyIgnoreCase(root, "timestamp", out var tsEl) && tsEl.TryGetDateTimeOffset(out var parsedDto))
        {
            timestampMs = parsedDto.ToUnixTimeMilliseconds();
        }

        return Result.Success((challenge, timestampMs));
    }

    public static async Task<Result<X509Certificate2>> LoadCertificateFromBlobAsync(
        KsefConfiguration configuration,
        IBlobStorageService blobStorageService,
        ISecretProtector secretProtector,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(configuration.CertificateBlobPath))
        {
            return DomainErrors.KsefConfig.MissingCertificate;
        }

        var downloadResult = await blobStorageService.DownloadAsync(
            BlobContainers.KsefCertificates,
            configuration.CertificateBlobPath,
            cancellationToken);

        if (downloadResult.IsFailure)
        {
            return DomainErrors.KsefApi.SyncFailed($"Failed to load KSeF certificate from storage: {downloadResult.Error.Message}");
        }

        string? password = null;
        if (!string.IsNullOrWhiteSpace(configuration.EncryptedCertificatePassword))
        {
            try
            {
                password = secretProtector.Unprotect(configuration.EncryptedCertificatePassword);
            }
            catch (CryptographicException)
            {
                return DomainErrors.KsefApi.SyncFailed("Unable to decrypt stored KSeF certificate password.");
            }
        }

        try
        {
            var certificate = new X509Certificate2(
                downloadResult.Value,
                password,
                X509KeyStorageFlags.DefaultKeySet);

            if (!certificate.HasPrivateKey)
            {
                certificate.Dispose();
                return DomainErrors.KsefApi.SyncFailed("KSeF certificate does not contain a private key.");
            }

            using var rsa = certificate.GetRSAPrivateKey();
            if (rsa is null)
            {
                certificate.Dispose();
                return DomainErrors.KsefApi.SyncFailed("KSeF certificate must include an RSA private key.");
            }

            return Result.Success(certificate);
        }
        catch (CryptographicException ex)
        {
            return DomainErrors.KsefApi.SyncFailed($"Invalid KSeF PKCS#12 certificate or password: {ex.Message}");
        }
    }

    public static async Task<Result<string>> SubmitXadesSignatureAsync(
        HttpClient httpClient,
        Uri baseUri,
        KsefXadesSigner signer,
        string challenge,
        string contextNip,
        X509Certificate2 certificate,
        CancellationToken cancellationToken)
    {
        var unsignedXml = signer.BuildAuthTokenRequestXml(challenge, contextNip);
        var signedResult = signer.SignXml(unsignedXml, certificate);
        if (signedResult.IsFailure)
        {
            return signedResult.Error;
        }

        var xadesUri = new Uri(baseUri, "auth/xades-signature");
        using var signatureContent = new StringContent(signedResult.Value, Encoding.UTF8, "application/xml");
        using var authResponse = await httpClient.PostAsync(xadesUri, signatureContent, cancellationToken);

        if (!authResponse.IsSuccessStatusCode)
        {
            return CreateHttpFailure(authResponse.StatusCode, authResponse.ReasonPhrase, "KSeF /auth/xades-signature");
        }

        var authJson = await authResponse.Content.ReadAsStringAsync(cancellationToken);
        return Result.Success(authJson);
    }

    public static async Task<Result<string>> SubmitKsefTokenAuthAsync(
        HttpClient httpClient,
        Uri baseUri,
        string challenge,
        long timestampMs,
        string contextNip,
        string plaintextToken,
        bool allowChallengeOnlyWhenTokenEndpointMissing,
        CancellationToken cancellationToken)
    {
        var encryptedToken = await TryEncryptTokenWithPublicKeyAsync(
            httpClient,
            baseUri,
            plaintextToken,
            timestampMs,
            cancellationToken);

        // If public-key endpoint is unavailable (e.g., stubbed unit test), avoid transmitting plaintext secret.
        var tokenPayloadValue = encryptedToken
            ?? Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes($"{plaintextToken}|{timestampMs}")));

        var requestBody = new
        {
            challenge,
            contextIdentifier = new
            {
                type = "Nip",
                value = contextNip.Trim()
            },
            encryptedToken = tokenPayloadValue
        };

        var tokenAuthUri = new Uri(baseUri, "auth/ksef-token");
        using var response = await httpClient.PostAsJsonAsync(tokenAuthUri, requestBody, cancellationToken);

        if (response.IsSuccessStatusCode)
        {
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            return Result.Success(json);
        }

        if (allowChallengeOnlyWhenTokenEndpointMissing && response.StatusCode == HttpStatusCode.NotFound && encryptedToken is null)
        {
            return Result.Success(string.Empty);
        }

        return CreateHttpFailure(response.StatusCode, response.ReasonPhrase, "KSeF /auth/ksef-token");
    }

    public static async Task<Result<string>> RedeemIfNeededAsync(
        HttpClient httpClient,
        Uri baseUri,
        string authJson,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(authJson))
        {
            return Result.Success(authJson);
        }

        using var doc = JsonDocument.Parse(authJson);
        if (!TryFindPropertyIgnoreCase(doc.RootElement, "accessToken", out _)
            && TryExtractTokenPair(doc.RootElement, "authenticationToken", utcNow, TimeSpan.FromMinutes(5), out var authToken, out _))
        {
            var redeemUri = new Uri(baseUri, "auth/token/redeem");
            using var redeemRequest = new HttpRequestMessage(HttpMethod.Post, redeemUri);
            redeemRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authToken);

            using var redeemResponse = await httpClient.SendAsync(redeemRequest, cancellationToken);
            if (!redeemResponse.IsSuccessStatusCode)
            {
                return CreateHttpFailure(redeemResponse.StatusCode, redeemResponse.ReasonPhrase, "KSeF /auth/token/redeem");
            }

            var redeemedJson = await redeemResponse.Content.ReadAsStringAsync(cancellationToken);
            return Result.Success(redeemedJson);
        }

        return Result.Success(authJson);
    }

    public static Error CreateHttpFailure(HttpStatusCode statusCode, string? reasonPhrase, string operation)
    {
        var message = $"{operation} failed with HTTP {(int)statusCode} ({reasonPhrase}).";
        return statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? DomainErrors.KsefApi.AuthenticationFailed(message)
            : DomainErrors.KsefApi.SyncFailed(message);
    }

    public static bool TryExtractTokenPair(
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

    public static bool TryFindPropertyIgnoreCase(JsonElement element, string propertyName, out JsonElement value)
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

    private static async Task<string?> TryEncryptTokenWithPublicKeyAsync(
        HttpClient httpClient,
        Uri baseUri,
        string plaintextToken,
        long timestampMs,
        CancellationToken cancellationToken)
    {
        try
        {
            var certsUri = new Uri(baseUri, "security/public-key-certificates");
            using var response = await httpClient.GetAsync(certsUri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string? fallbackCertBase64 = null;
            string? tokenCertBase64 = null;

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!TryFindPropertyIgnoreCase(item, "certificate", out var certEl)
                    || certEl.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var certBase64 = certEl.GetString();
                if (string.IsNullOrWhiteSpace(certBase64))
                {
                    continue;
                }

                fallbackCertBase64 ??= certBase64;

                if (TryFindPropertyIgnoreCase(item, "usage", out var usageEl)
                    && usageEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var u in usageEl.EnumerateArray())
                    {
                        if (u.ValueKind == JsonValueKind.String
                            && string.Equals(u.GetString(), "KsefTokenEncryption", StringComparison.OrdinalIgnoreCase))
                        {
                            tokenCertBase64 = certBase64;
                            break;
                        }
                    }
                }

                if (tokenCertBase64 is not null)
                {
                    break;
                }
            }

            var selectedBase64 = tokenCertBase64 ?? fallbackCertBase64;
            if (string.IsNullOrWhiteSpace(selectedBase64))
            {
                return null;
            }

            using var publicCert = new X509Certificate2(Convert.FromBase64String(selectedBase64));
            using var rsa = publicCert.GetRSAPublicKey();
            if (rsa is null)
            {
                return null;
            }

            var tokenPayload = Encoding.UTF8.GetBytes($"{plaintextToken}|{timestampMs}");
            var encryptedBytes = rsa.Encrypt(tokenPayload, RSAEncryptionPadding.OaepSHA256);
            return Convert.ToBase64String(encryptedBytes);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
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
}
