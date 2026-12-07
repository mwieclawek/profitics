using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Invoices.Import;
using Profitics.Application.KsefSettings;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.Security;
using Xunit;

namespace Profitics.UnitTests.Ksef;

public sealed class KsefConfigurationTests
{
    [Fact]
    public void DataProtectionSecretProtector_ShouldEncryptDecryptAndMaskSecret()
    {
        // Arrange - UT-KCFG-01
        var provider = new EphemeralDataProtectionProvider();
        var protector = new DataProtectionSecretProtector(provider);
        const string plaintext = "ksef-secret-token-a1b2";

        // Act
        var ciphertext = protector.Protect(plaintext);
        var decrypted = protector.Unprotect(ciphertext);

        // Assert
        ciphertext.Should().NotBeNullOrWhiteSpace();
        ciphertext.Should().NotBe(plaintext);
        decrypted.Should().Be(plaintext);

        protector.MaskSecret(plaintext).Should().Be("****-a1b2");
        protector.MaskSecret("9876").Should().Be("****-9876");
        protector.MaskSecret("ab").Should().Be("****");
        protector.MaskSecret(null).Should().BeEmpty();
    }

    [Fact]
    public void KsefConfiguration_ShouldValidateInputsAndTrackConnectionStatusTransitions()
    {
        // Arrange - UT-KCFG-02
        var utcNow = new DateTime(2026, 10, 15, 10, 0, 0, DateTimeKind.Utc);

        // Invalid NIP rejected
        var invalidNip = KsefConfiguration.Create(
            "12345",
            KsefEnvironment.Test,
            KsefAuthMode.Token,
            "enc-token",
            "a1b2",
            null,
            null,
            autoSyncEnabled: true,
            syncIntervalMinutes: 15,
            utcNow);

        invalidNip.IsFailure.Should().BeTrue();

        // Sync interval < 5 rejected
        var invalidInterval = KsefConfiguration.Create(
            "9990000089",
            KsefEnvironment.Test,
            KsefAuthMode.Token,
            "enc-token",
            "a1b2",
            null,
            null,
            autoSyncEnabled: true,
            syncIntervalMinutes: 4,
            utcNow);

        invalidInterval.IsFailure.Should().BeTrue();
        invalidInterval.Error.Code.Should().Be("KsefConfig.InvalidSyncInterval");

        // Valid configuration without credentials starts as NotConfigured
        var unconfigured = KsefConfiguration.Create(
            "9990000089",
            KsefEnvironment.Test,
            KsefAuthMode.Token,
            encryptedToken: null,
            tokenLast4: null,
            certificateBlobPath: null,
            encryptedCertificatePassword: null,
            autoSyncEnabled: false,
            syncIntervalMinutes: 15,
            utcNow);

        unconfigured.IsSuccess.Should().BeTrue();
        unconfigured.Value.ConnectionStatus.Should().Be(KsefConnectionStatus.NotConfigured);

        // Valid configuration with token
        var created = KsefConfiguration.Create(
            "PL 999-000-0089",
            KsefEnvironment.Demo,
            KsefAuthMode.Token,
            "enc-token",
            "a1b2",
            null,
            null,
            autoSyncEnabled: true,
            syncIntervalMinutes: 30,
            utcNow);

        created.IsSuccess.Should().BeTrue();
        var config = created.Value;
        config.CompanyNip.Value.Should().Be("9990000089");
        config.GetBaseUrl().Should().Be("https://api-demo.ksef.mf.gov.pl/api/v2");

        // MarkConnected
        var testedAt = utcNow.AddMinutes(5);
        config.MarkConnected(testedAt);
        config.ConnectionStatus.Should().Be(KsefConnectionStatus.Connected);
        config.LastConnectionTestAtUtc.Should().Be(testedAt);
        config.LastErrorMessage.Should().BeNull();

        // MarkError trims and truncates long errors
        var errAt = utcNow.AddMinutes(10);
        var longError = "  " + new string('x', 1200) + "  ";
        config.MarkError(longError, errAt);
        config.ConnectionStatus.Should().Be(KsefConnectionStatus.Error);
        config.LastConnectionTestAtUtc.Should().Be(errAt);
        config.LastErrorMessage.Should().NotBeNull();
        config.LastErrorMessage!.Length.Should().Be(1000);
    }

