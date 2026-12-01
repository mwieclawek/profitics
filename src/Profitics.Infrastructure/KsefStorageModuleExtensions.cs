using Azure.Storage.Blobs;
using FluentValidation;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Invoices.Import;
using Profitics.Infrastructure.BackgroundJobs;
using Profitics.Infrastructure.Ksef;
using Profitics.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Profitics.Infrastructure;

/// <summary>
/// Dependency injection module registering KSeF 2.0 ingestion, XML parsing, Azurite Blob Storage, and Hangfire sync services.
/// </summary>
public static class KsefStorageModuleExtensions
{
    public static IServiceCollection AddKsefStorageModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(TimeProvider.System);

        var ksefSection = configuration.GetSection(KsefOptions.SectionName);
        services.Configure<KsefOptions>(options => ksefSection.Bind(options));

        var ksefOptions = ksefSection.Get<KsefOptions>() ?? new KsefOptions();
        var baseUrl = NormalizeBaseUrl(ksefOptions.BaseUrl);

        var blobConnectionString = configuration.GetConnectionString("BlobStorage");
        if (string.IsNullOrWhiteSpace(blobConnectionString))
        {
            blobConnectionString = "UseDevelopmentStorage=true";
        }

        services.AddSingleton(_ => new BlobServiceClient(blobConnectionString));
        services.AddSingleton<IBlobStorageService, AzuriteBlobStorageService>();

        services.AddSingleton<IKsefXmlParser, KsefXmlParser>();
        services.AddSingleton<KsefXadesSigner>();

        services.AddHttpClient(KsefAuthTokenProvider.HttpClientName, client =>
        {
            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = TimeSpan.FromSeconds(30);
        })
        .AddStandardResilienceHandler();

        services.AddSingleton(sp => new KsefAuthTokenProvider(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<KsefXadesSigner>(),
            sp.GetRequiredService<IOptions<KsefOptions>>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<KsefAuthTokenProvider>>()));

        var useHttpClient = string.Equals(ksefOptions.Mode, "Http", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(ksefOptions.CertificatePath);

        if (useHttpClient)
        {
            services.AddHttpClient<IKsefClient, KsefHttpClient>(client =>
            {
                client.BaseAddress = new Uri(baseUrl);
                client.Timeout = TimeSpan.FromSeconds(30);
            })
            .AddStandardResilienceHandler();
        }
        else
        {
            services.AddScoped<IKsefClient, LocalKsefClient>();
        }

        services.AddScoped<IKsefSyncLogRepository, KsefSyncLogRepository>();
        services.AddScoped<KsefSyncJob>();

        services.AddScoped<IValidator<UploadInvoiceXmlCommand>, UploadInvoiceXmlCommandValidator>();
        services.AddScoped<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>, UploadInvoiceXmlCommandHandler>();
        services.AddScoped<ICommandHandler<UploadInvoiceBatchCommand, BatchImportInvoicesResultDto>, UploadInvoiceBatchCommandHandler>();
        services.AddScoped<ICommandHandler<SyncKsefInvoicesCommand, KsefSyncResultDto>, SyncKsefInvoicesCommandHandler>();
        services.AddScoped<IQueryHandler<GetKsefSyncLogsQuery, IReadOnlyList<KsefSyncLogDto>>, GetKsefSyncLogsQueryHandler>();

        return services;
    }

    private static string NormalizeBaseUrl(string? baseUrl)
    {
        var effective = string.IsNullOrWhiteSpace(baseUrl)
            ? "https://api-test.ksef.mf.gov.pl/api/v2/"
            : baseUrl.Trim();
        return effective.EndsWith('/') ? effective : $"{effective}/";
    }
}
