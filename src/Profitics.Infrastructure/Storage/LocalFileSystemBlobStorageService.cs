using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Profitics.Infrastructure.Storage;

/// <summary>
/// Local disk implementation of <see cref="IBlobStorageService"/> for desktop and Azurite-free runs.
/// Enforces strict canonical path containment to prevent path-traversal attacks.
/// </summary>
public sealed class LocalFileSystemBlobStorageService : IBlobStorageService
{
    private readonly string _baseDirectory;
    private readonly ILogger<LocalFileSystemBlobStorageService> _logger;

    public LocalFileSystemBlobStorageService(
        IOptions<StorageOptions> options,
        ILogger<LocalFileSystemBlobStorageService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var configuredPath = options.Value.LocalBasePath;
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            configuredPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Profitics",
                "storage");
        }

        _baseDirectory = Path.GetFullPath(configuredPath);
        Directory.CreateDirectory(_baseDirectory);
    }

    public async Task<Result<string>> UploadAsync(
        string containerName,
        string blobPath,
        byte[] content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        if (content is null || content.Length == 0)
        {
            return DomainErrors.Storage.UploadFailed("Blob content cannot be empty.");
        }

        var pathResult = ResolveSafeFilePath(containerName, blobPath);
        if (pathResult.IsFailure)
        {
            return pathResult.Error;
        }

        try
        {
            var fullPath = pathResult.Value;
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllBytesAsync(fullPath, content, cancellationToken);
            var relativeReturnPath = $"{SanitizeSegment(containerName)}/{blobPath.TrimStart('/').Replace('\\', '/')}";
            return Result.Success(relativeReturnPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "LocalFileSystem upload failed for '{Container}/{BlobPath}'.", containerName, blobPath);
            return DomainErrors.Storage.UploadFailed(ex.Message);
        }
    }

    public async Task<Result<byte[]>> DownloadAsync(
        string containerName,
        string blobPath,
        CancellationToken cancellationToken = default)
    {
        var normalizedBlobPath = blobPath.TrimStart('/').Replace('\\', '/');
        var sanitizedContainer = SanitizeSegment(containerName);
        if (normalizedBlobPath.StartsWith($"{sanitizedContainer}/", StringComparison.OrdinalIgnoreCase))
        {
            normalizedBlobPath = normalizedBlobPath[(sanitizedContainer.Length + 1)..];
        }

        var pathResult = ResolveSafeFilePath(containerName, normalizedBlobPath);
        if (pathResult.IsFailure)
        {
            return pathResult.Error;
        }

        try
        {
            var fullPath = pathResult.Value;
            if (!File.Exists(fullPath))
            {
                return DomainErrors.Storage.UploadFailed($"Blob '{sanitizedContainer}/{normalizedBlobPath}' was not found.");
            }

            var bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken);
            return Result.Success(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "LocalFileSystem download failed for '{Container}/{BlobPath}'.", containerName, blobPath);
            return DomainErrors.Storage.UploadFailed(ex.Message);
        }
    }

    private Result<string> ResolveSafeFilePath(string containerName, string blobPath)
    {
        if (string.IsNullOrWhiteSpace(containerName) || string.IsNullOrWhiteSpace(blobPath))
        {
            return DomainErrors.Storage.UploadFailed("Container and blob path are required.");
        }

        var safeContainer = SanitizeSegment(containerName);
        var containerRoot = Path.GetFullPath(Path.Combine(_baseDirectory, safeContainer));
        if (!containerRoot.StartsWith(_baseDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return DomainErrors.Storage.UploadFailed("Invalid storage container path.");
        }

        var relativeNative = blobPath.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar);
        var candidatePath = Path.GetFullPath(Path.Combine(containerRoot, relativeNative));

        var containerPrefix = containerRoot.EndsWith(Path.DirectorySeparatorChar)
            ? containerRoot
            : containerRoot + Path.DirectorySeparatorChar;

        if (!candidatePath.StartsWith(containerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return DomainErrors.Storage.UploadFailed("Path traversal detected in blob path.");
        }

        return Result.Success(candidatePath);
    }

    private static string SanitizeSegment(string containerName) =>
        containerName.Trim().ToLowerInvariant().Replace("..", string.Empty, StringComparison.Ordinal);
}
