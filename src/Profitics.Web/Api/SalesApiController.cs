using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Api;

[ApiController]
[Route("api/v1/sales")]
[Produces("application/json")]
public sealed class SalesApiController : ControllerBase
{
    [HttpPost("upload-csv")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(15 * 1024 * 1024)]
    [ProducesResponseType(typeof(ImportSalesResultDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UploadCsv(
        [FromForm] UploadSalesCsvFormRequest form,
        [FromServices] ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto> handler,
        CancellationToken cancellationToken = default)
    {
        var csvFile = form.File;
        if (csvFile is null && Request.HasFormContentType && Request.Form.Files.Count > 0)
        {
            csvFile = Request.Form.Files[0];
        }

        if (csvFile is null || csvFile.Length == 0)
        {
            return DomainErrors.SalesCsv.EmptyFile.ToProblemResult(HttpContext);
        }

        using var ms = new MemoryStream();
        await csvFile.CopyToAsync(ms, cancellationToken);

        var mapping = form.HasAnyColumnOverride()
            ? new GoPosColumnMapping(
                form.SaleDateColumn,
                form.ReceiptNumberColumn,
                form.ProductNameColumn,
                form.QuantityColumn,
                form.GrossSalesColumn,
                form.NetSalesColumn,
                form.DiscountAmountColumn,
                form.GrossWithoutDiscountColumn,
                form.PosProfitColumn,
                form.TheoreticalCostColumn,
                form.SalesCategoryColumn)
            : null;

        var command = new ImportGoPosCsvCommand(csvFile.FileName, ms.ToArray(), mapping);
        var result = await handler.HandleAsync(command, cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblemResult(HttpContext);
        }

        return StatusCode(StatusCodes.Status201Created, result.Value);
    }

    [HttpGet("batches")]
    [ProducesResponseType(typeof(IReadOnlyList<SalesImportBatchDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBatches(
        [FromServices] IQueryHandler<GetSalesImportBatchesQuery, IReadOnlyList<SalesImportBatchDto>> handler,
        [FromQuery] int take = 20,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new GetSalesImportBatchesQuery(take), cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpGet("unmapped-products")]
    [ProducesResponseType(typeof(IReadOnlyList<UnmappedProductDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUnmappedProducts(
        [FromServices] IQueryHandler<GetUnmappedSalesProductsQuery, IReadOnlyList<UnmappedProductDto>> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new GetUnmappedSalesProductsQuery(), cancellationToken);
        return result.ToActionResult(this);
    }
}

public sealed class UploadSalesCsvFormRequest
{
    public IFormFile? File { get; set; }

    public string? SaleDateColumn { get; set; }
    public string? ReceiptNumberColumn { get; set; }
    public string? ProductNameColumn { get; set; }
    public string? QuantityColumn { get; set; }
    public string? GrossSalesColumn { get; set; }
    public string? NetSalesColumn { get; set; }
    public string? DiscountAmountColumn { get; set; }
    public string? GrossWithoutDiscountColumn { get; set; }
    public string? PosProfitColumn { get; set; }
    public string? TheoreticalCostColumn { get; set; }
    public string? SalesCategoryColumn { get; set; }

    public bool HasAnyColumnOverride() =>
        !string.IsNullOrWhiteSpace(SaleDateColumn) ||
        !string.IsNullOrWhiteSpace(ReceiptNumberColumn) ||
        !string.IsNullOrWhiteSpace(ProductNameColumn) ||
        !string.IsNullOrWhiteSpace(QuantityColumn) ||
        !string.IsNullOrWhiteSpace(GrossSalesColumn) ||
        !string.IsNullOrWhiteSpace(NetSalesColumn) ||
        !string.IsNullOrWhiteSpace(DiscountAmountColumn) ||
        !string.IsNullOrWhiteSpace(GrossWithoutDiscountColumn) ||
        !string.IsNullOrWhiteSpace(PosProfitColumn) ||
        !string.IsNullOrWhiteSpace(TheoreticalCostColumn) ||
        !string.IsNullOrWhiteSpace(SalesCategoryColumn);
}
