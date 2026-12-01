using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;

namespace Profitics.Application.Sales;

/// <summary>
/// Creates or updates a GoPOS product classification rule and immediately re-evaluates
/// existing unmapped sales records against the updated active rule set.
/// </summary>
public sealed class UpsertSalesProductRuleCommandHandler : ICommandHandler<UpsertSalesProductRuleCommand, SalesProductRuleDto>
{
    private readonly ISalesRepository _salesRepository;
    private readonly ISalesCategoryResolver _categoryResolver;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public UpsertSalesProductRuleCommandHandler(
        ISalesRepository salesRepository,
        ISalesCategoryResolver categoryResolver,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _salesRepository = salesRepository;
        _categoryResolver = categoryResolver;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    public async Task<Result<SalesProductRuleDto>> HandleAsync(
        UpsertSalesProductRuleCommand command,
        CancellationToken cancellationToken = default)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var candidateResult = SalesProductRule.Create(
            command.MatchType,
            command.Pattern,
            command.TargetSalesCategory,
            command.Priority,
            utcNow);

        if (candidateResult.IsFailure)
        {
            return candidateResult.Error;
        }

        var candidate = candidateResult.Value;
        var existing = await _salesRepository.FindProductRuleByMatchAsync(
            candidate.MatchType,
            candidate.Pattern,
            cancellationToken);

        SalesProductRule rule;
        if (existing is not null)
        {
            existing.UpdateTargetCategory(command.TargetSalesCategory, command.Priority, isActive: true);
            rule = existing;
        }
        else
        {
            await _salesRepository.AddProductRuleAsync(candidate, cancellationToken);
            rule = candidate;
        }

        var activeRules = (await _salesRepository.GetProductRulesAsync(activeOnly: true, cancellationToken)).ToList();
        var existingIndex = activeRules.FindIndex(r => r.Id == rule.Id);
        if (existingIndex >= 0)
        {
            activeRules[existingIndex] = rule;
        }
        else
        {
            activeRules.Add(rule);
        }

        await _salesRepository.RecategorizeUnmappedRecordsAsync(_categoryResolver, activeRules, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new SalesProductRuleDto(
            rule.Id,
            rule.MatchType,
            rule.Pattern,
            rule.TargetSalesCategory,
            rule.Priority,
            rule.IsActive,
            rule.CreatedAtUtc);
    }
}
