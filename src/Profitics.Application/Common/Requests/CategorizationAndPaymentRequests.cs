using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Application.Common.Requests;

public sealed record MarkInvoiceAsPaidCommand(Guid InvoiceId, PaymentMethod? PaymentMethod = null) : ICommand<UnitValue>;

public sealed record RecordPartialPaymentCommand(Guid InvoiceId, decimal Amount, PaymentMethod? PaymentMethod = null) : ICommand<UnitValue>;

public sealed record AssignInvoiceCategoryCommand(
    Guid InvoiceId,
    int CategoryId,
    bool CreateSupplierRule = false) : ICommand<UnitValue>;

public sealed record RefreshOverdueInvoicesCommand() : ICommand<int>;

public sealed record GetInvoicesListQuery(
    PaymentStatus? Status = null,
    int? CategoryId = null,
    string? SearchTerm = null,
    DateOnly? DateFrom = null,
    DateOnly? DateTo = null,
    int Page = 1,
    int PageSize = 25) : IQuery<PagedResult<InvoiceSummaryDto>>;

public sealed record GetInvoiceDetailQuery(Guid InvoiceId) : IQuery<InvoiceDetailDto>;

public sealed record GetUpcomingLiabilitiesQuery(int HorizonDays = 14) : IQuery<UpcomingLiabilitiesDto>;

public sealed record GetCostCategoriesQuery() : IQuery<IReadOnlyList<CostCategoryDto>>;

public sealed record GetCategorizationRulesQuery(bool ActiveOnly = false) : IQuery<IReadOnlyList<CategorizationRuleDto>>;

public sealed record CreateCategorizationRuleCommand(
    RuleType RuleType,
    string Pattern,
    int TargetCategoryId,
    int Priority = 100) : ICommand<CategorizationRuleDto>;

public sealed record ToggleCategorizationRuleCommand(Guid RuleId, bool IsActive) : ICommand<UnitValue>;

public sealed record DeleteCategorizationRuleCommand(Guid RuleId) : ICommand<UnitValue>;
