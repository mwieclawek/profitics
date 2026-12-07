using System.Data;
using Profitics.Application.Common.Models;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;

namespace Profitics.Application.Common.Interfaces;

public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface ISqlConnectionFactory
{
    IDbConnection CreateConnection();
}

public interface IInvoiceRepository
{
    Task<bool> ExistsByXmlHashAsync(string xmlSha256Hash, CancellationToken cancellationToken = default);

    Task<bool> ExistsByKsefNumberAsync(string ksefNumber, CancellationToken cancellationToken = default);

    Task<IReadOnlySet<string>> GetExistingKsefNumbersAsync(
        IEnumerable<string> ksefNumbers,
        CancellationToken cancellationToken = default);

    Task<Invoice?> GetByIdWithLinesAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Invoice?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task AddAsync(Invoice invoice, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Invoice>> GetOpenInvoicesDueBeforeAsync(DateOnly date, CancellationToken cancellationToken = default);

    Task<PagedResult<InvoiceSummaryDto>> GetPagedAsync(
        PaymentStatus? status,
        int? categoryId,
        string? searchTerm,
        DateOnly? dateFrom,
        DateOnly? dateTo,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LiabilityItemDto>> GetOpenLiabilitiesAsync(DateOnly referenceDate, CancellationToken cancellationToken = default);

    Task<bool> CategoryExistsAsync(int categoryId, CancellationToken cancellationToken = default);

    Task<string> GetCategoryNameAsync(int categoryId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CostCategoryDto>> GetAllCategoriesAsync(CancellationToken cancellationToken = default);

    Task<bool> AnyInvoicesExistAsync(CancellationToken cancellationToken = default);
}

public interface ICategorizationRuleRepository
{
    Task<IReadOnlyList<CategorizationRule>> GetAllAsync(bool activeOnly, CancellationToken cancellationToken = default);

    Task<CategorizationRule?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<bool> ExistsActiveRuleAsync(RuleType ruleType, string normalizedPattern, CancellationToken cancellationToken = default);

    Task AddAsync(CategorizationRule rule, CancellationToken cancellationToken = default);

    void Remove(CategorizationRule rule);
}

public interface ISalesRepository
{
    Task<bool> ExistsBatchByHashAsync(string csvSha256Hash, CancellationToken cancellationToken = default);

    Task AddBatchAsync(SalesImportBatch batch, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SalesProductRule>> GetProductRulesAsync(bool activeOnly, CancellationToken cancellationToken = default);

    Task<SalesProductRule?> GetProductRuleByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<SalesProductRule?> FindProductRuleByMatchAsync(SalesRuleMatchType matchType, string normalizedPattern, CancellationToken cancellationToken = default);

    Task AddProductRuleAsync(SalesProductRule rule, CancellationToken cancellationToken = default);

    void RemoveProductRule(SalesProductRule rule);

    Task<(int Inserted, int Updated)> UpsertRecordsAsync(
        Guid batchId,
        IReadOnlyList<SalesRecord> records,
        CancellationToken cancellationToken = default);

    Task<int> RecategorizeUnmappedRecordsAsync(
        ISalesCategoryResolver resolver,
        IReadOnlyList<SalesProductRule> activeRules,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UnmappedProductDto>> GetUnmappedProductsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SalesImportBatchDto>> GetRecentBatchesAsync(int take, CancellationToken cancellationToken = default);

    Task<bool> AnySalesExistAsync(CancellationToken cancellationToken = default);
}

public interface IKsefSyncLogRepository
{
    Task<DateTime?> GetLastSuccessfulSyncUtcAsync(CancellationToken cancellationToken = default);

    Task<KsefSyncLog?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<KsefSyncLog?> GetActiveAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<KsefSyncLog>> GetUnfinishedRunsAsync(CancellationToken cancellationToken = default);

    Task<KsefSyncLogDto?> GetLatestCompletedAsync(CancellationToken cancellationToken = default);

    Task AddAsync(KsefSyncLog log, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<KsefSyncLogDto>> GetRecentLogsAsync(int take, CancellationToken cancellationToken = default);
}
