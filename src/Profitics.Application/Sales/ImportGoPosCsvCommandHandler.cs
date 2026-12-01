using System.Security.Cryptography;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Application.Sales;

/// <summary>
/// Imports a GoPOS sales CSV file idempotently, archives the raw CSV to blob storage,
/// classifies products against active rules, and upserts sales records by natural key.
/// </summary>
public sealed class ImportGoPosCsvCommandHandler : ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto>
{
    private readonly IGoPosCsvImporter _csvImporter;
    private readonly ISalesRepository _salesRepository;
    private readonly IBlobStorageService _blobStorageService;
    private readonly ISalesCategoryResolver _categoryResolver;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public ImportGoPosCsvCommandHandler(
        IGoPosCsvImporter csvImporter,
        ISalesRepository salesRepository,
        IBlobStorageService blobStorageService,
        ISalesCategoryResolver categoryResolver,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _csvImporter = csvImporter;
        _salesRepository = salesRepository;
        _blobStorageService = blobStorageService;
        _categoryResolver = categoryResolver;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    public async Task<Result<ImportSalesResultDto>> HandleAsync(
        ImportGoPosCsvCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.CsvBytes is null || command.CsvBytes.Length == 0)
        {
            return DomainErrors.SalesCsv.EmptyFile;
        }

        var csvSha256Hash = Convert.ToHexString(SHA256.HashData(command.CsvBytes)).ToLowerInvariant();
        if (await _salesRepository.ExistsBatchByHashAsync(csvSha256Hash, cancellationToken))
        {
            return DomainErrors.SalesCsv.DuplicateFile(csvSha256Hash);
        }

        var parseResult = _csvImporter.Parse(command.CsvBytes, command.ColumnMapping);
        if (parseResult.IsFailure)
        {
            return parseResult.Error;
        }

        var parsed = parseResult.Value;
        var effectiveHash = string.IsNullOrWhiteSpace(parsed.CsvSha256Hash)
            ? csvSha256Hash
            : parsed.CsvSha256Hash.ToLowerInvariant();

        var relativeBlobPath = $"{parsed.DateTo:yyyy}/{parsed.DateTo:MM}/{effectiveHash}.csv";
        var uploadResult = await _blobStorageService.UploadAsync(
            BlobContainers.RawSalesReports,
            relativeBlobPath,
            command.CsvBytes,
            "text/csv",
            cancellationToken);

        if (uploadResult.IsFailure)
        {
            return uploadResult.Error;
        }

        var storedBlobPath = string.IsNullOrWhiteSpace(uploadResult.Value)
            ? relativeBlobPath
            : uploadResult.Value;

        var activeRules = await _salesRepository.GetProductRulesAsync(activeOnly: true, cancellationToken);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        var batchResult = SalesImportBatch.Create(
            command.FileName,
            effectiveHash,
            storedBlobPath,
            parsed.DateFrom,
            parsed.DateTo,
            parsed.Rows.Count,
            utcNow);

        if (batchResult.IsFailure)
        {
            return batchResult.Error;
        }

        var batch = batchResult.Value;
        var records = new List<SalesRecord>(parsed.Rows.Count);
        var unmappedCount = 0;

        foreach (var row in parsed.Rows)
        {
            var resolvedCategory = _categoryResolver.Resolve(
                row.NormalizedProductName,
                row.ExplicitCsvCategory,
                activeRules);

            if (resolvedCategory == SalesCategory.Unmapped)
            {
                unmappedCount++;
            }

            var recordResult = SalesRecord.Create(
                batch.Id,
                row.SaleDate,
                row.ReceiptNumber,
                row.ProductName,
                row.Quantity,
                row.NetSales,
                row.GrossSales,
                row.DiscountAmount,
                row.GrossWithoutDiscount,
                row.PosProfit,
                row.TheoreticalCost,
                resolvedCategory);

            if (recordResult.IsFailure)
            {
                return recordResult.Error;
            }

            records.Add(recordResult.Value);
        }

        await _salesRepository.AddBatchAsync(batch, cancellationToken);
        var (inserted, updated) = await _salesRepository.UpsertRecordsAsync(batch.Id, records, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new ImportSalesResultDto(
            batch.Id,
            batch.FileName,
            batch.CsvSha256Hash,
            batch.RawCsvBlobPath,
            batch.DateFrom,
            batch.DateTo,
            parsed.Rows.Count,
            inserted,
            updated,
            unmappedCount);
    }
}
