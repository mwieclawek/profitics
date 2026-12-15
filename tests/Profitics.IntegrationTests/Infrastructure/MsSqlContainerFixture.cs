using Profitics.Application.Common.Interfaces;
using Profitics.Infrastructure;
using Profitics.Infrastructure.Persistence;
using Profitics.Infrastructure.Seeding;
using Profitics.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Testcontainers.MsSql;
using Xunit;

namespace Profitics.IntegrationTests.Infrastructure;

/// <summary>
/// Shared MS SQL Server 2022 Testcontainer fixture applying real EF Core migrations once
/// per integration test collection and providing fast transactional state resets.
/// </summary>
public sealed class MsSqlContainerFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
        .Build();

    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        var builder = new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = "ProfiticsIntegrationDb",
            MultipleActiveResultSets = true,
            TrustServerCertificate = true
        };

        ConnectionString = builder.ConnectionString;

        await using var dbContext = CreateDbContext();
        await dbContext.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _container.DisposeAsync();
    }

    public AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(ConnectionString, sql =>
                sql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName))
            .Options;

        return new AppDbContext(options);
    }

    public async Task ResetDatabaseAsync()
    {
        const string cleanupSql = """
            DELETE FROM dbo.InvoiceLines;
            DELETE FROM dbo.Invoices;
            DELETE FROM dbo.SalesRecords;
            DELETE FROM dbo.SalesImportBatches;
            DELETE FROM dbo.KsefSyncLogs;
            DELETE FROM dbo.AppUsers;
            DELETE FROM dbo.KsefConfigurations;
            DELETE FROM dbo.CategorizationRules;
            DELETE FROM dbo.DataProtectionKeys;
            DELETE FROM dbo.SalesProductRules WHERE CreatedAtUtc <> '2026-01-01T00:00:00.000';
            """;

        await using var dbContext = CreateDbContext();
        await dbContext.Database.ExecuteSqlRawAsync(cleanupSql);
    }

    public ServiceProvider BuildServiceProvider(
        TimeProvider? timeProvider = null,
        InMemoryBlobStorageService? blobStorage = null,
        bool demoModeEnabled = false)
    {
        var configValues = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = ConnectionString,
            ["ConnectionStrings:BlobStorage"] = "UseDevelopmentStorage=true",
            ["Storage:Provider"] = "Azurite",
            ["Ksef:Mode"] = "Local",
            ["DemoMode:Enabled"] = demoModeEnabled ? "true" : "false"
        };

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configValues)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddDbContext<AppDbContext>(options =>
            options.UseSqlServer(ConnectionString, sql =>
                sql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)));
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddSingleton(timeProvider ?? TimeProvider.System);

        services.AddKsefStorageModule(configuration);
        services.AddCategorizationPaymentsModule();
        services.AddAnalyticsCsvModule();
        services.AddSecurityModule();
        services.AddExportsModule();
        services.AddWebModule(configuration);
        services.TryAddScoped<SystemBaselineSeeder>();

        services.RemoveAll<IDataProtectionProvider>();
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());

        services.RemoveAll<IBlobStorageService>();
        services.AddSingleton<IBlobStorageService>(blobStorage ?? new InMemoryBlobStorageService());

        return services.BuildServiceProvider();
    }
}
