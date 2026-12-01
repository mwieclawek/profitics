using System.Collections.Concurrent;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Common;
using Microsoft.Extensions.Logging;

namespace Profitics.Infrastructure.Storage;

/// <summary>
/// Azure Blob Storage / Azurite implementation of <see cref="IBlobStorageService"/> with cached container initialization.
/// </summary>
public sealed class AzuriteBlobStorageService : IBlobStorageService, IDisposable
{
    private readonly BlobServiceClient _blobServiceClient;
    private readonly ILogger<AzuriteBlobStorageService> _logger;
    private readonly ConcurrentDictionary<string, bool> _ensuredContainers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _containerLocks = new(StringComparer.Ordinal);

    public AzuriteBlobStorageService(
        BlobServiceClient blobServiceClient,
        ILogger<AzuriteBlobStorageService> logger)
    {
        _blobServiceClient = blobServiceClient;
        _logger = logger;
    }

    public async Task<Result<string>> UploadAsync(
        string containerName,
        string blobPath,
        byte[] content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(containerName) || string.IsNullOrWhiteSpace(blobPath))
        {
            return DomainErrors.Storage.UploadFailed("Container name and blob path are required.");
        }

        if (content is null)
        {
            return DomainErrors.Storage.UploadFailed("Upload content cannot be null.");
        }

        var normalizedContainer = containerName.Trim();
        var normalizedPath = NormalizeBlobPath(normalizedContainer, blobPath);

        try
        {
            var containerClient = await EnsureContainerExistsAsync(normalizedContainer, cancellationToken);
            var blobClient = containerClient.GetBlobClient(normalizedPath);

            using var stream = new MemoryStream(content, writable: false);
            var options = new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders
                {
                    ContentType = string.IsNullOrWhiteSpace(contentType)
                        ? "application/octet-stream"
                        : contentType.Trim()
                }
            };

            await blobClient.UploadAsync(stream, options, cancellationToken);

            var storedPath = blobClient.Uri?.ToString() ?? normalizedPath;
            _logger.LogDebug(
                "Uploaded {ByteCount} bytes to container '{Container}' at '{BlobPath}'.",
                content.Length,
                normalizedContainer,
                normalizedPath);

            return Result.Success(storedPath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to upload blob '{BlobPath}' to container '{Container}'.",
                normalizedPath,
                normalizedContainer);

            return DomainErrors.Storage.UploadFailed(ex.Message);
        }
    }

    public async Task<Result<byte[]>> DownloadAsync(
        string containerName,
        string blobPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(containerName) || string.IsNullOrWhiteSpace(blobPath))
        {
            return DomainErrors.Storage.UploadFailed("Container name and blob path are required.");
        }

        var normalizedContainer = containerName.Trim();
        var normalizedPath = NormalizeBlobPath(normalizedContainer, blobPath);

        try
        {
            var containerClient = await EnsureContainerExistsAsync(normalizedContainer, cancellationToken);
            var blobClient = containerClient.GetBlobClient(normalizedPath);

            var response = await blobClient.DownloadContentAsync(cancellationToken);
            return Result.Success(response.Value.Content.ToArray());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to download blob '{BlobPath}' from container '{Container}'.",
                normalizedPath,
                normalizedContainer);

            return DomainErrors.Storage.UploadFailed(ex.Message);
        }
    }

    private async Task<BlobContainerClient> EnsureContainerExistsAsync(
        string containerName,
        CancellationToken cancellationToken)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(containerName);
        if (_ensuredContainers.ContainsKey(containerName))
        {
            return containerClient;
        }

        var containerLock = _containerLocks.GetOrAdd(containerName, _ => new SemaphoreSlim(1, 1));
        await containerLock.WaitAsync(cancellationToken);
        try
        {
            if (!_ensuredContainers.ContainsKey(containerName))
            {
                await containerClient.CreateIfNotExistsAsync(
                    PublicAccessType.None,
                    metadata: null,
                    cancellationToken: cancellationToken);

                _ensuredContainers.TryAdd(containerName, true);
            }
        }
        finally
        {
            containerLock.Release();
        }

        return containerClient;
    }

    private static string NormalizeBlobPath(string containerName, string blobPath)
    {
        if (Uri.TryCreate(blobPath, UriKind.Absolute, out var uri))
        {
            var containerSegment = $"/{containerName.Trim('/')}/";
            var idx = uri.AbsolutePath.IndexOf(containerSegment, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                return Uri.UnescapeDataString(uri.AbsolutePath[(idx + containerSegment.Length)..]).TrimStart('/');
            }
        }

        return blobPath.TrimStart('/');
    }

    public void Dispose()
    {
        foreach (var semaphore in _containerLocks.Values)
        {
            semaphore.Dispose();
        }
    }
}
