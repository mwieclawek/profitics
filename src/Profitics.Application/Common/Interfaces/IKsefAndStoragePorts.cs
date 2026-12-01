using Profitics.Application.Common.Models;
using Profitics.Domain.Common;

namespace Profitics.Application.Common.Interfaces;

public static class BlobContainers
{
    public const string RawInvoices = "raw-invoices";
    public const string RawSalesReports = "raw-sales-reports";
}

public interface IKsefXmlParser
{
    Result<ParsedInvoiceDto> Parse(byte[] xmlBytes, string? explicitKsefNumber = null);
}

public interface IKsefClient
{
    Task<Result<IReadOnlyList<KsefFetchedInvoiceDto>>> FetchIncomingInvoicesAsync(
        DateTime sinceUtc,
        DateTime untilUtc,
        CancellationToken cancellationToken = default);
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
