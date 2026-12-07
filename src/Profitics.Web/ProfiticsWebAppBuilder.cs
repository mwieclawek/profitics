using System.Reflection;
using Hangfire;
using Hangfire.Dashboard;
using Hangfire.SqlServer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.OpenApi.Models;
using Profitics.Application.Common.Interfaces;
using Profitics.Infrastructure;
using Profitics.Infrastructure.BackgroundJobs;
using Profitics.Infrastructure.Persistence;
using Profitics.Infrastructure.Seeding;
using Profitics.Web.Middleware;

namespace Profitics.Web;

/// <summary>
/// Shared web host builder and database initializer used by both <c>Profitics.Web</c>
/// and the in-process <c>Profitics.Desktop</c> Photino host.
/// </summary>
public static class ProfiticsWebAppBuilder
{
    private const string FallbackConnectionString =
        "Server=localhost,1433;Database=ProfiticsDb;User Id=sa;Password=Profitics_Dev!2026;TrustServerCertificate=True;MultipleActiveResultSets=True";

    public static WebApplication BuildWebApp(
        string[] args,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configureBuilder?.Invoke(builder);

        ConfigureDataProtection(builder);
        ConfigureDatabaseAndModules(builder);
        ConfigureAuthenticationAndAuthorization(builder);
        ConfigureWebAndSwagger(builder);
        ConfigureHangfire(builder);

        var app = builder.Build();
        ConfigurePipeline(app);

        return app;
    }

    public static async Task InitializeDatabaseAsync(
        WebApplication app,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);

        await using var scope = app.Services.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        if (configuration.GetValue("Database:AutoMigrateOnStartup", true))
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        var baselineSeeder = scope.ServiceProvider.GetRequiredService<SystemBaselineSeeder>();
        await baselineSeeder.SeedAsync(cancellationToken);

        if (configuration.GetValue("DemoMode:Enabled", false))
        {
            var demoSeeder = scope.ServiceProvider.GetRequiredService<DemoDataSeeder>();
            await demoSeeder.SeedAsync(cancellationToken);
        }

        ConfigureHangfireRuntime(app, configuration);
    }

    private static void ConfigureHangfireRuntime(WebApplication app, IConfiguration configuration)
    {
        if (!configuration.GetValue("Hangfire:Enabled", true))
        {
            return;
        }

        app.MapHangfireDashboard("/hangfire", new DashboardOptions
        {
            Authorization = new IDashboardAuthorizationFilter[] { new AuthenticatedDashboardAuthorizationFilter() }
        });

        var ksefCron = configuration.GetValue<string>("Ksef:SyncCron") ?? "*/15 * * * *";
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

    private static void ConfigureDataProtection(WebApplicationBuilder builder)
    {
        var keyRingPath = builder.Configuration["DataProtection:KeyRingPath"];
        if (string.IsNullOrWhiteSpace(keyRingPath))
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            keyRingPath = string.IsNullOrWhiteSpace(localAppData)
                ? Path.Combine(AppContext.BaseDirectory, "keys")
                : Path.Combine(localAppData, "Profitics", "keys");
        }

        Directory.CreateDirectory(keyRingPath);

        builder.Services
            .AddDataProtection()
            .SetApplicationName("Profitics")
            .PersistKeysToFileSystem(new DirectoryInfo(keyRingPath));
    }

    private static void ConfigureDatabaseAndModules(WebApplicationBuilder builder)
    {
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
    }

    private static void ConfigureAuthenticationAndAuthorization(WebApplicationBuilder builder)
    {
        builder.Services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "Profitics.Auth";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.SlidingExpiration = true;
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
                options.LoginPath = "/Account/Login";
                options.AccessDeniedPath = "/Account/Login";
                options.Events = new CookieAuthenticationEvents
                {
                    OnRedirectToLogin = context =>
                    {
                        if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                        {
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            var problem = new ProblemDetails
                            {
                                Status = StatusCodes.Status401Unauthorized,
                                Title = "Unauthorized",
                                Detail = "Wymagane jest uwierzytelnienie, aby uzyskać dostęp do API.",
                                Type = "https://profitics.local/errors/Auth.Unauthorized",
                                Instance = context.Request.Path.Value
                            };
                            problem.Extensions["errorCode"] = "Auth.Unauthorized";

                            return context.Response.WriteAsJsonAsync(
                                problem,
                                options: null,
                                contentType: "application/problem+json",
                                cancellationToken: context.HttpContext.RequestAborted);
                        }

                        context.Response.Redirect(context.RedirectUri);
                        return Task.CompletedTask;
                    },
                    OnRedirectToAccessDenied = context =>
                    {
                        if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                        {
                            context.Response.StatusCode = StatusCodes.Status403Forbidden;
                            var problem = new ProblemDetails
                            {
                                Status = StatusCodes.Status403Forbidden,
                                Title = "Forbidden",
                                Detail = "Brak uprawnień do wybranego zasobu API.",
                                Type = "https://profitics.local/errors/Auth.Forbidden",
                                Instance = context.Request.Path.Value
                            };
                            problem.Extensions["errorCode"] = "Auth.Forbidden";

                            return context.Response.WriteAsJsonAsync(
                                problem,
                                options: null,
                                contentType: "application/problem+json",
                                cancellationToken: context.HttpContext.RequestAborted);
                        }

                        context.Response.Redirect(context.RedirectUri);
                        return Task.CompletedTask;
                    }
                };
            });

        builder.Services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
        });
    }

    private static void ConfigureWebAndSwagger(WebApplicationBuilder builder)
    {
        builder.Services
            .AddControllersWithViews()
            .AddApplicationPart(typeof(ProfiticsWebAppBuilder).Assembly);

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
    }

    private static void ConfigureHangfire(WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue("Hangfire:Enabled", true))
        {
            return;
        }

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

    private static void ConfigurePipeline(WebApplication app)
    {
        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Dashboard/Error");
            app.UseHsts();
        }

        app.UseStaticFiles();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<MustChangePasswordMiddleware>();

        // Protect Swagger UI and OpenAPI JSON under the same authenticated cookie policy.
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/swagger", StringComparison.OrdinalIgnoreCase) &&
                context.User.Identity?.IsAuthenticated != true)
            {
                await context.ChallengeAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }

            await next();
        });

        app.UseSwagger();
        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint("/swagger/v1/swagger.json", "Profitics API v1");
            options.RoutePrefix = "swagger";
        });

        app.MapHealthChecks("/health").AllowAnonymous();
        app.MapControllers();
        app.MapControllerRoute(
            name: "default",
            pattern: "{controller=Dashboard}/{action=Index}/{id?}");
    }
}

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

file sealed class AuthenticatedDashboardAuthorizationFilter : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context) =>
        context.GetHttpContext().User.Identity?.IsAuthenticated == true;
}
