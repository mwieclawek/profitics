using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// EF Core repository persisting and querying KSeF synchronization execution logs.
/// </summary>
public sealed class KsefSyncLogRepository : IKsefSyncLogRepository
{
    private readonly AppDbContext _dbContext;

    public KsefSyncLogRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<DateTime?> GetLastSuccessfulSyncUtcAsync(CancellationToken cancellationToken = default) =>
        await _dbContext.KsefSyncLogs
            .AsNoTracking()
            .Where(x => x.Status == SyncStatus.Succeeded && x.CompletedAtUtc != null)
            .OrderByDescending(x => x.CompletedAtUtc)
            .Select(x => x.CompletedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task AddAsync(KsefSyncLog log, CancellationToken cancellationToken = default) =>
        await _dbContext.KsefSyncLogs.AddAsync(log, cancellationToken);

    public async Task<IReadOnlyList<KsefSyncLogDto>> GetRecentLogsAsync(
        int take,
        CancellationToken cancellationToken = default)
    {
        var boundedTake = Math.Clamp(take, 1, 200);

        return await _dbContext.KsefSyncLogs
            .AsNoTracking()
            .OrderByDescending(x => x.StartedAtUtc)
            .Take(boundedTake)
            .Select(x => new KsefSyncLogDto(
                x.Id,
                x.StartedAtUtc,
                x.CompletedAtUtc,
                x.Status,
                x.FetchedCount,
                x.ImportedCount,
                x.SkippedDuplicateCount,
                x.ErrorMessage))
            .ToListAsync(cancellationToken);
    }
}
