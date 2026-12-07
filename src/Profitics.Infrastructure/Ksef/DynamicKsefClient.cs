using Microsoft.Extensions.Options;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Dynamically routes KSeF invoice fetching between <see cref="KsefHttpClient"/> and <see cref="LocalKsefClient"/>
/// based on the live <see cref="Domain.Entities.KsefConfiguration"/> in the database or fallback <see cref="KsefOptions"/>.
/// Never falls back silently to <see cref="LocalKsefClient"/> when credentials exist in the database.
/// </summary>
public sealed class DynamicKsefClient : IKsefClient
{
    private readonly IKsefConfigurationRepository _configRepository;
    private readonly KsefOptions _options;
    private readonly KsefHttpClient _httpClient;
    private readonly LocalKsefClient _localClient;

    public DynamicKsefClient(
        IKsefConfigurationRepository configRepository,
        IOptions<KsefOptions> options,
        KsefHttpClient httpClient,
        LocalKsefClient localClient)
    {
        _configRepository = configRepository ?? throw new ArgumentNullException(nameof(configRepository));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _localClient = localClient ?? throw new ArgumentNullException(nameof(localClient));
    }

    public async Task<Result<IReadOnlyList<KsefInvoiceMetadataDto>>> QueryInvoiceMetadataAsync(
        DateTime sinceUtc,
        DateTime untilUtc,
        CancellationToken cancellationToken = default)
    {
        var client = await ResolveClientAsync(cancellationToken);
        return await client.QueryInvoiceMetadataAsync(sinceUtc, untilUtc, cancellationToken);
    }

    public async Task<Result<byte[]>> DownloadInvoiceXmlAsync(
        string ksefNumber,
        CancellationToken cancellationToken = default)
    {
        var client = await ResolveClientAsync(cancellationToken);
        return await client.DownloadInvoiceXmlAsync(ksefNumber, cancellationToken);
    }

    public async Task<Result<IReadOnlyList<KsefFetchedInvoiceDto>>> FetchIncomingInvoicesAsync(
        DateTime sinceUtc,
        DateTime untilUtc,
        CancellationToken cancellationToken = default)
    {
        var client = await ResolveClientAsync(cancellationToken);
        return await client.FetchIncomingInvoicesAsync(sinceUtc, untilUtc, cancellationToken);
    }

    private async Task<IKsefClient> ResolveClientAsync(CancellationToken cancellationToken)
    {
        var config = await _configRepository.GetAsync(cancellationToken);
        var isHttpConfiguredInOptions = string.Equals(_options.Mode, "Http", StringComparison.OrdinalIgnoreCase);

        bool useHttpClient;
        if (config is not null)
        {
            useHttpClient = config.HasStoredCredentials()
                || (isHttpConfiguredInOptions && !string.IsNullOrWhiteSpace(_options.CertificatePath));
        }
        else
        {
            useHttpClient = isHttpConfiguredInOptions && !string.IsNullOrWhiteSpace(_options.CertificatePath);
        }

        return useHttpClient ? _httpClient : _localClient;
    }
}
