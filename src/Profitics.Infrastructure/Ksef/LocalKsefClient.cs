using Microsoft.Extensions.Logging;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Safe local/demo KSeF adapter returning no external invoices when HTTP credentials are absent.
/// </summary>
public sealed class LocalKsefClient : IKsefClient
{
    private readonly ILogger<LocalKsefClient> _logger;

    public LocalKsefClient(ILogger<LocalKsefClient> logger)
    {
        _logger = logger;
    }

    public Task<Result<IReadOnlyList<KsefInvoiceMetadataDto>>> QueryInvoiceMetadataAsync(
        DateTime sinceUtc,
        DateTime untilUtc,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "LocalKsefClient active for window {SinceUtc:O}..{UntilUtc:O}; returning 0 metadata entries.",
            sinceUtc,
            untilUtc);

        return Task.FromResult(Result.Success<IReadOnlyList<KsefInvoiceMetadataDto>>(Array.Empty<KsefInvoiceMetadataDto>()));
    }

    public Task<Result<byte[]>> DownloadInvoiceXmlAsync(
        string ksefNumber,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Failure<byte[]>(
            DomainErrors.KsefApi.SyncFailed($"LocalKsefClient cannot download XML for '{ksefNumber}'.")));

    public Task<Result<IReadOnlyList<KsefFetchedInvoiceDto>>> FetchIncomingInvoicesAsync(
        DateTime sinceUtc,
        DateTime untilUtc,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "LocalKsefClient active for window {SinceUtc:O}..{UntilUtc:O}; returning 0 external invoices.",
            sinceUtc,
            untilUtc);

        return Task.FromResult(Result.Success<IReadOnlyList<KsefFetchedInvoiceDto>>(Array.Empty<KsefFetchedInvoiceDto>()));
    }
}
