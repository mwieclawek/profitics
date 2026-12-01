using System.Reflection;
using Profitics.Application.Common.Interfaces;
using Profitics.Infrastructure;
using Profitics.Infrastructure.BackgroundJobs;
using Profitics.Infrastructure.Persistence;
using Profitics.Infrastructure.Seeding;
using Profitics.Web;
using Hangfire;
using Hangfire.Dashboard;
using Hangfire.SqlServer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

const string FallbackConnectionString =
    "Server=localhost,1433;Database=ProfiticsDb;User Id=sa;Password=Profitics_Dev!2026;TrustServerCertificate=True;MultipleActiveResultSets=True";

builder.Services.AddDbContext<AppDbContext>((sp, options) =>
{
    var configuration = sp.GetRequiredService<IConfiguration>();
    var connectionString = configuration.GetConnectionString("DefaultConnection") ?? FallbackConnectionString;
    options.UseSqlServer(connectionString, sql =>
        sql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName));
});

builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddKsefStorageModule(builder.Configuration);
builder.Services.AddCategorizationPaymentsModule();
builder.Services.AddAnalyticsCsvModule();
builder.Services.AddWebModule(builder.Configuration);

builder.Services.AddControllersWithViews();
builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Profitics API v1",
        Version = "v1",
        Description = "HoReCa cost control, KSeF XML ingestion, payment tracking, and GoPOS sales analytics API."
    });

    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath);
    }
});

builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("sqlserver");

if (builder.Configuration.GetValue("Hangfire:Enabled", true))
{
    builder.Services.AddHangfire((sp, config) =>
    {
        var configuration = sp.GetRequiredService<IConfiguration>();
        var connectionString = configuration.GetConnectionString("DefaultConnection") ?? FallbackConnectionString;

        config
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UseSqlServerStorage(connectionString, new SqlServerStorageOptions
            {
                CommandBatchMaxTimeout = TimeSpan.FromMinutes(5),
                SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5),
                QueuePollInterval = TimeSpan.FromSeconds(15),
                UseRecommendedIsolationLevel = true,
                DisableGlobalLocks = true,
                SchemaName = "hangfire",
                PrepareSchemaIfNecessary = true
            });
    });

    builder.Services.AddHangfireServer();
}

var app = builder.Build();

var autoMigrate = app.Configuration.GetValue("Database:AutoMigrateOnStartup", true);
if (autoMigrate)
{
    await using var scope = app.Services.CreateAsyncScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await dbContext.Database.MigrateAsync();

    var seeder = scope.ServiceProvider.GetRequiredService<DemoDataSeeder>();
    await seeder.SeedAsync();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Dashboard/Error");
    app.UseHsts();
}

app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Profitics API v1");
    options.RoutePrefix = "swagger";
});

app.UseStaticFiles();
app.UseRouting();
app.UseAuthorization();

var hangfireRuntimeEnabled = app.Configuration.GetValue("Hangfire:Enabled", true);
if (hangfireRuntimeEnabled)
{
    app.UseHangfireDashboard("/hangfire", new DashboardOptions
    {
        Authorization = new IDashboardAuthorizationFilter[] { new AllowDashboardInDemoFilter() }
    });

    var ksefCron = app.Configuration.GetValue<string>("Ksef:SyncCron") ?? "*/15 * * * *";
    var recurringJobManager = app.Services.GetRequiredService<IRecurringJobManager>();
    recurringJobManager.AddOrUpdate<KsefSyncJob>(
        "ksef-sync-job",
        job => job.ExecuteAsync(CancellationToken.None),
        ksefCron);

    recurringJobManager.AddOrUpdate<OverdueInvoicesJob>(
        "overdue-invoices-job",
        job => job.ExecuteAsync(CancellationToken.None),
        "5 0 * * *");
}

app.MapHealthChecks("/health");
app.MapControllers();
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Dashboard}/{action=Index}/{id?}");

app.Run();

public partial class Program;

file sealed class DatabaseHealthCheck : IHealthCheck
{
    private readonly AppDbContext _dbContext;

    public DatabaseHealthCheck(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var canConnect = await _dbContext.Database.CanConnectAsync(cancellationToken);
            return canConnect
                ? HealthCheckResult.Healthy("SQL Server connection succeeded.")
                : HealthCheckResult.Unhealthy("SQL Server connection returned false.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("SQL Server health check failed.", ex);
        }
    }
}

file sealed class AllowDashboardInDemoFilter : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context) => true;
}
