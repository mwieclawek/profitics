using FluentValidation;
using Profitics.Application.Categorization;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Invoices.Queries;
using Profitics.Application.Payments;
using Profitics.Domain.Common;
using Profitics.Infrastructure.BackgroundJobs;
using Profitics.Infrastructure.Persistence.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Profitics.Infrastructure;

/// <summary>
/// Dependency injection registration extensions for the Categorization, Payments, and Invoice Query module.
/// </summary>
public static class CategorizationPaymentsModuleExtensions
{
    public static IServiceCollection AddCategorizationPaymentsModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Persistence repositories
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddScoped<ICategorizationRuleRepository, CategorizationRuleRepository>();

        // Categorization strategies & engine
        services.AddScoped<ICategorizationStrategy, SupplierNipCategorizationStrategy>();
        services.AddScoped<ICategorizationStrategy, ProductKeywordCategorizationStrategy>();
        services.AddScoped<ICategorizationStrategy, FallbackCategorizationStrategy>();
        services.AddScoped<ICategorizationEngine, CategorizationEngine>();

        // Categorization & rule handlers (6)
        services.AddScoped<IQueryHandler<GetCostCategoriesQuery, IReadOnlyList<CostCategoryDto>>, GetCostCategoriesQueryHandler>();
        services.AddScoped<IQueryHandler<GetCategorizationRulesQuery, IReadOnlyList<CategorizationRuleDto>>, GetCategorizationRulesQueryHandler>();
        services.AddScoped<ICommandHandler<CreateCategorizationRuleCommand, CategorizationRuleDto>, CreateCategorizationRuleCommandHandler>();
        services.AddScoped<ICommandHandler<ToggleCategorizationRuleCommand, UnitValue>, ToggleCategorizationRuleCommandHandler>();
        services.AddScoped<ICommandHandler<DeleteCategorizationRuleCommand, UnitValue>, DeleteCategorizationRuleCommandHandler>();
        services.AddScoped<ICommandHandler<AssignInvoiceCategoryCommand, UnitValue>, AssignInvoiceCategoryCommandHandler>();

        // Payment handlers (4)
        services.AddScoped<ICommandHandler<MarkInvoiceAsPaidCommand, UnitValue>, MarkInvoiceAsPaidCommandHandler>();
        services.AddScoped<ICommandHandler<RecordPartialPaymentCommand, UnitValue>, RecordPartialPaymentCommandHandler>();
        services.AddScoped<ICommandHandler<RefreshOverdueInvoicesCommand, int>, RefreshOverdueInvoicesCommandHandler>();
        services.AddScoped<IQueryHandler<GetUpcomingLiabilitiesQuery, UpcomingLiabilitiesDto>, GetUpcomingLiabilitiesQueryHandler>();

        // Invoice query handlers (2)
        services.AddScoped<IQueryHandler<GetInvoicesListQuery, PagedResult<InvoiceSummaryDto>>, GetInvoicesListQueryHandler>();
        services.AddScoped<IQueryHandler<GetInvoiceDetailQuery, InvoiceDetailDto>, GetInvoiceDetailQueryHandler>();

        // FluentValidation validators
        services.TryAddScoped<IValidator<CreateCategorizationRuleCommand>, CreateCategorizationRuleCommandValidator>();
        services.TryAddScoped<IValidator<RecordPartialPaymentCommand>, RecordPartialPaymentCommandValidator>();

        // Background job
        services.AddScoped<OverdueInvoicesJob>();

        return services;
    }
}
