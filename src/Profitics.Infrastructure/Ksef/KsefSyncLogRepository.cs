using Microsoft.EntityFrameworkCore;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.Persistence;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// EF Core repository persisting and querying KSeF synchronization execution logs and checkpoints.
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

    public async Task<KsefSyncLog?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        await _dbContext.KsefSyncLogs
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public async Task<KsefSyncLog?> GetActiveAsync(CancellationToken cancellationToken = default) =>
        await _dbContext.KsefSyncLogs
            .AsNoTracking()
            .Where(x => x.Status == SyncStatus.Queued || x.Status == SyncStatus.Running)
            .OrderByDescending(x => x.StartedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<KsefSyncLog>> GetUnfinishedRunsAsync(CancellationToken cancellationToken = default) =>
        await _dbContext.KsefSyncLogs
            .Where(x => x.Status == SyncStatus.Queued || x.Status == SyncStatus.Running)
            .OrderBy(x => x.StartedAtUtc)
            .ToListAsync(cancellationToken);

    public async Task<KsefSyncLogDto?> GetLatestCompletedAsync(CancellationToken cancellationToken = default) =>
        await _dbContext.KsefSyncLogs
            .AsNoTracking()
            .Where(x => x.Status == SyncStatus.Succeeded
                        || x.Status == SyncStatus.PartiallyFailed
                        || x.Status == SyncStatus.Failed
                        || x.Status == SyncStatus.Cancelled)
            .OrderByDescending(x => x.CompletedAtUtc ?? x.StartedAtUtc)
            .ThenByDescending(x => x.StartedAtUtc)
            .Select(x => new KsefSyncLogDto(
                x.Id,
                x.StartedAtUtc,
                x.CompletedAtUtc,
                x.Status,
                x.FetchedCount,
                x.ImportedCount,
                x.SkippedDuplicateCount,
                x.ErrorMessage,
                x.Mode,
                x.RequestedFromUtc,
                x.RequestedToUtc,
                x.CurrentChunkFromUtc,
                x.CurrentChunkToUtc,
                x.TotalChunks,
                x.CompletedChunks,
                x.FailedCount,
                x.ResumeAttemptCount))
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
                x.ErrorMessage,
                x.Mode,
                x.RequestedFromUtc,
                x.RequestedToUtc,
                x.CurrentChunkFromUtc,
                x.CurrentChunkToUtc,
                x.TotalChunks,
                x.CompletedChunks,
                x.FailedCount,
                x.ResumeAttemptCount))
            .ToListAsync(cancellationToken);
    }
}
