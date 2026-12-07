using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.Auth;

/// <summary>
/// Verifies the user's current password, validates new password strength, and updates the password hash.
/// </summary>
public sealed class ChangePasswordCommandHandler
    : ICommandHandler<ChangePasswordCommand, UnitValue>
{
    public const int MinimumPasswordLength = 8;

    private readonly IUserRepository _userRepository;
    private readonly IPasswordHasherService _passwordHasher;
    private readonly IUnitOfWork _unitOfWork;

    public ChangePasswordCommandHandler(
        IUserRepository userRepository,
        IPasswordHasherService passwordHasher,
        IUnitOfWork unitOfWork)
    {
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task<Result<UnitValue>> HandleAsync(
        ChangePasswordCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.NewPassword) || command.NewPassword.Length < MinimumPasswordLength)
        {
            return DomainErrors.Auth.WeakPassword;
        }

        var user = await _userRepository.GetByIdAsync(command.UserId, cancellationToken);
        if (user is null)
        {
            return DomainErrors.Auth.UserNotFound;
        }

        if (string.IsNullOrEmpty(command.CurrentPassword) || !_passwordHasher.VerifyPassword(user, command.CurrentPassword))
        {
            return DomainErrors.Auth.InvalidCurrentPassword;
        }

        var newHash = _passwordHasher.HashPassword(user, command.NewPassword);
        var changeResult = user.ChangePassword(newHash);
        if (changeResult.IsFailure)
        {
            return changeResult.Error;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return UnitValue.Value;
    }
}
