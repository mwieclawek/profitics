using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Application.Categorization;

/// <summary>
/// Manually overrides an invoice's cost category and optionally persists a supplier NIP rule.
/// </summary>
public sealed class AssignInvoiceCategoryCommandHandler
    : ICommandHandler<AssignInvoiceCategoryCommand, UnitValue>
{
    private const int DefaultAutoCreatedSupplierRulePriority = 10;

    private readonly IInvoiceRepository _invoiceRepository;
    private readonly ICategorizationRuleRepository _ruleRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public AssignInvoiceCategoryCommandHandler(
        IInvoiceRepository invoiceRepository,
        ICategorizationRuleRepository ruleRepository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _invoiceRepository = invoiceRepository ?? throw new ArgumentNullException(nameof(invoiceRepository));
        _ruleRepository = ruleRepository ?? throw new ArgumentNullException(nameof(ruleRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<UnitValue>> HandleAsync(
        AssignInvoiceCategoryCommand command,
        CancellationToken cancellationToken = default)
    {
        var invoice = await _invoiceRepository.GetByIdAsync(command.InvoiceId, cancellationToken);
        if (invoice is null)
        {
            return DomainErrors.Invoice.NotFound(command.InvoiceId);
        }

        var categoryExists = await _invoiceRepository.CategoryExistsAsync(command.CategoryId, cancellationToken);
        if (!categoryExists)
        {
            return DomainErrors.Categorization.CategoryNotFound(command.CategoryId);
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        invoice.AssignCategory(command.CategoryId, CategorizationSource.ManualOverride, utcNow);

        if (command.CreateSupplierRule && invoice.SupplierNip is not null)
        {
            var supplierRuleExists = await _ruleRepository.ExistsActiveRuleAsync(
                RuleType.SupplierNip,
                invoice.SupplierNip.Value,
                cancellationToken);

            if (!supplierRuleExists)
            {
                var ruleResult = CategorizationRule.Create(
                    RuleType.SupplierNip,
                    invoice.SupplierNip.Value,
                    command.CategoryId,
                    DefaultAutoCreatedSupplierRulePriority,
                    utcNow);

                if (ruleResult.IsFailure)
                {
                    return ruleResult.Error;
                }

                await _ruleRepository.AddAsync(ruleResult.Value, cancellationToken);
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return UnitValue.Value;
    }
}
