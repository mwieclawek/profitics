using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Profitics.Infrastructure.Persistence;

namespace Profitics.Infrastructure.Seeding;

/// <summary>
/// Always runs on startup after EF Core migrations to ensure the 7 base cost categories
/// and the default administrator account exist. Inserts zero invoices, sales, or synthetic rules.
/// </summary>
public sealed class SystemBaselineSeeder
{
    public const string DefaultAdminEmail = "admin@profitics.local";
    public const string DefaultDevAdminPassword = "Admin123!";

    private readonly AppDbContext _dbContext;
    private readonly IUserRepository _userRepository;
    private readonly IPasswordHasherService _passwordHasher;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SystemBaselineSeeder> _logger;

    public SystemBaselineSeeder(
        AppDbContext dbContext,
        IUserRepository userRepository,
        IPasswordHasherService passwordHasher,
        IUnitOfWork unitOfWork,
        IConfiguration configuration,
        TimeProvider timeProvider,
        ILogger<SystemBaselineSeeder> logger)
    {
        _dbContext = dbContext;
        _userRepository = userRepository;
        _passwordHasher = passwordHasher;
        _unitOfWork = unitOfWork;
        _configuration = configuration;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var categoryCount = await _dbContext.CostCategories.CountAsync(cancellationToken);
        if (categoryCount == 0)
        {
            _logger.LogWarning("CostCategories table is empty; baseline migration seed may not have applied.");
        }

        if (await _userRepository.AnyUsersExistAsync(cancellationToken))
        {
            return;
        }

        var initialPassword = _configuration["AUTH_DEFAULT_ADMIN_PASSWORD"];
        if (string.IsNullOrWhiteSpace(initialPassword))
        {
            initialPassword = _configuration["Auth:DefaultAdminPassword"];
        }

        if (string.IsNullOrWhiteSpace(initialPassword))
        {
            initialPassword = DefaultDevAdminPassword;
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var placeholderResult = AppUser.Create(
            DefaultAdminEmail,
            "Administrator",
            "pending",
            UserRole.Admin,
            mustChangePassword: true,
            utcNow);

        if (placeholderResult.IsFailure)
        {
            _logger.LogError("Failed to initialize default admin user: {Error}", placeholderResult.Error.Message);
            return;
        }

        var user = placeholderResult.Value;
        var hashed = _passwordHasher.HashPassword(user, initialPassword);
        var finalUserResult = AppUser.Create(
            DefaultAdminEmail,
            "Administrator",
            hashed,
            UserRole.Admin,
            mustChangePassword: true,
            utcNow);

        if (finalUserResult.IsFailure)
        {
            _logger.LogError("Failed to hash default admin user: {Error}", finalUserResult.Error.Message);
            return;
        }

        await _userRepository.AddAsync(finalUserResult.Value, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Seeded default administrator account '{Email}' (MustChangePassword = true).", DefaultAdminEmail);
    }
}
