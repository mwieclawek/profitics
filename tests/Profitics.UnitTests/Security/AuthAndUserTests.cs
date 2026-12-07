using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Profitics.Application.Auth;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.Security;
using Xunit;

namespace Profitics.UnitTests.Security;

public sealed class AuthAndUserTests
{
    [Fact]
    public void AppUser_CreateAndChangePassword_ShouldNormalizeEmailAndResetMustChangePassword()
    {
        // Arrange - UT-AUTH-01
        var utcNow = new DateTime(2026, 10, 15, 10, 0, 0, DateTimeKind.Utc);

        var invalidResult = AppUser.Create(
            "invalid-email",
            "Admin",
            "hash",
            UserRole.Admin,
            mustChangePassword: true,
            utcNow);

        invalidResult.IsFailure.Should().BeTrue();
        invalidResult.Error.Code.Should().Be("User.InvalidEmail");

        // Act
        var createResult = AppUser.Create(
            "  Admin@Profitics.Local ",
            "  Administrator  ",
            "initial-hash",
            UserRole.Admin,
            mustChangePassword: true,
            utcNow);

        // Assert creation
        createResult.IsSuccess.Should().BeTrue();
        var user = createResult.Value;
        user.Email.Should().Be("admin@profitics.local");
        user.DisplayName.Should().Be("Administrator");
        user.MustChangePassword.Should().BeTrue();
        user.IsActive.Should().BeTrue();
        user.Role.Should().Be(UserRole.Admin);

        // Empty password hash rejected
        var emptyHashChange = user.ChangePassword(" ");
        emptyHashChange.IsFailure.Should().BeTrue();
        emptyHashChange.Error.Code.Should().Be("User.EmptyPasswordHash");
        user.MustChangePassword.Should().BeTrue();

        // Act - valid password change resets MustChangePassword
        var changeResult = user.ChangePassword("new-secure-hash");

        // Assert
        changeResult.IsSuccess.Should().BeTrue();
        user.PasswordHash.Should().Be("new-secure-hash");
        user.MustChangePassword.Should().BeFalse();
    }

    [Fact]
    public void AspNetPasswordHasher_HashAndVerify_ShouldMatchExactPasswordAndRejectMismatch()
    {
        // Arrange - UT-AUTH-02
        var hasher = new AspNetPasswordHasher();
        var utcNow = new DateTime(2026, 10, 15, 10, 0, 0, DateTimeKind.Utc);
        var placeholderUser = AppUser.Create(
            "admin@profitics.local",
            "Administrator",
            "pending",
            UserRole.Admin,
            mustChangePassword: true,
            utcNow).Value;

        // Act
        var hashed = hasher.HashPassword(placeholderUser, "Admin123!");
        hashed.Should().NotBeNullOrWhiteSpace();
        hashed.Should().NotBe("Admin123!");

        var persistedUser = AppUser.Create(
            "admin@profitics.local",
            "Administrator",
            hashed,
            UserRole.Admin,
            mustChangePassword: true,
            utcNow).Value;

        // Assert
        hasher.VerifyPassword(persistedUser, "Admin123!").Should().BeTrue();
        hasher.VerifyPassword(persistedUser, "WrongPassword!").Should().BeFalse();
        hasher.VerifyPassword(persistedUser, string.Empty).Should().BeFalse();
    }

