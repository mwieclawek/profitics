using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;

namespace Profitics.Application.KsefSettings;

internal static class KsefConfigurationMapper
{
    public static KsefConfigurationDto ToDto(KsefConfiguration configuration, ISecretProtector secretProtector)
    {
        var hasToken = !string.IsNullOrWhiteSpace(configuration.EncryptedToken);
        var maskedToken = hasToken
            ? (!string.IsNullOrWhiteSpace(configuration.TokenLast4)
                ? secretProtector.MaskSecret(configuration.TokenLast4)
                : "****")
            : null;
        var hasCertificate = !string.IsNullOrWhiteSpace(configuration.CertificateBlobPath);

        return new KsefConfigurationDto(
            configuration.CompanyNip.Value,
            configuration.Environment,
            configuration.AuthMode,
            hasToken,
            maskedToken,
            hasCertificate,
            configuration.AutoSyncEnabled,
            configuration.SyncIntervalMinutes,
            configuration.ConnectionStatus,
            configuration.LastConnectionTestAtUtc,
            configuration.LastErrorMessage,
            configuration.LastSyncedKsefTimestampUtc);
    }
}
