using Profitics.Domain.Common;
using Profitics.Domain.Enums;
using Profitics.Domain.ValueObjects;

namespace Profitics.Domain.Entities;

/// <summary>
/// Singleton database entity storing the active KSeF API 2.0 connection settings and encrypted secrets.
/// </summary>
public sealed class KsefConfiguration : Entity<int>
{
    public const int SingletonId = 1;

    private KsefConfiguration() { }

    private KsefConfiguration(
        int id,
        Nip companyNip,
        KsefEnvironment environment,
        KsefAuthMode authMode,
        string? encryptedToken,
        string? tokenLast4,
        string? certificateBlobPath,
        string? encryptedCertificatePassword,
        bool autoSyncEnabled,
        int syncIntervalMinutes,
        KsefConnectionStatus connectionStatus,
        DateTime updatedAtUtc)
    {
        Id = id;
        CompanyNip = companyNip;
        Environment = environment;
        AuthMode = authMode;
        EncryptedToken = encryptedToken;
        TokenLast4 = tokenLast4;
        CertificateBlobPath = certificateBlobPath;
        EncryptedCertificatePassword = encryptedCertificatePassword;
        AutoSyncEnabled = autoSyncEnabled;
        SyncIntervalMinutes = syncIntervalMinutes;
        ConnectionStatus = connectionStatus;
        UpdatedAtUtc = updatedAtUtc;
    }

    public Nip CompanyNip { get; private set; } = default!;

    public KsefEnvironment Environment { get; private set; }

    public KsefAuthMode AuthMode { get; private set; }

    public string? EncryptedToken { get; private set; }

    public string? TokenLast4 { get; private set; }

    public string? CertificateBlobPath { get; private set; }

    public string? EncryptedCertificatePassword { get; private set; }

    public bool AutoSyncEnabled { get; private set; }

    public int SyncIntervalMinutes { get; private set; }

    public KsefConnectionStatus ConnectionStatus { get; private set; }

    public DateTime? LastConnectionTestAtUtc { get; private set; }

    public string? LastErrorMessage { get; private set; }

    public DateTime? LastSyncedKsefTimestampUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public static Result<KsefConfiguration> Create(
        string? rawCompanyNip,
        KsefEnvironment environment,
        KsefAuthMode authMode,
        string? encryptedToken,
        string? tokenLast4,
        string? certificateBlobPath,
        string? encryptedCertificatePassword,
        bool autoSyncEnabled,
        int syncIntervalMinutes,
        DateTime utcNow)
    {
        var nipResult = Nip.Create(rawCompanyNip);
        if (nipResult.IsFailure)
        {
            return nipResult.Error;
        }

        if (syncIntervalMinutes is < 5 or > 1440)
        {
            return new Error(
                "KsefConfig.InvalidSyncInterval",
                "Sync interval must be between 5 and 1440 minutes.",
                ErrorType.Validation);
        }

        var initialStatus = HasCredentials(authMode, encryptedToken, certificateBlobPath)
            ? KsefConnectionStatus.Error
            : KsefConnectionStatus.NotConfigured;

        return new KsefConfiguration(
            SingletonId,
            nipResult.Value,
            environment,
            authMode,
            encryptedToken,
            tokenLast4,
            certificateBlobPath,
            encryptedCertificatePassword,
            autoSyncEnabled,
            syncIntervalMinutes,
            initialStatus,
            utcNow);
    }

    public Result Update(
        string? rawCompanyNip,
        KsefEnvironment environment,
        KsefAuthMode authMode,
        string? encryptedToken,
        string? tokenLast4,
        string? certificateBlobPath,
        string? encryptedCertificatePassword,
        bool autoSyncEnabled,
        int syncIntervalMinutes,
        DateTime utcNow)
    {
        var nipResult = Nip.Create(rawCompanyNip);
        if (nipResult.IsFailure)
        {
            return nipResult.Error;
        }

        if (syncIntervalMinutes is < 5 or > 1440)
        {
            return new Error(
                "KsefConfig.InvalidSyncInterval",
                "Sync interval must be between 5 and 1440 minutes.",
                ErrorType.Validation);
        }

        CompanyNip = nipResult.Value;
        Environment = environment;
        AuthMode = authMode;
        EncryptedToken = encryptedToken;
        TokenLast4 = tokenLast4;
        CertificateBlobPath = certificateBlobPath;
        EncryptedCertificatePassword = encryptedCertificatePassword;
        AutoSyncEnabled = autoSyncEnabled;
        SyncIntervalMinutes = syncIntervalMinutes;
        UpdatedAtUtc = utcNow;

        if (!HasCredentials(authMode, encryptedToken, certificateBlobPath))
        {
            ConnectionStatus = KsefConnectionStatus.NotConfigured;
            LastErrorMessage = null;
        }
        else if (ConnectionStatus == KsefConnectionStatus.NotConfigured)
        {
            ConnectionStatus = KsefConnectionStatus.Error;
        }

        return Result.Success();
    }

    public void MarkConnected(DateTime utcNow)
    {
        ConnectionStatus = KsefConnectionStatus.Connected;
        LastConnectionTestAtUtc = utcNow;
        LastErrorMessage = null;
        UpdatedAtUtc = utcNow;
    }

    public void MarkError(string? errorMessage, DateTime utcNow)
    {
        ConnectionStatus = KsefConnectionStatus.Error;
        LastConnectionTestAtUtc = utcNow;
        LastErrorMessage = string.IsNullOrWhiteSpace(errorMessage)
            ? "Connection test failed."
            : (errorMessage.Trim().Length > 1000 ? errorMessage.Trim()[..1000] : errorMessage.Trim());
        UpdatedAtUtc = utcNow;
    }

    /// <summary>
    /// Monotonically advances the persistent KSeF acceptance timestamp cursor.
    /// Historical backfills or out-of-order windows never move the cursor backwards.
    /// </summary>
    public void AdvanceSyncCursor(DateTime candidateKsefTimestampUtc, DateTime utcNow)
    {
        var normalizedCandidate = PolishTimeHelper.EnsureUtc(candidateKsefTimestampUtc);
        var current = LastSyncedKsefTimestampUtc.HasValue
            ? PolishTimeHelper.EnsureUtc(LastSyncedKsefTimestampUtc.Value)
            : (DateTime?)null;

        if (current is null || normalizedCandidate > current.Value)
        {
            LastSyncedKsefTimestampUtc = normalizedCandidate;
            UpdatedAtUtc = PolishTimeHelper.EnsureUtc(utcNow);
        }
    }

    public bool HasStoredCredentials() => HasCredentials(AuthMode, EncryptedToken, CertificateBlobPath);

    public string GetBaseUrl() => Environment switch
    {
        KsefEnvironment.Test => "https://api-test.ksef.mf.gov.pl/api/v2",
        KsefEnvironment.Demo => "https://api-demo.ksef.mf.gov.pl/api/v2",
        KsefEnvironment.Production => "https://api.ksef.mf.gov.pl/api/v2",
        _ => "https://api-test.ksef.mf.gov.pl/api/v2"
    };

    private static bool HasCredentials(KsefAuthMode authMode, string? encryptedToken, string? certificateBlobPath) =>
        authMode switch
        {
            KsefAuthMode.Token => !string.IsNullOrWhiteSpace(encryptedToken),
            KsefAuthMode.XadesCertificate => !string.IsNullOrWhiteSpace(certificateBlobPath),
            _ => false
        };
}
