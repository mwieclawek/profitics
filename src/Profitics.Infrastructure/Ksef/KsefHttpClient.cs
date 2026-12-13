using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// KSeF API 2.0 HTTP adapter fetching incoming purchase invoices (Subject2) by Invoicing timestamp.
/// </summary>
public sealed class KsefHttpClient : IKsefClient
{
    private const int DefaultPageSize = 100;
    private const int MaxPagesPerWindow = 500;

    private readonly HttpClient _httpClient;
    private readonly KsefAuthTokenProvider _tokenProvider;
    private readonly ILogger<KsefHttpClient> _logger;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly KsefOptions _options;

    public KsefHttpClient(
        HttpClient httpClient,
        KsefAuthTokenProvider tokenProvider,
        ILogger<KsefHttpClient> logger,
        IServiceScopeFactory? scopeFactory = null,
        IOptions<KsefOptions>? options = null)
    {
        _httpClient = httpClient;
        _tokenProvider = tokenProvider;
        _logger = logger;
        _scopeFactory = scopeFactory;
        _options = options?.Value ?? new KsefOptions();
    }

    public async Task<Result<IReadOnlyList<KsefInvoiceMetadataDto>>> QueryInvoiceMetadataAsync(
        DateTime sinceUtc,
        DateTime untilUtc,
        CancellationToken cancellationToken = default)
    {
        var normalizedSinceUtc = PolishTimeHelper.EnsureUtc(sinceUtc);
        var normalizedUntilUtc = PolishTimeHelper.EnsureUtc(untilUtc);
        var dateType = _options.GetEffectiveQueryDateType();

        var tokenResult = await _tokenProvider.GetAccessTokenAsync(cancellationToken);
        if (tokenResult.IsFailure)
        {
            return tokenResult.Error;
        }

        var accessToken = tokenResult.Value;
        var baseUri = await ResolveActiveBaseUriAsync(cancellationToken);

        try
        {
            var metadataItems = new List<KsefInvoiceMetadataDto>();
            var seenKsefNumbers = new HashSet<string>(StringComparer.Ordinal);
            var pageOffset = 0;
            var hasMore = true;

            while (hasMore && pageOffset < MaxPagesPerWindow)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var queryPath = pageOffset == 0
                    ? "invoices/query/metadata"
                    : $"invoices/query/metadata?pageOffset={pageOffset}&pageSize={DefaultPageSize}";

                var requestBody = new
                {
                    subjectType = "Subject2",
                    dateRange = new
                    {
                        dateType,
                        from = normalizedSinceUtc.ToString("O"),
                        to = normalizedUntilUtc.ToString("O")
                    }
                };

                var metadataUri = baseUri is not null
                    ? new Uri(baseUri, queryPath)
                    : new Uri(queryPath, UriKind.Relative);

                using var metadataRequest = new HttpRequestMessage(HttpMethod.Post, metadataUri)
                {
                    Content = JsonContent.Create(requestBody)
                };
                metadataRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

                using var metadataResponse = await _httpClient.SendAsync(metadataRequest, cancellationToken);
                if (!metadataResponse.IsSuccessStatusCode)
                {
                    _logger.LogWarning(
                        "KSeF metadata query failed via {ClientName} {Url} (DateType={DateType}, Range={SinceUtc:O}..{UntilUtc:O}, Page={PageOffset}) with HTTP {StatusCode}.",
                        nameof(KsefHttpClient),
                        metadataUri,
                        dateType,
                        normalizedSinceUtc,
                        normalizedUntilUtc,
                        pageOffset,
                        (int)metadataResponse.StatusCode);

                    return KsefAuthProtocolHelper.CreateHttpFailure(
                        metadataResponse.StatusCode,
                        metadataResponse.ReasonPhrase,
                        "Metadata query");
                }

                var metadataJson = await metadataResponse.Content.ReadAsStringAsync(cancellationToken);
                var pageResult = ParseMetadataPage(metadataJson, normalizedUntilUtc);

                _logger.LogInformation(
                    "KSeF metadata query page via {ClientName} {Url} (DateType={DateType}, Range={SinceUtc:O}..{UntilUtc:O}, Page={PageOffset}) -> HTTP {StatusCode}, items={ItemCount}, hasMore={HasMore}, isTruncated={IsTruncated}.",
                    nameof(KsefHttpClient),
                    metadataUri,
                    dateType,
                    normalizedSinceUtc,
                    normalizedUntilUtc,
                    pageOffset,
                    (int)metadataResponse.StatusCode,
                    pageResult.Items.Count,
                    pageResult.HasMore,
                    pageResult.IsTruncated);

                await KsefSyncHeartbeatContext.BeatAsync(cancellationToken);

                foreach (var item in pageResult.Items)
                {
                    if (seenKsefNumbers.Add(item.KsefNumber))
                    {
                        metadataItems.Add(item);
                    }
                }

                if (pageResult.IsTruncated && !pageResult.HasMore)
                {
                    _logger.LogWarning(
                        "KSeF metadata query truncated (isTruncated=true, hasMore=false) for {SinceUtc:O}..{UntilUtc:O} (DateType={DateType}, Collected={Count}).",
                        normalizedSinceUtc,
                        normalizedUntilUtc,
                        dateType,
                        metadataItems.Count);

                    return DomainErrors.KsefApi.SyncFailed(
                        "Odpowiedź KSeF została ucięta (isTruncated=true — przekroczono limit 10 000 faktur w jednym oknie). Zawęź zakres dat synchronizacji.");
                }

                hasMore = pageResult.HasMore && pageResult.Items.Count > 0;
                pageOffset++;
            }

            if (hasMore && pageOffset >= MaxPagesPerWindow)
            {
                _logger.LogWarning(
                    "KSeF metadata query reached max page guard ({MaxPages}) for window {SinceUtc:O}..{UntilUtc:O}.",
                    MaxPagesPerWindow,
                    normalizedSinceUtc,
                    normalizedUntilUtc);
            }

            _logger.LogInformation(
                "KSeF metadata query completed via {ClientName} (DateType={DateType}, Range={SinceUtc:O}..{UntilUtc:O}) returning {TotalCount} unique invoices.",
                nameof(KsefHttpClient),
                dateType,
                normalizedSinceUtc,
                normalizedUntilUtc,
                metadataItems.Count);

            return Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(metadataItems);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "KSeF HTTP client failed during metadata query.");
            return DomainErrors.KsefApi.SyncFailed(ex.Message);
        }
    }

    public async Task<Result<byte[]>> DownloadInvoiceXmlAsync(
        string ksefNumber,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ksefNumber))
        {
            return DomainErrors.KsefApi.SyncFailed("KSeF reference number cannot be empty.");
        }

        var tokenResult = await _tokenProvider.GetAccessTokenAsync(cancellationToken);
        if (tokenResult.IsFailure)
        {
            return tokenResult.Error;
        }

        var accessToken = tokenResult.Value;
        var baseUri = await ResolveActiveBaseUriAsync(cancellationToken);

        try
        {
            var downloadPath = $"invoices/ksef/{Uri.EscapeDataString(ksefNumber.Trim())}";
            var downloadUri = baseUri is not null
                ? new Uri(baseUri, downloadPath)
                : new Uri(downloadPath, UriKind.Relative);

            using var downloadRequest = new HttpRequestMessage(HttpMethod.Get, downloadUri);
            downloadRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            downloadRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

            using var downloadResponse = await _httpClient.SendAsync(downloadRequest, cancellationToken);
            if (!downloadResponse.IsSuccessStatusCode)
            {
                return KsefAuthProtocolHelper.CreateHttpFailure(
                    downloadResponse.StatusCode,
                    downloadResponse.ReasonPhrase,
                    $"Download invoice '{ksefNumber}'");
            }

            var rawXmlBytes = await downloadResponse.Content.ReadAsByteArrayAsync(cancellationToken);
            await KsefSyncHeartbeatContext.BeatAsync(cancellationToken);
            return Result.Success(rawXmlBytes);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "KSeF HTTP client failed downloading invoice '{KsefNumber}'.", ksefNumber);
            return DomainErrors.KsefApi.SyncFailed(ex.Message);
        }
    }

    public async Task<Result<IReadOnlyList<KsefFetchedInvoiceDto>>> FetchIncomingInvoicesAsync(
        DateTime sinceUtc,
        DateTime untilUtc,
        CancellationToken cancellationToken = default)
    {
        var metadataResult = await QueryInvoiceMetadataAsync(sinceUtc, untilUtc, cancellationToken);
        if (metadataResult.IsFailure)
        {
            return metadataResult.Error;
        }

        var metadataItems = metadataResult.Value;
        var fetchedInvoices = new List<KsefFetchedInvoiceDto>(metadataItems.Count);

        foreach (var item in metadataItems)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var xmlResult = await DownloadInvoiceXmlAsync(item.KsefNumber, cancellationToken);
            if (xmlResult.IsFailure)
            {
                return xmlResult.Error;
            }

            fetchedInvoices.Add(new KsefFetchedInvoiceDto(
                item.KsefNumber,
                item.InvoicingTimestampUtc,
                xmlResult.Value));
        }

        _logger.LogInformation(
            "Fetched {Count} incoming KSeF invoices for window {SinceUtc:O}..{UntilUtc:O}.",
            fetchedInvoices.Count,
            sinceUtc,
            untilUtc);

        return Result.Success<IReadOnlyList<KsefFetchedInvoiceDto>>(fetchedInvoices);
    }

    private async Task<Uri?> ResolveActiveBaseUriAsync(CancellationToken cancellationToken)
    {
        if (_scopeFactory is null)
        {
            return _httpClient.BaseAddress;
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var configRepository = scope.ServiceProvider.GetService<IKsefConfigurationRepository>();
        if (configRepository is null)
        {
            return _httpClient.BaseAddress;
        }

        var config = await configRepository.GetAsync(cancellationToken);
        return config is not null && (config.ConnectionStatus != KsefConnectionStatus.NotConfigured || config.HasStoredCredentials())
            ? KsefAuthProtocolHelper.NormalizeBaseUri(config.GetBaseUrl())
            : _httpClient.BaseAddress;
    }

    private static (List<KsefInvoiceMetadataDto> Items, bool HasMore, bool IsTruncated) ParseMetadataPage(
        string json,
        DateTime fallbackTimestampUtc)
    {
        var items = new List<KsefInvoiceMetadataDto>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return (items, false, false);
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var hasMore = KsefAuthProtocolHelper.TryFindPropertyIgnoreCase(root, "hasMore", out var hasMoreElement)
            && hasMoreElement.ValueKind == JsonValueKind.True;
        var isTruncated = KsefAuthProtocolHelper.TryFindPropertyIgnoreCase(root, "isTruncated", out var truncatedElement)
            && truncatedElement.ValueKind == JsonValueKind.True;

        if (!KsefAuthProtocolHelper.TryFindPropertyIgnoreCase(root, "invoices", out var listElement)
            && !KsefAuthProtocolHelper.TryFindPropertyIgnoreCase(root, "invoiceMetadataList", out listElement)
            && !KsefAuthProtocolHelper.TryFindPropertyIgnoreCase(root, "items", out listElement))
        {
            return (items, false, isTruncated);
        }

        if (listElement.ValueKind != JsonValueKind.Array)
        {
            return (items, false, isTruncated);
        }

        foreach (var entry in listElement.EnumerateArray())
        {
            if (!KsefAuthProtocolHelper.TryFindPropertyIgnoreCase(entry, "ksefNumber", out var ksefEl)
                || ksefEl.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var ksefNumber = ksefEl.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(ksefNumber))
            {
                continue;
            }

            var timestampUtc = fallbackTimestampUtc;
            if ((KsefAuthProtocolHelper.TryFindPropertyIgnoreCase(entry, "permanentStorageDate", out var tsEl)
                || KsefAuthProtocolHelper.TryFindPropertyIgnoreCase(entry, "invoicingDate", out tsEl)
                || KsefAuthProtocolHelper.TryFindPropertyIgnoreCase(entry, "invoicingTimestamp", out tsEl)
                || KsefAuthProtocolHelper.TryFindPropertyIgnoreCase(entry, "acquisitionDate", out tsEl)
                || KsefAuthProtocolHelper.TryFindPropertyIgnoreCase(entry, "acquisitionTimestamp", out tsEl))
                && tsEl.TryGetDateTime(out var parsedTs))
            {
                timestampUtc = PolishTimeHelper.EnsureUtc(parsedTs);
            }

            items.Add(new KsefInvoiceMetadataDto(ksefNumber, timestampUtc));
        }

        return (items, hasMore, isTruncated);
    }
}
