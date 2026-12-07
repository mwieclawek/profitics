namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Configuration options for KSeF API 2.0 synchronization and XAdES certificate authentication.
/// </summary>
public sealed class KsefOptions
{
    public const string SectionName = "Ksef";

    /// <summary>
    /// Execution mode: "Local" (no external KSeF network calls) or "Http" (KSeF API 2.0 client).
    /// </summary>
    public string Mode { get; set; } = "Local";

    /// <summary>
    /// Base URL for KSeF API 2.0 (e.g., https://api-test.ksef.mf.gov.pl/api/v2).
    /// </summary>
    public string BaseUrl { get; set; } = "https://api-test.ksef.mf.gov.pl/api/v2";

    /// <summary>
    /// Buyer/Company 10-digit NIP used as authentication context in KSeF.
    /// </summary>
    public string ContextNip { get; set; } = string.Empty;

    /// <summary>
    /// Optional filesystem path to the PKCS#12 (.pfx/.p12) XAdES signing certificate.
    /// </summary>
    public string CertificatePath { get; set; } = string.Empty;

    /// <summary>
    /// Password protecting the PKCS#12 certificate file.
    /// </summary>
    public string CertificatePassword { get; set; } = string.Empty;

    /// <summary>
    /// Overlap window in minutes subtracted from the last KSeF sync cursor to avoid boundary misses.
    /// </summary>
    public int OverlapMinutes { get; set; } = 15;

    /// <summary>
    /// Maximum number of concurrent XML download requests per sync chunk (clamped 1..4, default 2).
    /// </summary>
    public int MaxConcurrentXmlDownloads { get; set; } = 2;

    /// <summary>
    /// Cron expression for the recurring Hangfire KSeF sync job.
    /// </summary>
    public string SyncCron { get; set; } = "*/15 * * * *";
}
