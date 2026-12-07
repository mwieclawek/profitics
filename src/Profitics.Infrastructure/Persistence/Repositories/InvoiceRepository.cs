using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Profitics.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core repository implementation for <see cref="Invoice"/> aggregates and <see cref="CostCategory"/> lookups.
/// </summary>
public sealed class InvoiceRepository : IInvoiceRepository
{
    private readonly AppDbContext _dbContext;

    public InvoiceRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<bool> ExistsByXmlHashAsync(string xmlSha256Hash, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(xmlSha256Hash))
        {
            return false;
        }

        var normalizedHash = xmlSha256Hash.Trim().ToLowerInvariant();
        return await _dbContext.Invoices
            .AsNoTracking()
            .AnyAsync(x => x.XmlSha256Hash == normalizedHash, cancellationToken);
    }

    public async Task<bool> ExistsByKsefNumberAsync(string ksefNumber, CancellationToken cancellationToken = default)
    {
        var ksefResult = KsefReferenceNumber.Create(ksefNumber);
        if (ksefResult.IsFailure)
        {
            return false;
        }

        var target = ksefResult.Value;
        return await _dbContext.Invoices
            .AsNoTracking()
            .AnyAsync(x => x.KsefNumber == target, cancellationToken);
    }

    public async Task<IReadOnlySet<string>> GetExistingKsefNumbersAsync(
        IEnumerable<string> ksefNumbers,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ksefNumbers);

        var validNumbers = new List<KsefReferenceNumber>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in ksefNumbers)
        {
            var result = KsefReferenceNumber.Create(raw);
            if (result.IsSuccess && seen.Add(result.Value.Value))
            {
                validNumbers.Add(result.Value);
            }
        }

        if (validNumbers.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var existing = new HashSet<string>(StringComparer.Ordinal);
        const int batchSize = 500;

        foreach (var batch in validNumbers.Chunk(batchSize))
        {
            var matches = await _dbContext.Invoices
                .AsNoTracking()
                .Where(x => x.KsefNumber != null && batch.Contains(x.KsefNumber))
                .Select(x => x.KsefNumber!)
                .ToListAsync(cancellationToken);

            foreach (var match in matches)
            {
                existing.Add(match.Value);
            }
        }

        return existing;
    }

    public async Task<Invoice?> GetByIdWithLinesAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _dbContext.Invoices
            .AsNoTracking()
            .Include(x => x.Lines)
            .Include(x => x.Category)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task<Invoice?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _dbContext.Invoices
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
    }

    public async Task AddAsync(Invoice invoice, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        await _dbContext.Invoices.AddAsync(invoice, cancellationToken);
    }

    public async Task<IReadOnlyList<Invoice>> GetOpenInvoicesDueBeforeAsync(
        DateOnly date,
        CancellationToken cancellationToken = default)
    {
        return await _dbContext.Invoices
            .Where(x => x.PaymentStatus != PaymentStatus.Paid
                        && x.PaidAmount < x.TotalGross
                        && x.DueDate < date)
            .OrderBy(x => x.DueDate)
            .ThenBy(x => x.ImportedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<PagedResult<InvoiceSummaryDto>> GetPagedAsync(
        PaymentStatus? status,
        int? categoryId,
        string? searchTerm,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var safePage = page < 1 ? 1 : page;
        var safePageSize = pageSize < 1 ? 25 : pageSize;

        IQueryable<Invoice> query = BuildSearchableInvoiceQuery(searchTerm);

        if (status.HasValue)
        {
            query = query.Where(x => x.PaymentStatus == status.Value);
        }

        if (categoryId.HasValue)
        {
            query = query.Where(x => x.CategoryId == categoryId.Value);
        }

        if (dateFrom.HasValue)
        {
            query = query.Where(x => x.IssueDate >= dateFrom.Value);
        }

        if (dateTo.HasValue)
        {
            query = query.Where(x => x.IssueDate <= dateTo.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        if (totalCount == 0)
        {
            return new PagedResult<InvoiceSummaryDto>(Array.Empty<InvoiceSummaryDto>(), 0, safePage, safePageSize);
        }

        var rows = await query
            .OrderByDescending(x => x.IssueDate)
            .ThenByDescending(x => x.ImportedAtUtc)
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .Select(x => new
            {
                x.Id,
                x.KsefNumber,
                x.InvoiceNumber,
                x.SupplierNip,
                x.SupplierName,
                x.IssueDate,
                x.DueDate,
                x.IsDueDateEstimated,
                x.Currency,
                x.TotalNet,
                x.TotalVat,
                x.TotalGross,
                x.PaidAmount,
                x.PaymentStatus,
                x.PaymentMethod,
                x.CategoryId,
                CategoryName = x.Category != null ? x.Category.Name : string.Empty,
                x.CategorizationSource,
                x.IngestionSource,
                LineCount = x.Lines.Count
            })
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(row => new InvoiceSummaryDto(
                row.Id,
                row.KsefNumber?.Value,
                row.InvoiceNumber.Value,
                row.SupplierNip?.Value,
                row.SupplierName,
                row.IssueDate,
                row.DueDate,
                row.IsDueDateEstimated,
                row.Currency,
                row.TotalNet,
                row.TotalVat,
                row.TotalGross,
                row.PaidAmount,
                Math.Max(0.00m, row.TotalGross - row.PaidAmount),
                row.PaymentStatus,
                row.CategoryId,
                row.CategoryName,
                row.CategorizationSource,
                row.IngestionSource,
                row.LineCount,
                row.PaymentMethod))
            .ToList();

        return new PagedResult<InvoiceSummaryDto>(items, totalCount, safePage, safePageSize);
    }

    public async Task<IReadOnlyList<LiabilityItemDto>> GetOpenLiabilitiesAsync(
        DateOnly referenceDate,
        CancellationToken cancellationToken = default)
    {
        var rows = await _dbContext.Invoices
            .AsNoTracking()
            .Where(x => x.PaymentStatus != PaymentStatus.Paid && x.PaidAmount < x.TotalGross)
            .OrderBy(x => x.DueDate)
            .ThenBy(x => x.IssueDate)
            .Select(x => new
            {
                x.Id,
                x.InvoiceNumber,
                x.SupplierName,
                x.SupplierNip,
                x.DueDate,
                x.TotalGross,
                x.PaidAmount,
                x.PaymentStatus,
                CategoryName = x.Category != null ? x.Category.Name : string.Empty
            })
            .ToListAsync(cancellationToken);

        return rows
            .Select(row =>
            {
                var remaining = Math.Max(0.00m, row.TotalGross - row.PaidAmount);
                var effectiveStatus = row.DueDate < referenceDate
                    ? PaymentStatus.Overdue
                    : row.PaymentStatus;

                return new LiabilityItemDto(
                    row.Id,
                    row.InvoiceNumber.Value,
                    row.SupplierName,
                    row.SupplierNip?.Value,
                    row.DueDate,
                    row.DueDate.DayNumber - referenceDate.DayNumber,
                    row.TotalGross,
                    row.PaidAmount,
                    remaining,
                    effectiveStatus,
                    row.CategoryName);
            })
            .ToList();
    }

    public async Task<bool> CategoryExistsAsync(int categoryId, CancellationToken cancellationToken = default)
    {
        if (categoryId <= 0)
        {
            return false;
        }

        return await _dbContext.CostCategories
            .AsNoTracking()
            .AnyAsync(x => x.Id == categoryId, cancellationToken);
    }

    public async Task<string> GetCategoryNameAsync(int categoryId, CancellationToken cancellationToken = default)
    {
        var name = await _dbContext.CostCategories
            .AsNoTracking()
            .Where(x => x.Id == categoryId)
            .Select(x => x.Name)
            .FirstOrDefaultAsync(cancellationToken);

        return name ?? string.Empty;
    }

    public async Task<IReadOnlyList<CostCategoryDto>> GetAllCategoriesAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.CostCategories
            .AsNoTracking()
            .OrderBy(x => x.DisplayOrder)
            .ThenBy(x => x.Id)
            .Select(x => new CostCategoryDto(
                x.Id,
                x.Code,
                x.Name,
                x.SalesGroupCorrelation,
                x.IsSystem,
                x.DisplayOrder))
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> AnyInvoicesExistAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.Invoices
            .AsNoTracking()
            .AnyAsync(cancellationToken);
    }

    private IQueryable<Invoice> BuildSearchableInvoiceQuery(string? searchTerm)
    {
        if (string.IsNullOrWhiteSpace(searchTerm))
        {
            return _dbContext.Invoices.AsNoTracking();
        }

        var trimmed = searchTerm.Trim();
        var likePattern = $"%{EscapeLikePattern(trimmed)}%";

        var normalizedNipSearch = trimmed
            .Replace("PL", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

        if (normalizedNipSearch.Length > 0
            && !string.Equals(normalizedNipSearch, trimmed, StringComparison.Ordinal)
            && normalizedNipSearch.All(char.IsAsciiDigit))
        {
            var nipLikePattern = $"%{EscapeLikePattern(normalizedNipSearch)}%";
            return _dbContext.Invoices
                .FromSqlInterpolated(
                    $"SELECT * FROM dbo.Invoices WHERE SupplierName LIKE {likePattern} ESCAPE '\\' OR InvoiceNumber LIKE {likePattern} ESCAPE '\\' OR SupplierNip LIKE {likePattern} ESCAPE '\\' OR SupplierNip LIKE {nipLikePattern} ESCAPE '\\'")
                .AsNoTracking();
        }

        return _dbContext.Invoices
            .FromSqlInterpolated(
                $"SELECT * FROM dbo.Invoices WHERE SupplierName LIKE {likePattern} ESCAPE '\\' OR InvoiceNumber LIKE {likePattern} ESCAPE '\\' OR SupplierNip LIKE {likePattern} ESCAPE '\\'")
            .AsNoTracking();
    }

    private static string EscapeLikePattern(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal);
}
