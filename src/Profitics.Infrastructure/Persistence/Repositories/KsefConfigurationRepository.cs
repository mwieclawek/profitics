using Microsoft.EntityFrameworkCore;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Entities;

namespace Profitics.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core repository implementation for the singleton <see cref="KsefConfiguration"/> entity.
/// </summary>
public sealed class KsefConfigurationRepository : IKsefConfigurationRepository
{
    private readonly AppDbContext _dbContext;

    public KsefConfigurationRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<KsefConfiguration?> GetAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.KsefConfigurations
            .FirstOrDefaultAsync(x => x.Id == KsefConfiguration.SingletonId, cancellationToken);
    }

    public async Task UpsertAsync(KsefConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var entry = _dbContext.Entry(configuration);
        if (entry.State != EntityState.Detached)
        {
            return;
        }

        var exists = await _dbContext.KsefConfigurations
            .AsNoTracking()
            .AnyAsync(x => x.Id == configuration.Id, cancellationToken);

        if (exists)
        {
            _dbContext.KsefConfigurations.Update(configuration);
        }
        else
        {
            await _dbContext.KsefConfigurations.AddAsync(configuration, cancellationToken);
        }
    }
}
