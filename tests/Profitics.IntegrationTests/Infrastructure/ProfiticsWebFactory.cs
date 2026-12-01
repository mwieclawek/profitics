using Profitics.Application.Common.Interfaces;
using Hangfire;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Profitics.IntegrationTests.Infrastructure;

/// <summary>
/// Real ASP.NET Core test host backed by the Testcontainers MS SQL Server database
/// with Hangfire background workers disabled and Blob Storage replaced by an in-memory double.
/// </summary>
public sealed class ProfiticsWebFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly TimeProvider? _timeProvider;

    public ProfiticsWebFactory(string connectionString, TimeProvider? timeProvider = null)
    {
        _connectionString = connectionString;
        _timeProvider = timeProvider;
        BlobStorage = new InMemoryBlobStorageService();
    }

    public InMemoryBlobStorageService BlobStorage { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _connectionString,
                ["ConnectionStrings:BlobStorage"] = "UseDevelopmentStorage=true",
                ["Hangfire:Enabled"] = "false",
                ["Database:AutoMigrateOnStartup"] = "false",
                ["DemoMode:Enabled"] = "false",
                ["Ksef:Mode"] = "Local"
            });
        });

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IBlobStorageService>();
            services.AddSingleton<IBlobStorageService>(BlobStorage);

            if (_timeProvider is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(_timeProvider);
            }

            // Ensure no Hangfire hosted service runs during HTTP integration tests.
            var hangfireHosted = services
                .Where(d => d.ServiceType == typeof(IHostedService)
                            && (d.ImplementationType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) ?? false))
                .ToList();

            foreach (var descriptor in hangfireHosted)
            {
                services.Remove(descriptor);
            }

            services.RemoveAll<IBackgroundJobClient>();
            services.RemoveAll<IRecurringJobManager>();
        });
    }
}