    [Fact]
    public async Task LoginCommandHandler_WithValidCredentials_ShouldNormalizeEmailRecordLoginAndSave()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 12, 30, 0, TimeSpan.Zero));
        var userRepository = Substitute.For<IUserRepository>();
        var passwordHasher = Substitute.For<IPasswordHasherService>();
        var unitOfWork = Substitute.For<IUnitOfWork>();

        var user = AppUser.Create(
            "admin@profitics.local",
            "Administrator",
            "stored-hash",
            UserRole.Admin,
            mustChangePassword: true,
            fakeTime.GetUtcNow().UtcDateTime.AddDays(-1)).Value;

        userRepository.GetByEmailAsync("admin@profitics.local", Arg.Any<CancellationToken>()).Returns(user);
        passwordHasher.VerifyPassword(user, "Admin123!").Returns(true);

        var sut = new LoginCommandHandler(userRepository, passwordHasher, unitOfWork, fakeTime);

        // Act
        var result = await sut.HandleAsync(new LoginCommand("  ADMIN@Profitics.Local ", "Admin123!"));

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.UserId.Should().Be(user.Id);
        result.Value.Email.Should().Be("admin@profitics.local");
        result.Value.Role.Should().Be(UserRole.Admin);
        result.Value.MustChangePassword.Should().BeTrue();
        user.LastLoginAtUtc.Should().Be(fakeTime.GetUtcNow().UtcDateTime);

        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoginCommandHandler_WithWrongPasswordOrInactiveUser_ShouldFailWithoutSaving()
    {
        // Arrange
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 12, 30, 0, TimeSpan.Zero));
        var userRepository = Substitute.For<IUserRepository>();
        var passwordHasher = Substitute.For<IPasswordHasherService>();
        var unitOfWork = Substitute.For<IUnitOfWork>();

        var user = AppUser.Create(
            "admin@profitics.local",
            "Administrator",
            "stored-hash",
            UserRole.Admin,
            mustChangePassword: true,
            fakeTime.GetUtcNow().UtcDateTime).Value;

        userRepository.GetByEmailAsync("admin@profitics.local", Arg.Any<CancellationToken>()).Returns(user);
        passwordHasher.VerifyPassword(user, "BadPassword").Returns(false);

        var sut = new LoginCommandHandler(userRepository, passwordHasher, unitOfWork, fakeTime);

        // Act 1: wrong password
        var wrongPasswordResult = await sut.HandleAsync(new LoginCommand("admin@profitics.local", "BadPassword"));

        // Assert 1
        wrongPasswordResult.IsFailure.Should().BeTrue();
        wrongPasswordResult.Error.Code.Should().Be(DomainErrors.Auth.InvalidCredentials.Code);

        // Act 2: inactive user
        user.SetActive(false);
        var inactiveResult = await sut.HandleAsync(new LoginCommand("admin@profitics.local", "Admin123!"));

        // Assert 2
        inactiveResult.IsFailure.Should().BeTrue();
        inactiveResult.Error.Code.Should().Be(DomainErrors.Auth.UserInactive.Code);

        await unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ChangePasswordCommandHandler_ShouldValidateStrengthVerifyCurrentPasswordAndUpdateHash()
    {
        // Arrange
        var userRepository = Substitute.For<IUserRepository>();
        var passwordHasher = Substitute.For<IPasswordHasherService>();
        var unitOfWork = Substitute.For<IUnitOfWork>();

        var user = AppUser.Create(
            "admin@profitics.local",
            "Administrator",
            "old-hash",
            UserRole.Admin,
            mustChangePassword: true,
            new DateTime(2026, 10, 15, 10, 0, 0, DateTimeKind.Utc)).Value;

        userRepository.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        passwordHasher.VerifyPassword(user, "OldPass123!").Returns(true);
        passwordHasher.VerifyPassword(user, "WrongOld").Returns(false);
        passwordHasher.HashPassword(user, "NewStrongPass123!").Returns("new-hash");

        var sut = new ChangePasswordCommandHandler(userRepository, passwordHasher, unitOfWork);

        // Act 1: weak new password
        var weakResult = await sut.HandleAsync(new ChangePasswordCommand(user.Id, "OldPass123!", "short"));
        weakResult.IsFailure.Should().BeTrue();
        weakResult.Error.Code.Should().Be(DomainErrors.Auth.WeakPassword.Code);

        // Act 2: wrong current password
        var wrongCurrentResult = await sut.HandleAsync(new ChangePasswordCommand(user.Id, "WrongOld", "NewStrongPass123!"));
        wrongCurrentResult.IsFailure.Should().BeTrue();
        wrongCurrentResult.Error.Code.Should().Be(DomainErrors.Auth.InvalidCurrentPassword.Code);

        // Act 3: valid change
        var successResult = await sut.HandleAsync(new ChangePasswordCommand(user.Id, "OldPass123!", "NewStrongPass123!"));

        // Assert
        successResult.IsSuccess.Should().BeTrue();
        user.PasswordHash.Should().Be("new-hash");
        user.MustChangePassword.Should().BeFalse();
        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }
}
