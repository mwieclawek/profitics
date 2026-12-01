using Profitics.Application.Common.Models;

namespace Profitics.Web.Models;

public sealed class UploadsViewModel
{
    public required IReadOnlyList<KsefSyncLogDto> SyncLogs { get; init; }

    public required IReadOnlyList<SalesImportBatchDto> SalesBatches { get; init; }

    public BatchImportInvoicesResultDto? LastXmlBatchResult { get; init; }

    public ImportSalesResultDto? LastCsvImportResult { get; init; }

    public KsefSyncResultDto? LastKsefSyncResult { get; init; }
}
