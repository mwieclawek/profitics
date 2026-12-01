using System.Security;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Xml;
using Profitics.Application.Common.Errors;
using Profitics.Domain.Common;

namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Builds and signs KSeF API 2.0 authentication challenge XML payloads using enveloped RSA-SHA256 XML signatures.
/// </summary>
public sealed class KsefXadesSigner
{
    public const string AuthTokenRequestNamespace = "http://ksef.mf.gov.pl/auth/token/2.0";

    /// <summary>
    /// Builds the KSeF API 2.0 AuthTokenRequest XML document for the given challenge and context NIP.
    /// </summary>
    public string BuildAuthTokenRequestXml(string challenge, string contextNip)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(challenge);
        ArgumentException.ThrowIfNullOrWhiteSpace(contextNip);

        var escapedChallenge = SecurityElement.Escape(challenge.Trim());
        var escapedNip = SecurityElement.Escape(contextNip.Trim());

        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <AuthTokenRequest xmlns="{AuthTokenRequestNamespace}">
              <Challenge>{escapedChallenge}</Challenge>
              <ContextIdentifier>
                <Nip>{escapedNip}</Nip>
              </ContextIdentifier>
              <SubjectIdentifierType>certificateSubject</SubjectIdentifierType>
            </AuthTokenRequest>
            """;
    }

    /// <summary>
    /// Applies an enveloped RSA-SHA256 signature to the provided XML string using the supplied X.509 certificate.
    /// </summary>
    public Result<string> SignXml(string unsignedXml, X509Certificate2 certificate)
    {
        if (string.IsNullOrWhiteSpace(unsignedXml))
        {
            return DomainErrors.KsefApi.SyncFailed("Cannot sign empty authentication XML payload.");
        }

        if (certificate is null)
        {
            return DomainErrors.KsefApi.SyncFailed("Signing certificate cannot be null.");
        }

        if (!certificate.HasPrivateKey)
        {
            return DomainErrors.KsefApi.SyncFailed("Signing certificate does not contain an accessible private key.");
        }

        using var rsa = certificate.GetRSAPrivateKey();
        if (rsa is null)
        {
            return DomainErrors.KsefApi.SyncFailed("Signing certificate must provide an RSA private key for RSA-SHA256 XAdES signing.");
        }

        try
        {
            var xmlDocument = new XmlDocument
            {
                PreserveWhitespace = true,
                XmlResolver = null
            };

            var readerSettings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024
            };

            using (var stringReader = new StringReader(unsignedXml))
            using (var xmlReader = XmlReader.Create(stringReader, readerSettings))
            {
                xmlDocument.Load(xmlReader);
            }

            if (xmlDocument.DocumentElement is null)
            {
                return DomainErrors.KsefApi.SyncFailed("Authentication XML document has no root element.");
            }

            var signedXml = new SignedXml(xmlDocument)
            {
                SigningKey = rsa
            };

            signedXml.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
            signedXml.SignedInfo.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;

            var reference = new Reference(string.Empty)
            {
                DigestMethod = SignedXml.XmlDsigSHA256Url
            };
            reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
            reference.AddTransform(new XmlDsigExcC14NTransform());
            signedXml.AddReference(reference);

            var keyInfo = new KeyInfo();
            keyInfo.AddClause(new KeyInfoX509Data(certificate));
            signedXml.KeyInfo = keyInfo;

            signedXml.ComputeSignature();
            var signatureElement = signedXml.GetXml();
            xmlDocument.DocumentElement.AppendChild(xmlDocument.ImportNode(signatureElement, deep: true));

            return Result.Success(xmlDocument.OuterXml);
        }
        catch (Exception ex)
        {
            return DomainErrors.KsefApi.SyncFailed($"Failed to sign KSeF challenge XML: {ex.Message}");
        }
    }

    /// <summary>
    /// Verifies an enveloped XML signature against the embedded or supplied X.509 certificate.
    /// </summary>
    public bool VerifySignature(string signedXmlPayload, X509Certificate2? certificate = null)
    {
        if (string.IsNullOrWhiteSpace(signedXmlPayload))
        {
            return false;
        }

        try
        {
            var xmlDocument = new XmlDocument
            {
                PreserveWhitespace = true,
                XmlResolver = null
            };

            var readerSettings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024
            };

            using (var stringReader = new StringReader(signedXmlPayload))
            using (var xmlReader = XmlReader.Create(stringReader, readerSettings))
            {
                xmlDocument.Load(xmlReader);
            }

            var signatureNodes = xmlDocument.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl);
            if (signatureNodes.Count != 1 || signatureNodes[0] is not XmlElement signatureElement)
            {
                return false;
            }

            var signedXml = new SignedXml(xmlDocument);
            signedXml.LoadXml(signatureElement);

            return certificate is not null
                ? signedXml.CheckSignature(certificate, verifySignatureOnly: true)
                : signedXml.CheckSignature();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Loads a PKCS#12 (.pfx/.p12) certificate configured via <see cref="KsefOptions"/>.
    /// </summary>
    public Result<X509Certificate2> LoadCertificate(KsefOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.CertificatePath))
        {
            return DomainErrors.KsefApi.SyncFailed("KSeF signing certificate path is not configured.");
        }

        if (!File.Exists(options.CertificatePath))
        {
            return DomainErrors.KsefApi.SyncFailed($"KSeF signing certificate file '{options.CertificatePath}' was not found.");
        }

        try
        {
            var certificate = new X509Certificate2(
                options.CertificatePath,
                options.CertificatePassword,
                X509KeyStorageFlags.DefaultKeySet);
            return Result.Success(certificate);
        }
        catch (Exception ex)
        {
            return DomainErrors.KsefApi.SyncFailed($"Failed to load KSeF certificate: {ex.Message}");
        }
    }
}
