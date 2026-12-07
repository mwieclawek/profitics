using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Profitics.Application.Auth;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.KsefSettings;
using Profitics.Domain.Common;
using Profitics.Infrastructure.Persistence.Repositories;
using Profitics.Infrastructure.Security;

namespace Profitics.Infrastructure;

/// <summary>
/// Dependency injection registration extensions for authentication, secret protection, and KSeF configuration management.
/// </summary>
public static class SecurityModuleExtensions
{
    public static IServiceCollection AddSecurityModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.AddDataProtection();

        services.TryAddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.TryAddSingleton<IPasswordHasherService, AspNetPasswordHasher>();

        services.TryAddScoped<IUserRepository, UserRepository>();
        services.TryAddScoped<IKsefConfigurationRepository, KsefConfigurationRepository>();

        services.TryAddScoped<ICommandHandler<LoginCommand, AuthenticatedUserDto>, LoginCommandHandler>();
        services.TryAddScoped<ICommandHandler<ChangePasswordCommand, UnitValue>, ChangePasswordCommandHandler>();

        services.TryAddScoped<IQueryHandler<GetKsefConfigurationQuery, KsefConfigurationDto>, GetKsefConfigurationQueryHandler>();
        services.TryAddScoped<ICommandHandler<SaveKsefConfigurationCommand, KsefConfigurationDto>, SaveKsefConfigurationCommandHandler>();
        services.TryAddScoped<ICommandHandler<TestKsefConnectionCommand, KsefConnectionTestResultDto>, TestKsefConnectionCommandHandler>();

        return services;
    }
}
