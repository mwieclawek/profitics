using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using Profitics.Infrastructure.Ksef;
using Xunit;

namespace Profitics.UnitTests.Ksef;

public sealed class KsefXadesSignerTests
{
    private readonly KsefXadesSigner _sut = new();

    [Fact]
    public void SignXml_WithEphemeralRsaCertificate_ProducesValidEnvelopedSignature()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=Profitics Test, SERIALNUMBER=TINPL-9990000089",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(30));

        var unsignedXml = _sut.BuildAuthTokenRequestXml("20261015-CHALLENGE-XYZ", "9990000089");

        var signResult = _sut.SignXml(unsignedXml, certificate);

        signResult.IsSuccess.Should().BeTrue();
        signResult.Value.Should().Contain("<Signature");
        signResult.Value.Should().Contain("20261015-CHALLENGE-XYZ");
        signResult.Value.Should().Contain("9990000089");
        _sut.VerifySignature(signResult.Value, certificate).Should().BeTrue();
        _sut.VerifySignature(signResult.Value).Should().BeTrue();
    }

    [Fact]
    public void SignXml_PublicKeyOnlyCertificate_ReturnsFailure()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=Profitics PublicOnly",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var fullCert = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(30));
        using var publicOnlyCert = new X509Certificate2(fullCert.Export(X509ContentType.Cert));

        var unsignedXml = _sut.BuildAuthTokenRequestXml("challenge-1", "9990000089");
        var result = _sut.SignXml(unsignedXml, publicOnlyCert);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("KsefApi.SyncFailed");
    }

    [Fact]
    public void VerifySignature_TamperedChallengePayload_ReturnsFalse()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=Profitics TamperTest",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(30));

        var unsignedXml = _sut.BuildAuthTokenRequestXml("challenge-original", "9990000089");
        var signResult = _sut.SignXml(unsignedXml, certificate);
        signResult.IsSuccess.Should().BeTrue();

        var tamperedXml = signResult.Value.Replace("challenge-original", "challenge-tampered", StringComparison.Ordinal);

        _sut.VerifySignature(tamperedXml, certificate).Should().BeFalse();
    }
}
