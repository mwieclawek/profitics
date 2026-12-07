namespace Profitics.Infrastructure.Storage;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>
    /// Supported values: "Azurite" (default for Docker/cloud) or "LocalFileSystem" (desktop/local).
    /// </summary>
    public string Provider { get; set; } = "Azurite";

    /// <summary>
    /// Base directory for LocalFileSystem blob storage. Defaults to %LocalApplicationData%/Profitics/storage.
    /// </summary>
    public string? LocalBasePath { get; set; }
}
