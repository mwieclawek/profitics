using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Profitics.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core repository handling GoPOS sales import batches, natural-key sales upserts,
/// and GoPOS product categorization rules.
/// </summary>
public sealed class SalesRepository : ISalesRepository
{
    private readonly AppDbContext _dbContext;

    public SalesRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<bool> ExistsBatchByHashAsync(string csvSha256Hash, CancellationToken cancellationToken = default)
    {
        var normalizedHash = csvSha256Hash.Trim().ToLowerInvariant();
        return _dbContext.SalesImportBatches
            .AsNoTracking()
            .AnyAsync(b => b.CsvSha256Hash == normalizedHash, cancellationToken);
    }

    public async Task AddBatchAsync(SalesImportBatch batch, CancellationToken cancellationToken = default) =>
        await _dbContext.SalesImportBatches.AddAsync(batch, cancellationToken);

    public async Task<IReadOnlyList<SalesProductRule>> GetProductRulesAsync(
        bool activeOnly,
        CancellationToken cancellationToken = default)
    {
        var query = _dbContext.SalesProductRules.AsNoTracking();
        if (activeOnly)
        {
            query = query.Where(r => r.IsActive);
        }

        return await query
            .OrderBy(r => r.MatchType)
            .ThenBy(r => r.Priority)
            .ThenBy(r => r.Pattern)
            .ToListAsync(cancellationToken);
    }

    public Task<SalesProductRule?> GetProductRuleByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        _dbContext.SalesProductRules.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

    public Task<SalesProductRule?> FindProductRuleByMatchAsync(
        SalesRuleMatchType matchType,
        string normalizedPattern,
        CancellationToken cancellationToken = default) =>
        _dbContext.SalesProductRules.FirstOrDefaultAsync(
            r => r.MatchType == matchType && r.Pattern == normalizedPattern,
            cancellationToken);

    public async Task AddProductRuleAsync(SalesProductRule rule, CancellationToken cancellationToken = default) =>
        await _dbContext.SalesProductRules.AddAsync(rule, cancellationToken);

    public void RemoveProductRule(SalesProductRule rule) =>
        _dbContext.SalesProductRules.Remove(rule);

    public async Task<(int Inserted, int Updated)> UpsertRecordsAsync(
        Guid batchId,
        IReadOnlyList<SalesRecord> records,
        CancellationToken cancellationToken = default)
    {
        if (records.Count == 0)
        {
            return (0, 0);
        }

        var minDate = records[0].SaleDate;
        var maxDate = records[0].SaleDate;
        for (var i = 1; i < records.Count; i++)
        {
            var d = records[i].SaleDate;
            if (d < minDate)
            {
                minDate = d;
            }

            if (d > maxDate)
            {
                maxDate = d;
            }
        }

        var existingRecords = await _dbContext.SalesRecords
            .Where(r => r.SaleDate >= minDate && r.SaleDate <= maxDate)
            .ToListAsync(cancellationToken);

        var existingLookup = new Dictionary<SalesNaturalKey, SalesRecord>(
            existingRecords.Count,
            SalesNaturalKeyComparer.Instance);

        foreach (var existing in existingRecords)
        {
            var key = new SalesNaturalKey(existing.SaleDate, existing.ReceiptNumber, existing.NormalizedProductName);
            existingLookup[key] = existing;
        }

        var toInsert = new List<SalesRecord>();
        var inserted = 0;
        var updated = 0;

        foreach (var record in records)
        {
            var key = new SalesNaturalKey(record.SaleDate, record.ReceiptNumber, record.NormalizedProductName);
            if (existingLookup.TryGetValue(key, out var existing))
            {
                existing.UpdateFromImport(
                    batchId,
                    record.ProductName,
                    record.Quantity,
                    record.NetSales,
                    record.GrossSales,
                    record.DiscountAmount,
                    record.GrossWithoutDiscount,
                    record.PosProfit,
                    record.TheoreticalCost,
                    record.SalesCategory);
                updated++;
            }
            else
            {
                existingLookup[key] = record;
                toInsert.Add(record);
                inserted++;
            }
        }

        if (toInsert.Count > 0)
        {
            await _dbContext.SalesRecords.AddRangeAsync(toInsert, cancellationToken);
        }

        return (inserted, updated);
    }

