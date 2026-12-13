using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Dynamically routes KSeF invoice fetching between <see cref="KsefHttpClient"/> and <see cref="LocalKsefClient"/>
/// based on the live <see cref="Domain.Entities.KsefConfiguration"/> in the database or fallback <see cref="KsefOptions"/>.
/// Serializes and caches resolution per DI scope so bounded concurrent XML downloads never touch
/// the shared scoped <see cref="Persistence.AppDbContext"/> concurrently.
/// Never falls back silently to <see cref="LocalKsefClient"/> when credentials exist in the database.
/// </summary>
public sealed class DynamicKsefClient : IKsefClient, IDisposable
{
    private readonly IKsefConfigurationRepository _configRepository;
    private readonly KsefOptions _options;
    private readonly KsefHttpClient _httpClient;
    private readonly LocalKsefClient _localClient;
    private readonly ILogger<DynamicKsefClient>? _logger;
    private readonly SemaphoreSlim _resolveLock = new(1, 1);
    private IKsefClient? _resolvedClient;

    public DynamicKsefClient(
        IKsefConfigurationRepository configRepository,
        IOptions<KsefOptions> options,
        KsefHttpClient httpClient,
        LocalKsefClient localClient,
        ILogger<DynamicKsefClient>? logger = null)
    {
        _configRepository = configRepository ?? throw new ArgumentNullException(nameof(configRepository));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _localClient = localClient ?? throw new ArgumentNullException(nameof(localClient));
        _logger = logger;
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
        var cached = Volatile.Read(ref _resolvedClient);
        if (cached is not null)
        {
            return cached;
        }

        await _resolveLock.WaitAsync(cancellationToken);
        try
        {
            if (_resolvedClient is not null)
            {
                return _resolvedClient;
            }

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

            IKsefClient selected = useHttpClient ? _httpClient : _localClient;
            Volatile.Write(ref _resolvedClient, selected);

            _logger?.LogInformation(
                "Resolved KSeF client {ClientName} (Environment={Environment}, AuthMethod={AuthMethod}, HasDbCredentials={HasCredentials}).",
                useHttpClient ? nameof(KsefHttpClient) : nameof(LocalKsefClient),
                config?.Environment.ToString() ?? "Options",
                config?.AuthMode.ToString() ?? "None",
                config?.HasStoredCredentials() ?? false);

            return selected;
        }
        finally
        {
            _resolveLock.Release();
        }
    }

    public void Dispose() => _resolveLock.Dispose();
}
