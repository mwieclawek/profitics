using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Application.KsefSettings;

/// <summary>
/// Returns the singleton KSeF configuration with masked credential indicators and zero plaintext secrets.
/// </summary>
public sealed class GetKsefConfigurationQueryHandler
    : IQueryHandler<GetKsefConfigurationQuery, KsefConfigurationDto>
{
    private readonly IKsefConfigurationRepository _configRepository;
    private readonly ISecretProtector _secretProtector;

    public GetKsefConfigurationQueryHandler(
        IKsefConfigurationRepository configRepository,
        ISecretProtector secretProtector)
    {
        _configRepository = configRepository ?? throw new ArgumentNullException(nameof(configRepository));
        _secretProtector = secretProtector ?? throw new ArgumentNullException(nameof(secretProtector));
    }

    public async Task<Result<KsefConfigurationDto>> HandleAsync(
        GetKsefConfigurationQuery query,
        CancellationToken cancellationToken = default)
    {
        var config = await _configRepository.GetAsync(cancellationToken);
        if (config is null)
        {
            return new KsefConfigurationDto(
                string.Empty,
                KsefEnvironment.Test,
                KsefAuthMode.Token,
                HasToken: false,
                MaskedToken: null,
                HasCertificate: false,
                AutoSyncEnabled: false,
                SyncIntervalMinutes: 15,
                KsefConnectionStatus.NotConfigured,
                LastConnectionTestAtUtc: null,
                LastErrorMessage: null,
                LastSyncedKsefTimestampUtc: null);
        }

        return KsefConfigurationMapper.ToDto(config, _secretProtector);
    }
}