    [Fact]
    public async Task SaveKsefConfigurationCommandHandler_ShouldProtectTokenAndNeverReturnPlaintext()
    {
        // Arrange - UT-KCFG-03 (save)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 11, 0, 0, TimeSpan.Zero));
        var configRepo = Substitute.For<IKsefConfigurationRepository>();
        var protector = new DataProtectionSecretProtector(new EphemeralDataProtectionProvider());
        var blobStorage = Substitute.For<IBlobStorageService>();
        var unitOfWork = Substitute.For<IUnitOfWork>();

        configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns((KsefConfiguration?)null);

        KsefConfiguration? persisted = null;
        await configRepo.UpsertAsync(Arg.Do<KsefConfiguration>(c => persisted = c), Arg.Any<CancellationToken>());

        var sut = new SaveKsefConfigurationCommandHandler(
            configRepo,
            protector,
            blobStorage,
            unitOfWork,
            fakeTime,
            NullLogger<SaveKsefConfigurationCommandHandler>.Instance);

        const string secretToken = "secret-ksef-token-9876";

        // Act
        var result = await sut.HandleAsync(new SaveKsefConfigurationCommand(
            "9990000089",
            KsefEnvironment.Test,
            KsefAuthMode.Token,
            secretToken,
            CertificateBytes: null,
            CertificateFileName: null,
            CertificatePassword: null,
            AutoSyncEnabled: true,
            SyncIntervalMinutes: 15));

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.HasToken.Should().BeTrue();
        result.Value.MaskedToken.Should().Be("****-9876");
        result.Value.MaskedToken.Should().NotContain(secretToken);

        persisted.Should().NotBeNull();
        persisted!.EncryptedToken.Should().NotBeNullOrWhiteSpace();
        persisted.EncryptedToken.Should().NotBe(secretToken);
        protector.Unprotect(persisted.EncryptedToken!).Should().Be(secretToken);
        persisted.TokenLast4.Should().Be("9876");

        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SyncKsefInvoicesCommandHandler_WhenConfigMissingOrNotConfigured_ShouldReturnNotConfiguredWithoutHttpCall()
    {
        // Arrange - UT-KCFG-03 (sync guard)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero));
        var ksefClient = Substitute.For<IKsefClient>();
        var syncLogRepo = Substitute.For<IKsefSyncLogRepository>();
        var uploadHandler = Substitute.For<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var configRepo = Substitute.For<IKsefConfigurationRepository>();

        var sut = new SyncKsefInvoicesCommandHandler(
            ksefClient,
            syncLogRepo,
            uploadHandler,
            unitOfWork,
            fakeTime,
            NullLogger<SyncKsefInvoicesCommandHandler>.Instance,
            configRepo);

        // Case 1: missing DB configuration
        configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns((KsefConfiguration?)null);
        var missingResult = await sut.HandleAsync(new SyncKsefInvoicesCommand());

        missingResult.IsFailure.Should().BeTrue();
        missingResult.Error.Code.Should().Be(DomainErrors.KsefApi.NotConfigured.Code);

        // Case 2: DB configuration exists with ConnectionStatus.NotConfigured
        var notConfigured = KsefConfiguration.Create(
            "9990000089",
            KsefEnvironment.Test,
            KsefAuthMode.Token,
            encryptedToken: null,
            tokenLast4: null,
            certificateBlobPath: null,
            encryptedCertificatePassword: null,
            autoSyncEnabled: false,
            syncIntervalMinutes: 15,
            fakeTime.GetUtcNow().UtcDateTime).Value;

        configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(notConfigured);
        var notConfiguredResult = await sut.HandleAsync(new SyncKsefInvoicesCommand());

        notConfiguredResult.IsFailure.Should().BeTrue();
        notConfiguredResult.Error.Code.Should().Be(DomainErrors.KsefApi.NotConfigured.Code);

        await ksefClient.DidNotReceive().FetchIncomingInvoicesAsync(
            Arg.Any<DateTime>(),
            Arg.Any<DateTime>(),
            Arg.Any<CancellationToken>());
    }
}
