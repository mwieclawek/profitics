using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Auth;

/// <summary>
/// Authenticates an application user by normalized email and password and records the login timestamp.
/// </summary>
public sealed class LoginCommandHandler
    : ICommandHandler<LoginCommand, AuthenticatedUserDto>
{
    private readonly IUserRepository _userRepository;
    private readonly IPasswordHasherService _passwordHasher;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public LoginCommandHandler(
        IUserRepository userRepository,
        IPasswordHasherService passwordHasher,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<AuthenticatedUserDto>> HandleAsync(
        LoginCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.Email) || string.IsNullOrWhiteSpace(command.Password))
        {
            return DomainErrors.Auth.InvalidCredentials;
        }

        var normalizedEmail = command.Email.Trim().ToLowerInvariant();
        var user = await _userRepository.GetByEmailAsync(normalizedEmail, cancellationToken);
        if (user is null)
        {
            return DomainErrors.Auth.InvalidCredentials;
        }

        if (!user.IsActive)
        {
            return DomainErrors.Auth.UserInactive;
        }

        if (!_passwordHasher.VerifyPassword(user, command.Password))
        {
            return DomainErrors.Auth.InvalidCredentials;
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        user.RecordLogin(utcNow);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new AuthenticatedUserDto(
            user.Id,
            user.Email,
            user.DisplayName,
            user.Role,
            user.MustChangePassword);
    }
}
