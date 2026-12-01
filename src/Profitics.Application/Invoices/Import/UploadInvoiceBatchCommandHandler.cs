using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Microsoft.Extensions.Logging;

namespace Profitics.Application.Invoices.Import;

/// <summary>
/// Sequentially imports a batch of KSeF XML invoices so EF Core DbContext operations remain scoped safely.
/// </summary>
public sealed class UploadInvoiceBatchCommandHandler
    : ICommandHandler<UploadInvoiceBatchCommand, BatchImportInvoicesResultDto>
{
    private readonly ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> _singleUploadHandler;
    private readonly ILogger<UploadInvoiceBatchCommandHandler> _logger;

    public UploadInvoiceBatchCommandHandler(
        ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> singleUploadHandler,
        ILogger<UploadInvoiceBatchCommandHandler> logger)
    {
        _singleUploadHandler = singleUploadHandler;
        _logger = logger;
    }

    public async Task<Result<BatchImportInvoicesResultDto>> HandleAsync(
        UploadInvoiceBatchCommand command,
        CancellationToken cancellationToken = default)
    {
        var files = command.Files ?? Array.Empty<UploadXmlFilePayload>();
        var imported = new List<ImportInvoiceResultDto>(files.Count);
        var failures = new List<BatchImportItemFailureDto>();
        var skippedDuplicateCount = 0;
        var failedCount = 0;

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var singleCommand = new UploadInvoiceXmlCommand(
                file.FileName,
                file.XmlBytes,
                file.ExplicitKsefNumber,
                command.IngestionSource);

            var result = await _singleUploadHandler.HandleAsync(singleCommand, cancellationToken);
            if (result.IsSuccess)
            {
                imported.Add(result.Value);
                continue;
            }

            var isDuplicate = result.Error.Type == ErrorType.Conflict;
            if (isDuplicate)
            {
                skippedDuplicateCount++;
            }
            else
            {
                failedCount++;
            }

            failures.Add(new BatchImportItemFailureDto(
                file.FileName,
                result.Error.Code,
                result.Error.Message,
                isDuplicate));
        }

        _logger.LogInformation(
            "Batch XML import finished: total={Total}, imported={Imported}, duplicates={Duplicates}, failed={Failed}.",
            files.Count,
            imported.Count,
            skippedDuplicateCount,
            failedCount);

        return new BatchImportInvoicesResultDto(
            files.Count,
            imported.Count,
            skippedDuplicateCount,
            failedCount,
            imported,
            failures);
    }
}
