using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Microsoft.Extensions.Logging;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// KSeF API 2.0 HTTP adapter fetching incoming purchase invoices (Subject2) by Invoicing timestamp.
/// </summary>
public sealed class KsefHttpClient : IKsefClient
{
    private const int DefaultPageSize = 100;

    private readonly HttpClient _httpClient;
    private readonly KsefAuthTokenProvider _tokenProvider;
    private readonly ILogger<KsefHttpClient> _logger;

    public KsefHttpClient(
        HttpClient httpClient,
        KsefAuthTokenProvider tokenProvider,
        ILogger<KsefHttpClient> logger)
    {
        _httpClient = httpClient;
        _tokenProvider = tokenProvider;
        _logger = logger;
    }

    public async Task<Result<IReadOnlyList<KsefFetchedInvoiceDto>>> FetchIncomingInvoicesAsync(
        DateTime sinceUtc,
        DateTime untilUtc,
        CancellationToken cancellationToken = default)
    {
        var tokenResult = await _tokenProvider.GetAccessTokenAsync(cancellationToken);
        if (tokenResult.IsFailure)
        {
            return tokenResult.Error;
        }

        var accessToken = tokenResult.Value;

        try
        {
            var metadataItems = new List<(string KsefNumber, DateTime InvoicingTimestampUtc)>();
            var pageOffset = 0;
            var hasMore = true;

            while (hasMore)
            {
                var queryPath = pageOffset == 0
                    ? "invoices/query/metadata"
                    : $"invoices/query/metadata?pageOffset={pageOffset}&pageSize={DefaultPageSize}";

                var requestBody = new
                {
                    subjectType = "Subject2",
                    dateRange = new
                    {
                        dateType = "Invoicing",
                        from = DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc).ToString("O"),
                        to = DateTime.SpecifyKind(untilUtc, DateTimeKind.Utc).ToString("O")
                    }
                };

                using var metadataRequest = new HttpRequestMessage(HttpMethod.Post, queryPath)
                {
                    Content = JsonContent.Create(requestBody)
                };
                metadataRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

                using var metadataResponse = await _httpClient.SendAsync(metadataRequest, cancellationToken);
                if (!metadataResponse.IsSuccessStatusCode)
                {
                    return DomainErrors.KsefApi.SyncFailed(
                        $"Metadata query failed with HTTP {(int)metadataResponse.StatusCode} ({metadataResponse.ReasonPhrase}).");
                }

                var metadataJson = await metadataResponse.Content.ReadAsStringAsync(cancellationToken);
                var pageResult = ParseMetadataPage(metadataJson, untilUtc);
                metadataItems.AddRange(pageResult.Items);

                hasMore = pageResult.HasMore && pageResult.Items.Count > 0;
                pageOffset++;
            }

            var fetchedInvoices = new List<KsefFetchedInvoiceDto>(metadataItems.Count);
            foreach (var item in metadataItems)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var downloadPath = $"invoices/ksef/{Uri.EscapeDataString(item.KsefNumber)}";
                using var downloadRequest = new HttpRequestMessage(HttpMethod.Get, downloadPath);
                downloadRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                downloadRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

                using var downloadResponse = await _httpClient.SendAsync(downloadRequest, cancellationToken);
                if (!downloadResponse.IsSuccessStatusCode)
                {
                    return DomainErrors.KsefApi.SyncFailed(
                        $"Failed to download invoice '{item.KsefNumber}' with HTTP {(int)downloadResponse.StatusCode} ({downloadResponse.ReasonPhrase}).");
                }

                var rawXmlBytes = await downloadResponse.Content.ReadAsByteArrayAsync(cancellationToken);
                fetchedInvoices.Add(new KsefFetchedInvoiceDto(
                    item.KsefNumber,
                    item.InvoicingTimestampUtc,
                    rawXmlBytes));
            }

            _logger.LogInformation(
                "Fetched {Count} incoming KSeF invoices for window {SinceUtc:O}..{UntilUtc:O}.",
                fetchedInvoices.Count,
                sinceUtc,
                untilUtc);

            return Result.Success<IReadOnlyList<KsefFetchedInvoiceDto>>(fetchedInvoices);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "KSeF HTTP client failed during invoice fetch.");
            return DomainErrors.KsefApi.SyncFailed(ex.Message);
        }
    }

    private static (List<(string KsefNumber, DateTime InvoicingTimestampUtc)> Items, bool HasMore) ParseMetadataPage(
        string json,
        DateTime fallbackTimestampUtc)
    {
        var items = new List<(string KsefNumber, DateTime InvoicingTimestampUtc)>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return (items, false);
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var hasMore = TryFindPropertyIgnoreCase(root, "hasMore", out var hasMoreElement)
            && hasMoreElement.ValueKind == JsonValueKind.True;

        if (!TryFindPropertyIgnoreCase(root, "invoices", out var listElement)
            && !TryFindPropertyIgnoreCase(root, "invoiceMetadataList", out listElement)
            && !TryFindPropertyIgnoreCase(root, "items", out listElement))
        {
            return (items, false);
        }

        if (listElement.ValueKind != JsonValueKind.Array)
        {
            return (items, false);
        }

        foreach (var entry in listElement.EnumerateArray())
        {
            if (!TryFindPropertyIgnoreCase(entry, "ksefNumber", out var ksefEl)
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
            if ((TryFindPropertyIgnoreCase(entry, "invoicingDate", out var tsEl)
                || TryFindPropertyIgnoreCase(entry, "invoicingTimestamp", out tsEl)
                || TryFindPropertyIgnoreCase(entry, "acquisitionTimestamp", out tsEl))
                && tsEl.TryGetDateTime(out var parsedTs))
            {
                timestampUtc = DateTime.SpecifyKind(parsedTs.ToUniversalTime(), DateTimeKind.Utc);
            }

            items.Add((ksefNumber, timestampUtc));
        }

        return (items, hasMore);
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
}
