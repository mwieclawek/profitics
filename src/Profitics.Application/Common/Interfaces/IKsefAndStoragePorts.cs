using Profitics.Application.Common.Models;
using Profitics.Domain.Common;

namespace Profitics.Application.Common.Interfaces;

public static class BlobContainers
{
    public const string RawInvoices = "raw-invoices";
    public const string RawSalesReports = "raw-sales-reports";
    public const string KsefCertificates = "ksef-certificates";
    public const string ManualAttachments = "manual-attachments";
}

public interface IKsefXmlParser
{
    Result<ParsedInvoiceDto> Parse(byte[] xmlBytes, string? explicitKsefNumber = null);
}

public interface IKsefClient
{
    Task<Result<IReadOnlyList<KsefInvoiceMetadataDto>>> QueryInvoiceMetadataAsync(
        DateTime sinceUtc,
        DateTime untilUtc,
        CancellationToken cancellationToken = default);

    Task<Result<byte[]>> DownloadInvoiceXmlAsync(
        string ksefNumber,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<KsefFetchedInvoiceDto>>> FetchIncomingInvoicesAsync(
        DateTime sinceUtc,
        DateTime untilUtc,
        CancellationToken cancellationToken = default);
}

public interface IKsefSyncCoordinator
{
    Task<Result<KsefSyncStatusDto>> EnqueueBackfillAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken cancellationToken = default);

    Task<Result<KsefSyncStatusDto>> EnqueueIncrementalAsync(
        CancellationToken cancellationToken = default);

    Task<Result<KsefSyncStatusDto>> CancelActiveRunAsync(
        CancellationToken cancellationToken = default);

    Task<Result<KsefSyncResultDto?>> RunIncrementalSyncNowAsync(
        CancellationToken cancellationToken = default);

    Task TryRunScheduledIncrementalAsync(CancellationToken cancellationToken = default);

    Task<KsefSyncStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);
}

public interface IKsefScheduleUpdater
{
    void SyncSchedule(bool autoSyncEnabled, int syncIntervalMinutes);
}

public interface IBlobStorageService
{
    Task<Result<string>> UploadAsync(
        string containerName,
        string blobPath,
        byte[] content,
        string contentType,
        CancellationToken cancellationToken = default);

    Task<Result<byte[]>> DownloadAsync(
        string containerName,
        string blobPath,
        CancellationToken cancellationToken = default);
}
