using Microsoft.EntityFrameworkCore;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Entities;

namespace Profitics.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core repository implementation for <see cref="AppUser"/> entities.
/// </summary>
public sealed class UserRepository : IUserRepository
{
    private readonly AppDbContext _dbContext;

    public UserRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<AppUser?> GetByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return null;
        }

        var email = normalizedEmail.Trim().ToLowerInvariant();
        return await _dbContext.AppUsers
            .FirstOrDefaultAsync(x => x.Email == email, cancellationToken);
    }

    public async Task<AppUser?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _dbContext.AppUsers
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task<bool> AnyUsersExistAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.AppUsers
            .AsNoTracking()
            .AnyAsync(cancellationToken);
    }

    public async Task AddAsync(AppUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        await _dbContext.AppUsers.AddAsync(user, cancellationToken);
    }
}
