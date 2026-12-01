using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Profitics.Application.Payments;

/// <summary>
/// Transitions expired unpaid and partially paid invoices to <see cref="Domain.Enums.PaymentStatus.Overdue"/>.
/// </summary>
public sealed class RefreshOverdueInvoicesCommandHandler
    : ICommandHandler<RefreshOverdueInvoicesCommand, int>
{
    private readonly IInvoiceRepository _invoiceRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RefreshOverdueInvoicesCommandHandler> _logger;

    public RefreshOverdueInvoicesCommandHandler(
        IInvoiceRepository invoiceRepository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<RefreshOverdueInvoicesCommandHandler>? logger = null)
    {
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? NullLogger<RefreshOverdueInvoicesCommandHandler>.Instance;
    }

    public async Task<Result<int>> HandleAsync(
        RefreshOverdueInvoicesCommand command,
        CancellationToken cancellationToken = default)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var today = PolishTimeHelper.GetToday(_timeProvider);

        var openInvoices = await _invoiceRepository.GetOpenInvoicesDueBeforeAsync(today, cancellationToken);

        var transitionedCount = 0;
        foreach (var invoice in openInvoices)
        {
            if (invoice.MarkOverdueIfExpired(today, utcNow))
            {
                transitionedCount++;
            }
        }

        if (transitionedCount > 0)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            _logger.LogInformation(
                "Transitioned {TransitionedCount} open invoice(s) to Overdue as of {PolishDate}.",
                transitionedCount,
                today);
        }

        return transitionedCount;
    }
}
