using Profitics.Domain.Common;

namespace Profitics.Domain.Entities;

/// <summary>
/// Audit batch tracking an imported GoPOS sales CSV file and its blob archive path.
/// </summary>
public sealed class SalesImportBatch : Entity<Guid>
{
    private readonly List<SalesRecord> _records = new();

    private SalesImportBatch() { }

    private SalesImportBatch(
        Guid id,
        string fileName,
        string csvSha256Hash,
        string rawCsvBlobPath,
        DateOnly dateFrom,
        DateOnly dateTo,
        int rowCount,
        DateTime importedAtUtc)
    {
        Id = id;
        FileName = fileName;
        CsvSha256Hash = csvSha256Hash;
        RawCsvBlobPath = rawCsvBlobPath;
        DateFrom = dateFrom;
        DateTo = dateTo;
        RowCount = rowCount;
        ImportedAtUtc = importedAtUtc;
    }

    public string FileName { get; private set; } = string.Empty;

    public string CsvSha256Hash { get; private set; } = string.Empty;

    public string RawCsvBlobPath { get; private set; } = string.Empty;

    public DateOnly DateFrom { get; private set; }

    public DateOnly DateTo { get; private set; }

    public int RowCount { get; private set; }

    public DateTime ImportedAtUtc { get; private set; }

    public IReadOnlyCollection<SalesRecord> Records => _records.AsReadOnly();

    public static Result<SalesImportBatch> Create(
        string fileName,
        string csvSha256Hash,
        string rawCsvBlobPath,
        DateOnly dateFrom,
        DateOnly dateTo,
        int rowCount,
        DateTime importedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(csvSha256Hash) || csvSha256Hash.Length != 64)
        {
            return new Error("SalesBatch.InvalidHash", "CSV SHA-256 hash must be a 64-character hex string.", ErrorType.Validation);
        }

        var sanitizedFileName = string.IsNullOrWhiteSpace(fileName) ? "gopos-sales.csv" : Path.GetFileName(fileName.Trim());
        if (sanitizedFileName.Length > 260)
        {
            sanitizedFileName = sanitizedFileName[..260];
        }

        return new SalesImportBatch(
            Guid.NewGuid(),
            sanitizedFileName,
            csvSha256Hash.ToLowerInvariant(),
            rawCsvBlobPath.Trim(),
            dateFrom,
            dateTo,
            rowCount,
            importedAtUtc);
    }

    public void UpdateRowCount(int rowCount) => RowCount = rowCount;
}
