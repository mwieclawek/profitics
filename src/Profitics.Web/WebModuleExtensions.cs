using Profitics.Infrastructure;
using Profitics.Infrastructure.Seeding;

namespace Profitics.Web;

/// <summary>
/// Registers Web-layer configuration bindings, security/export modules, and startup seeding services.
/// </summary>
public static class WebModuleExtensions
{
    public static IServiceCollection AddWebModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSecurityModule();
        services.AddExportsModule();

        services.Configure<DemoModeOptions>(configuration.GetSection(DemoModeOptions.SectionName));
        services.AddScoped<SystemBaselineSeeder>();
        services.AddScoped<DemoDataSeeder>();

        return services;
    }
}
