using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Api;

[ApiController]
[Route("api/v1/invoices")]
[Produces("application/json")]
public sealed class InvoicesApiController : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<InvoiceSummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetList(
        [FromServices] IQueryHandler<GetInvoicesListQuery, PagedResult<InvoiceSummaryDto>> handler,
        [FromQuery] PaymentStatus? status = null,
        [FromQuery] int? categoryId = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] DateOnly? dateFrom = null,
        [FromQuery] DateOnly? dateTo = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var query = new GetInvoicesListQuery(status, categoryId, searchTerm, dateFrom, dateTo, page, pageSize);
        var result = await handler.HandleAsync(query, cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(InvoiceDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(
        Guid id,
        [FromServices] IQueryHandler<GetInvoiceDetailQuery, InvoiceDetailDto> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new GetInvoiceDetailQuery(id), cancellationToken);
        return result.ToActionResult(this);
    }

    [HttpPost("upload-xml")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(30 * 1024 * 1024)]
    [ProducesResponseType(typeof(ImportInvoiceResultDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(BatchImportInvoicesResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UploadXml(
        [FromForm] UploadInvoiceXmlFormRequest form,
        [FromServices] ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> singleHandler,
        [FromServices] ICommandHandler<UploadInvoiceBatchCommand, BatchImportInvoicesResultDto> batchHandler,
        CancellationToken cancellationToken = default)
    {
        var uploadedFiles = CollectUploadedFiles(form);
        if (uploadedFiles.Count == 0)
        {
            return DomainErrors.Invoice.EmptyFile.ToProblemResult(HttpContext);
        }

        if (uploadedFiles.Count == 1)
        {
            var file = uploadedFiles[0];
            var bytes = await ReadFormFileBytesAsync(file, cancellationToken);
            var command = new UploadInvoiceXmlCommand(
                file.FileName,
                bytes,
                form.ExplicitKsefNumber,
                IngestionSource.ManualUpload);

            var singleResult = await singleHandler.HandleAsync(command, cancellationToken);
            return singleResult.ToCreatedResult(this, nameof(GetById), dto => new { id = dto.InvoiceId });
        }

        var payloads = new List<UploadXmlFilePayload>(uploadedFiles.Count);
        foreach (var file in uploadedFiles)
        {
            var bytes = await ReadFormFileBytesAsync(file, cancellationToken);
            payloads.Add(new UploadXmlFilePayload(file.FileName, bytes));
        }

        var batchResult = await batchHandler.HandleAsync(
            new UploadInvoiceBatchCommand(payloads, IngestionSource.ManualUpload),
            cancellationToken);

        return batchResult.ToActionResult(this);
    }

    [HttpPost("{id:guid}/pay")]
    [ProducesResponseType(typeof(PaymentStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkAsPaid(
        Guid id,
        [FromServices] ICommandHandler<MarkInvoiceAsPaidCommand, UnitValue> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new MarkInvoiceAsPaidCommand(id), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblemResult(HttpContext);
        }

        return Ok(new PaymentStatusResponse(id, PaymentStatus.Paid));
    }

    [HttpPost("{id:guid}/payments")]
    [ProducesResponseType(typeof(PaymentActionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RecordPartialPayment(
        Guid id,
        [FromBody] RecordPartialPaymentRequest request,
        [FromServices] ICommandHandler<RecordPartialPaymentCommand, UnitValue> handler,
        CancellationToken cancellationToken = default)
    {
        var result = await handler.HandleAsync(new RecordPartialPaymentCommand(id, request.Amount), cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblemResult(HttpContext);
        }

        return Ok(new PaymentActionResponse(id, request.Amount));
    }

    [HttpPatch("{id:guid}/category")]
    [ProducesResponseType(typeof(CategoryAssignmentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AssignCategory(
        Guid id,
        [FromBody] AssignInvoiceCategoryRequest request,
        [FromServices] ICommandHandler<AssignInvoiceCategoryCommand, UnitValue> handler,
        CancellationToken cancellationToken = default)
    {
        var command = new AssignInvoiceCategoryCommand(id, request.CategoryId, request.CreateSupplierRule);
        var result = await handler.HandleAsync(command, cancellationToken);
        if (result.IsFailure)
        {
            return result.Error.ToProblemResult(HttpContext);
        }

        return Ok(new CategoryAssignmentResponse(id, request.CategoryId, request.CreateSupplierRule));
    }

    private List<IFormFile> CollectUploadedFiles(UploadInvoiceXmlFormRequest form)
    {
        var collected = new List<IFormFile>();
        if (form.Files is { Count: > 0 })
        {
            collected.AddRange(form.Files);
        }

        if (form.File is not null && !collected.Contains(form.File))
        {
            collected.Add(form.File);
        }

        if (collected.Count == 0 && Request.HasFormContentType && Request.Form.Files.Count > 0)
        {
            collected.AddRange(Request.Form.Files);
        }

        return collected;
    }

    private static async Task<byte[]> ReadFormFileBytesAsync(IFormFile file, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, cancellationToken);
        return ms.ToArray();
    }
}

public sealed class UploadInvoiceXmlFormRequest
{
    public List<IFormFile>? Files { get; set; }

    public IFormFile? File { get; set; }

    public string? ExplicitKsefNumber { get; set; }
}

public sealed record RecordPartialPaymentRequest(decimal Amount);

public sealed record AssignInvoiceCategoryRequest(int CategoryId, bool CreateSupplierRule = false);

public sealed record PaymentStatusResponse(Guid InvoiceId, PaymentStatus Status);

public sealed record PaymentActionResponse(Guid InvoiceId, decimal RecordedAmount);

public sealed record CategoryAssignmentResponse(Guid InvoiceId, int CategoryId, bool SupplierRuleCreated);
