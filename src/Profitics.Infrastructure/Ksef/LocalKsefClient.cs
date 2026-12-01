using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Microsoft.Extensions.Logging;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Safe local/demo KSeF adapter returning no external invoices when HTTP certificate mode is disabled.
/// </summary>
public sealed class LocalKsefClient : IKsefClient
{
    private readonly ILogger<LocalKsefClient> _logger;

    public LocalKsefClient(ILogger<LocalKsefClient> logger)
    {
        _logger = logger;
    }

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
