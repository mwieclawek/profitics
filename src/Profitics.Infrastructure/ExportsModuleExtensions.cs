using FluentValidation;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Invoices.Exports;
using Profitics.Application.Invoices.Manual;
using Profitics.Infrastructure.Exports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Profitics.Infrastructure;

/// <summary>
/// Dependency injection registration extensions for manual expenses, CSV export, and QuestPDF generation.
/// </summary>
public static class ExportsModuleExtensions
{
    public static IServiceCollection AddExportsModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IInvoiceCsvExporter, InvoiceCsvExporter>();
        services.AddSingleton<IInvoicePdfGenerator, InvoicePdfGenerator>();

        services.TryAddScoped<IValidator<CreateManualExpenseCommand>, CreateManualExpenseCommandValidator>();

        services.AddScoped<ICommandHandler<CreateManualExpenseCommand, ImportInvoiceResultDto>, CreateManualExpenseCommandHandler>();
        services.AddScoped<IQueryHandler<ExportInvoicesCsvQuery, FileExportDto>, ExportInvoicesCsvQueryHandler>();
        services.AddScoped<IQueryHandler<GenerateInvoicePdfQuery, FileExportDto>, GenerateInvoicePdfQueryHandler>();

        return services;
    }
}
