using System.Net;
using Azure.Storage.Blobs;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Timeout;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Invoices.Import;
using Profitics.Infrastructure.BackgroundJobs;
using Profitics.Infrastructure.Ksef;
using Profitics.Infrastructure.Persistence.Repositories;
using Profitics.Infrastructure.Security;
using Profitics.Infrastructure.Storage;

namespace Profitics.Infrastructure;

/// <summary>
/// Dependency injection module registering KSeF 2.0 ingestion, XML parsing, dynamic Blob Storage,
/// resilient HTTP clients, async sync coordinator, and Hangfire sync services.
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
        services.AddDataProtection();
        services.TryAddSingleton<ISecretProtector, DataProtectionSecretProtector>();

        var ksefSection = configuration.GetSection(KsefOptions.SectionName);
        services.Configure<KsefOptions>(options => ksefSection.Bind(options));

        var ksefOptions = ksefSection.Get<KsefOptions>() ?? new KsefOptions();
        var baseUrl = NormalizeBaseUrl(ksefOptions.BaseUrl);

        var storageSection = configuration.GetSection(StorageOptions.SectionName);
        services.Configure<StorageOptions>(options => storageSection.Bind(options));
        var storageOptions = storageSection.Get<StorageOptions>() ?? new StorageOptions();

        if (string.Equals(storageOptions.Provider, "LocalFileSystem", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IBlobStorageService, LocalFileSystemBlobStorageService>();
        }
        else
        {
            // Supports both Azurite local emulator and Azure Storage Account ("AzureBlob" | "Azurite").
            var blobConnectionString = configuration.GetConnectionString("BlobStorage");
            if (string.IsNullOrWhiteSpace(blobConnectionString))
            {
                blobConnectionString = "UseDevelopmentStorage=true";
            }

            services.AddSingleton(_ => new BlobServiceClient(blobConnectionString));
            services.AddSingleton<IBlobStorageService, AzuriteBlobStorageService>();
        }

        services.AddSingleton<IKsefXmlParser, KsefXmlParser>();
        services.AddSingleton<KsefXadesSigner>();
        services.AddTransient<KsefRetryHeartbeatHandler>();

        var ksefAuthHttpBuilder = services.AddHttpClient(KsefAuthTokenProvider.HttpClientName, client =>
        {
            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        ksefAuthHttpBuilder.AddStandardResilienceHandler(ConfigureKsefResilience);
        ksefAuthHttpBuilder.AddHttpMessageHandler<KsefRetryHeartbeatHandler>();

        services.AddSingleton(sp => new KsefAuthTokenProvider(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<KsefXadesSigner>(),
            sp.GetRequiredService<IOptions<KsefOptions>>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<KsefAuthTokenProvider>>(),
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IBlobStorageService>(),
            sp.GetRequiredService<ISecretProtector>()));

        var ksefClientHttpBuilder = services.AddHttpClient<KsefHttpClient>(client =>
        {
            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        ksefClientHttpBuilder.AddStandardResilienceHandler(ConfigureKsefResilience);
        ksefClientHttpBuilder.AddHttpMessageHandler<KsefRetryHeartbeatHandler>();

        services.AddScoped<LocalKsefClient>();
        services.AddScoped<IKsefClient, DynamicKsefClient>();

        services.TryAddScoped<IKsefConfigurationRepository, KsefConfigurationRepository>();
        services.TryAddScoped<IKsefConnectionTester, KsefConnectionTester>();

        services.AddScoped<IKsefSyncLogRepository, KsefSyncLogRepository>();
        services.AddScoped<KsefSyncEngine>();
        services.AddSingleton<KsefSyncCoordinator>();
        services.AddSingleton<IKsefSyncCoordinator>(sp => sp.GetRequiredService<KsefSyncCoordinator>());
        services.AddSingleton<IKsefScheduleUpdater, HangfireKsefScheduleUpdater>();
        services.AddHostedService<KsefSyncBackgroundWorker>();
        services.AddScoped<KsefSyncJob>();

        services.AddScoped<IValidator<UploadInvoiceXmlCommand>, UploadInvoiceXmlCommandValidator>();
        services.AddScoped<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>, UploadInvoiceXmlCommandHandler>();
        services.AddScoped<ICommandHandler<UploadInvoiceBatchCommand, BatchImportInvoicesResultDto>, UploadInvoiceBatchCommandHandler>();
        services.AddScoped<ICommandHandler<SyncKsefInvoicesCommand, KsefSyncResultDto>, SyncKsefInvoicesCommandHandler>();
        services.AddScoped<ICommandHandler<StartKsefBackfillCommand, KsefSyncStatusDto>, StartKsefBackfillCommandHandler>();
        services.AddScoped<ICommandHandler<StartKsefIncrementalSyncCommand, KsefSyncStatusDto>, StartKsefIncrementalSyncCommandHandler>();
        services.AddScoped<ICommandHandler<CancelKsefSyncCommand, KsefSyncStatusDto>, CancelKsefSyncCommandHandler>();
        services.AddScoped<ICommandHandler<RunDailyCronSyncCommand, CronDailySyncResultDto>, RunDailyCronSyncCommandHandler>();
        services.AddScoped<IQueryHandler<GetKsefSyncStatusQuery, KsefSyncStatusDto>, GetKsefSyncStatusQueryHandler>();
        services.AddScoped<IQueryHandler<GetKsefSyncLogsQuery, IReadOnlyList<KsefSyncLogDto>>, GetKsefSyncLogsQueryHandler>();

        return services;
    }

    public static void ConfigureKsefResilience(HttpStandardResilienceOptions options)
    {
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(30);
        options.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(3);
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(1);

        options.Retry.MaxRetryAttempts = 4;
        options.Retry.BackoffType = DelayBackoffType.Exponential;
        options.Retry.UseJitter = true;
        options.Retry.Delay = TimeSpan.FromSeconds(1);

        options.Retry.ShouldHandle = args =>
        {
            if (args.Outcome.Exception is HttpRequestException or TimeoutRejectedException)
            {
                return ValueTask.FromResult(true);
            }

            if (args.Outcome.Result is { } response)
            {
                var status = (int)response.StatusCode;
                var shouldRetry = response.StatusCode == HttpStatusCode.TooManyRequests
                    || response.StatusCode == HttpStatusCode.RequestTimeout
                    || status >= 500;
                return ValueTask.FromResult(shouldRetry);
            }

            return ValueTask.FromResult(false);
        };

        options.Retry.DelayGenerator = args =>
        {
            if (args.Outcome.Result is { StatusCode: HttpStatusCode.TooManyRequests } response
                && response.Headers.RetryAfter is { } retryAfter)
            {
                TimeSpan? delay = null;
                if (retryAfter.Delta.HasValue)
                {
                    delay = retryAfter.Delta.Value;
                }
                else if (retryAfter.Date.HasValue)
                {
                    delay = retryAfter.Date.Value - DateTimeOffset.UtcNow;
                }

                if (delay.HasValue)
                {
                    var bounded = delay.Value < TimeSpan.FromMilliseconds(50)
                        ? TimeSpan.FromMilliseconds(50)
                        : delay.Value > TimeSpan.FromSeconds(60)
                            ? TimeSpan.FromSeconds(60)
                            : delay.Value;
                    return ValueTask.FromResult<TimeSpan?>(bounded);
                }
            }

            return ValueTask.FromResult<TimeSpan?>(null);
        };

        options.Retry.OnRetry = async args =>
        {
            await KsefSyncHeartbeatContext.BeatAsync(args.Context.CancellationToken);
        };
    }

    private static string NormalizeBaseUrl(string? baseUrl)
    {
        var effective = string.IsNullOrWhiteSpace(baseUrl)
            ? "https://api-test.ksef.mf.gov.pl/api/v2/"
            : baseUrl.Trim();
        return effective.EndsWith('/') ? effective : $"{effective}/";
    }
}
