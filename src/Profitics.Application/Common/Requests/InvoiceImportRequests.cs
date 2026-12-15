using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Domain.Enums;

namespace Profitics.Application.Common.Requests;

public sealed record UploadInvoiceXmlCommand(
    string FileName,
    byte[] XmlBytes,
    string? ExplicitKsefNumber = null,
    IngestionSource IngestionSource = IngestionSource.ManualUpload)
    : ICommand<ImportInvoiceResultDto>;

public sealed record UploadXmlFilePayload(
    string FileName,
    byte[] XmlBytes,
    string? ExplicitKsefNumber = null);

public sealed record UploadInvoiceBatchCommand(
    IReadOnlyList<UploadXmlFilePayload> Files,
    IngestionSource IngestionSource = IngestionSource.ManualUpload)
    : ICommand<BatchImportInvoicesResultDto>;

public sealed record SyncKsefInvoicesCommand(
    DateTime? OverrideFromUtc = null,
    DateTime? OverrideToUtc = null)
    : ICommand<KsefSyncResultDto>;

public sealed record StartKsefBackfillCommand(
    DateTime FromUtc,
    DateTime ToUtc)
    : ICommand<KsefSyncStatusDto>;

public sealed record StartKsefIncrementalSyncCommand
    : ICommand<KsefSyncStatusDto>;

public sealed record CancelKsefSyncCommand
    : ICommand<KsefSyncStatusDto>;

public sealed record RunDailyCronSyncCommand
    : ICommand<CronDailySyncResultDto>;

public sealed record GetKsefSyncStatusQuery
    : IQuery<KsefSyncStatusDto>;

public sealed record GetKsefSyncLogsQuery(int Take = 20)
    : IQuery<IReadOnlyList<KsefSyncLogDto>>;