    public async Task<int> RecategorizeUnmappedRecordsAsync(
        ISalesCategoryResolver resolver,
        IReadOnlyList<SalesProductRule> activeRules,
        CancellationToken cancellationToken = default)
    {
        var unmappedRecords = await _dbContext.SalesRecords
            .Where(r => r.SalesCategory == SalesCategory.Unmapped)
            .ToListAsync(cancellationToken);

        var updatedCount = 0;
        foreach (var record in unmappedRecords)
        {
            var resolved = resolver.Resolve(record.NormalizedProductName, null, activeRules);
            if (resolved != SalesCategory.Unmapped)
            {
                record.ApplyCategory(resolved);
                updatedCount++;
            }
        }

        return updatedCount;
    }

    public async Task<IReadOnlyList<UnmappedProductDto>> GetUnmappedProductsAsync(CancellationToken cancellationToken = default)
    {
        var grouped = await _dbContext.SalesRecords
            .AsNoTracking()
            .Where(r => r.SalesCategory == SalesCategory.Unmapped)
            .GroupBy(r => r.NormalizedProductName)
            .Select(g => new
            {
                ProductName = g.Max(x => x.ProductName),
                NormalizedProductName = g.Key,
                OccurrenceCount = g.Count(),
                TotalNetSales = g.Sum(x => x.NetSales)
            })
            .OrderByDescending(x => x.TotalNetSales)
            .ThenByDescending(x => x.OccurrenceCount)
            .ToListAsync(cancellationToken);

        return grouped
            .Select(x => new UnmappedProductDto(
                x.ProductName ?? x.NormalizedProductName,
                x.NormalizedProductName,
                x.OccurrenceCount,
                x.TotalNetSales))
            .ToList();
    }

    public async Task<IReadOnlyList<SalesImportBatchDto>> GetRecentBatchesAsync(
        int take,
        CancellationToken cancellationToken = default)
    {
        var clampedTake = Math.Clamp(take, 1, 200);

        return await _dbContext.SalesImportBatches
            .AsNoTracking()
            .OrderByDescending(b => b.ImportedAtUtc)
            .Take(clampedTake)
            .Select(b => new SalesImportBatchDto(
                b.Id,
                b.FileName,
                b.DateFrom,
                b.DateTo,
                b.RowCount,
                b.ImportedAtUtc))
            .ToListAsync(cancellationToken);
    }

    public Task<bool> AnySalesExistAsync(CancellationToken cancellationToken = default) =>
        _dbContext.SalesRecords.AsNoTracking().AnyAsync(cancellationToken);

    private readonly record struct SalesNaturalKey(
        DateOnly SaleDate,
        string ReceiptNumber,
        string NormalizedProductName);

    private sealed class SalesNaturalKeyComparer : IEqualityComparer<SalesNaturalKey>
    {
        public static readonly SalesNaturalKeyComparer Instance = new();

        public bool Equals(SalesNaturalKey x, SalesNaturalKey y) =>
            x.SaleDate == y.SaleDate &&
            string.Equals(x.ReceiptNumber, y.ReceiptNumber, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.NormalizedProductName, y.NormalizedProductName, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(SalesNaturalKey obj)
        {
            var hash = new HashCode();
            hash.Add(obj.SaleDate);
            hash.Add(obj.ReceiptNumber, StringComparer.OrdinalIgnoreCase);
            hash.Add(obj.NormalizedProductName, StringComparer.OrdinalIgnoreCase);
            return hash.ToHashCode();
        }
    }
}
