using Profitics.Infrastructure.Seeding;

namespace Profitics.Web;

/// <summary>
/// Registers Web-layer configuration bindings and demo-mode startup seeding services.
/// </summary>
public static class WebModuleExtensions
{
    public static IServiceCollection AddWebModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<DemoModeOptions>(configuration.GetSection(DemoModeOptions.SectionName));
        services.AddScoped<DemoDataSeeder>();

        return services;
    }
}
