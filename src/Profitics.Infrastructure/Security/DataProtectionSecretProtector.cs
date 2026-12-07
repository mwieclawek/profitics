using Microsoft.AspNetCore.DataProtection;
using Profitics.Application.Common.Interfaces;

namespace Profitics.Infrastructure.Security;

/// <summary>
/// Encrypts and decrypts sensitive KSeF credentials at rest using ASP.NET Core Data Protection.
/// </summary>
public sealed class DataProtectionSecretProtector : ISecretProtector
{
    public const string ProtectorPurpose = "Profitics.KsefSecrets.v1";

    private readonly IDataProtector _protector;

    public DataProtectionSecretProtector(IDataProtectionProvider dataProtectionProvider)
    {
        ArgumentNullException.ThrowIfNull(dataProtectionProvider);
        _protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
    }

    public string Protect(string plaintext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintext);
        return _protector.Protect(plaintext);
    }

    public string Unprotect(string ciphertext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ciphertext);
        return _protector.Unprotect(ciphertext);
    }

    public string MaskSecret(string? plaintextOrLast4)
    {
        if (string.IsNullOrWhiteSpace(plaintextOrLast4))
        {
            return string.Empty;
        }

        var trimmed = plaintextOrLast4.Trim();
        if (trimmed.Length < 4)
        {
            return "****";
        }

        return $"****-{trimmed[^4..]}";
    }
}
