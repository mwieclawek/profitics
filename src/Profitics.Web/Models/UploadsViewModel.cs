using Profitics.Application.Common.Models;
using Profitics.Domain.Enums;

namespace Profitics.Web.Models;

public sealed class UploadsViewModel
{
    public KsefConnectionStatus KsefStatus { get; init; } = KsefConnectionStatus.NotConfigured;

    public required IReadOnlyList<KsefSyncLogDto> SyncLogs { get; init; }

    public required IReadOnlyList<SalesImportBatchDto> SalesBatches { get; init; }

    public BatchImportInvoicesResultDto? LastXmlBatchResult { get; init; }

    public ImportSalesResultDto? LastCsvImportResult { get; init; }

    public KsefSyncResultDto? LastKsefSyncResult { get; init; }

    public KsefSyncPanelViewModel? SyncPanel { get; init; }
}
