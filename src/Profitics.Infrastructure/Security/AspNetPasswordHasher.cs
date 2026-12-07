using Microsoft.AspNetCore.Identity;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Entities;

namespace Profitics.Infrastructure.Security;

/// <summary>
/// Password hashing and verification service backed by ASP.NET Core Identity <see cref="PasswordHasher{TUser}"/>.
/// </summary>
public sealed class AspNetPasswordHasher : IPasswordHasherService
{
    private readonly PasswordHasher<AppUser> _passwordHasher = new();

    public string HashPassword(AppUser user, string password)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrEmpty(password);

        return _passwordHasher.HashPassword(user, password);
    }

    public bool VerifyPassword(AppUser user, string password)
    {
        if (user is null || string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(user.PasswordHash))
        {
            return false;
        }

        var result = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
        return result is PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded;
    }
}
