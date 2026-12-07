using Profitics.Application.Common.Models;
using Profitics.Domain.Enums;

namespace Profitics.Web.Models;

public sealed class KsefSyncPanelViewModel
{
    public KsefConnectionStatus KsefStatus { get; init; } = KsefConnectionStatus.NotConfigured;

    public bool HasCredentials { get; init; }

    public string ReturnController { get; init; } = "Uploads";

    public KsefSyncStatusDto? SyncStatus { get; init; }

    public IReadOnlyList<KsefSyncLogDto> SyncLogs { get; init; } = [];
}
