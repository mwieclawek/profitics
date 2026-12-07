using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Payments;

/// <summary>
/// Records a partial payment on an invoice and recalculates payment status using Polish local time.
/// </summary>
public sealed class RecordPartialPaymentCommandHandler
    : ICommandHandler<RecordPartialPaymentCommand, UnitValue>
{
    private readonly IInvoiceRepository _invoiceRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public RecordPartialPaymentCommandHandler(
        IInvoiceRepository invoiceRepository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<UnitValue>> HandleAsync(
        RecordPartialPaymentCommand command,
        CancellationToken cancellationToken = default)
    {
        var invoice = await _invoiceRepository.GetByIdAsync(command.InvoiceId, cancellationToken);
        if (invoice is null)
        {
            return DomainErrors.Invoice.NotFound(command.InvoiceId);
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var today = PolishTimeHelper.GetToday(_timeProvider);

        var paymentResult = invoice.RecordPartialPayment(command.Amount, utcNow, today, command.PaymentMethod);
        if (paymentResult.IsFailure)
        {
            return paymentResult.Error;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return UnitValue.Value;
    }
}
