using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Domain.Entities;

/// <summary>
/// Lightweight application user entity for cookie authentication without EF Identity table overhead.
/// </summary>
public sealed class AppUser : Entity<Guid>
{
    private AppUser() { }

    private AppUser(
        Guid id,
        string email,
        string displayName,
        string passwordHash,
        UserRole role,
        bool mustChangePassword,
        bool isActive,
        DateTime createdAtUtc)
    {
        Id = id;
        Email = email;
        DisplayName = displayName;
        PasswordHash = passwordHash;
        Role = role;
        MustChangePassword = mustChangePassword;
        IsActive = isActive;
        CreatedAtUtc = createdAtUtc;
    }

    public string Email { get; private set; } = string.Empty;

    public string DisplayName { get; private set; } = string.Empty;

    public string PasswordHash { get; private set; } = string.Empty;

    public UserRole Role { get; private set; }

    public bool MustChangePassword { get; private set; }

    public bool IsActive { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? LastLoginAtUtc { get; private set; }

    public static Result<AppUser> Create(
        string? rawEmail,
        string? displayName,
        string? passwordHash,
        UserRole role,
        bool mustChangePassword,
        DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(rawEmail) || !rawEmail.Contains('@', StringComparison.Ordinal))
        {
            return new Error("User.InvalidEmail", "A valid email address is required.", ErrorType.Validation);
        }

        var normalizedEmail = rawEmail.Trim().ToLowerInvariant();
        if (normalizedEmail.Length > 256)
        {
            return new Error("User.EmailTooLong", "Email cannot exceed 256 characters.", ErrorType.Validation);
        }

        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            return new Error("User.EmptyPasswordHash", "Password hash is required.", ErrorType.Validation);
        }

        var normalizedName = string.IsNullOrWhiteSpace(displayName) ? normalizedEmail : displayName.Trim();
        if (normalizedName.Length > 150)
        {
            normalizedName = normalizedName[..150];
        }

        return new AppUser(
            Guid.NewGuid(),
            normalizedEmail,
            normalizedName,
            passwordHash,
            role,
            mustChangePassword,
            isActive: true,
            utcNow);
    }

    public void RecordLogin(DateTime utcNow) => LastLoginAtUtc = utcNow;

    public Result ChangePassword(string newPasswordHash)
    {
        if (string.IsNullOrWhiteSpace(newPasswordHash))
        {
            return new Error("User.EmptyPasswordHash", "New password hash cannot be empty.", ErrorType.Validation);
        }

        PasswordHash = newPasswordHash;
        MustChangePassword = false;
        return Result.Success();
    }

    public void SetActive(bool isActive) => IsActive = isActive;
}
