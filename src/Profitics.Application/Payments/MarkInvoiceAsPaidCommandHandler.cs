using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Payments;

/// <summary>
/// Marks an invoice as fully paid at the current UTC timestamp.
/// </summary>
public sealed class MarkInvoiceAsPaidCommandHandler
    : ICommandHandler<MarkInvoiceAsPaidCommand, UnitValue>
{
    private readonly IInvoiceRepository _invoiceRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public MarkInvoiceAsPaidCommandHandler(
        IInvoiceRepository invoiceRepository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<UnitValue>> HandleAsync(
        MarkInvoiceAsPaidCommand command,
        CancellationToken cancellationToken = default)
    {
        var invoice = await _invoiceRepository.GetByIdAsync(command.InvoiceId, cancellationToken);
        if (invoice is null)
        {
            return DomainErrors.Invoice.NotFound(command.InvoiceId);
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var markResult = invoice.MarkAsPaid(utcNow, command.PaymentMethod);
        if (markResult.IsFailure)
        {
            return markResult.Error;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return UnitValue.Value;
    }
}
