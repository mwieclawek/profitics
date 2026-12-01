using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Sales;

/// <summary>
/// Deletes an existing GoPOS sales product mapping rule.
/// </summary>
public sealed class DeleteSalesProductRuleCommandHandler : ICommandHandler<DeleteSalesProductRuleCommand, UnitValue>
{
    private readonly ISalesRepository _salesRepository;
    private readonly IUnitOfWork _unitOfWork;

    public DeleteSalesProductRuleCommandHandler(
        ISalesRepository salesRepository,
        IUnitOfWork unitOfWork)
    {
        _salesRepository = salesRepository;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<UnitValue>> HandleAsync(
        DeleteSalesProductRuleCommand command,
        CancellationToken cancellationToken = default)
    {
        var rule = await _salesRepository.GetProductRuleByIdAsync(command.RuleId, cancellationToken);
        if (rule is null)
        {
            return DomainErrors.SalesCsv.RuleNotFound(command.RuleId);
        }

        _salesRepository.RemoveProductRule(rule);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return UnitValue.Value;
    }
}
