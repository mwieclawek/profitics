using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Profitics.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core repository implementation for <see cref="CategorizationRule"/> entities.
/// </summary>
public sealed class CategorizationRuleRepository : ICategorizationRuleRepository
{
    private readonly AppDbContext _dbContext;

    public CategorizationRuleRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<IReadOnlyList<CategorizationRule>> GetAllAsync(
        bool activeOnly,
        CancellationToken cancellationToken = default)
    {
        IQueryable<CategorizationRule> query = _dbContext.CategorizationRules
            .AsNoTracking()
            .Include(x => x.TargetCategory);

        if (activeOnly)
        {
            query = query.Where(x => x.IsActive);
        }

        return await query
            .OrderBy(x => x.Priority)
            .ThenBy(x => x.CreatedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<CategorizationRule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _dbContext.CategorizationRules
            .Include(x => x.TargetCategory)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task<bool> ExistsActiveRuleAsync(
        RuleType ruleType,
        string normalizedPattern,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(normalizedPattern))
        {
            return false;
        }

        var normalizedLower = normalizedPattern.Trim().ToLowerInvariant();
        return await _dbContext.CategorizationRules
            .AsNoTracking()
            .AnyAsync(
                x => x.IsActive && x.RuleType == ruleType && x.Pattern.ToLower() == normalizedLower,
                cancellationToken);
    }

    public async Task AddAsync(CategorizationRule rule, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        await _dbContext.CategorizationRules.AddAsync(rule, cancellationToken);
    }

    public void Remove(CategorizationRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        _dbContext.CategorizationRules.Remove(rule);
    }
}
