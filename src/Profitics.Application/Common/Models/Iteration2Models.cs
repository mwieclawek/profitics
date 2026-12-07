using Profitics.Domain.Enums;

namespace Profitics.Application.Common.Models;

public sealed record AuthenticatedUserDto(
    Guid UserId,
    string Email,
    string DisplayName,
    UserRole Role,
    bool MustChangePassword);

public sealed record KsefConfigurationDto(
    string CompanyNip,
    KsefEnvironment Environment,
    KsefAuthMode AuthMode,
    bool HasToken,
    string? MaskedToken,
    bool HasCertificate,
    bool AutoSyncEnabled,
    int SyncIntervalMinutes,
    KsefConnectionStatus ConnectionStatus,
    DateTime? LastConnectionTestAtUtc,
    string? LastErrorMessage,
    DateTime? LastSyncedKsefTimestampUtc = null);

public sealed record KsefConnectionTestResultDto(
    bool Succeeded,
    KsefConnectionStatus Status,
    DateTime TestedAtUtc,
    string? Message);

public sealed record FileExportDto(
    string FileName,
    string ContentType,
    byte[] Content);
