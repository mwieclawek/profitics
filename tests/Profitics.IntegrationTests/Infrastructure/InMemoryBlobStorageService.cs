using System.Collections.Concurrent;
using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Common;

namespace Profitics.IntegrationTests.Infrastructure;

/// <summary>
/// Thread-safe in-memory blob double used in MS SQL integration tests so tests stay fast
/// and focused on real SQL Server behavior without requiring an external Azurite container.
/// </summary>
public sealed class InMemoryBlobStorageService : IBlobStorageService
{
    private readonly ConcurrentDictionary<string, byte[]> _blobs = new(StringComparer.Ordinal);

    public int Count => _blobs.Count;

    public bool ContainsBlob(string containerName, string blobPath) =>
        _blobs.ContainsKey(BuildKey(containerName, blobPath));

    public void Clear() => _blobs.Clear();

    public Task<Result<string>> UploadAsync(
        string containerName,
        string blobPath,
        byte[] content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        var key = BuildKey(containerName, blobPath);
        _blobs[key] = content.ToArray();
        return Task.FromResult(Result.Success(key));
    }

    public Task<Result<byte[]>> DownloadAsync(
        string containerName,
        string blobPath,
        CancellationToken cancellationToken = default)
    {
        var key = BuildKey(containerName, blobPath);
        if (_blobs.TryGetValue(key, out var bytes))
        {
            return Task.FromResult(Result.Success(bytes.ToArray()));
        }

        return Task.FromResult(Result.Failure<byte[]>(
            DomainErrors.Storage.UploadFailed($"Blob '{key}' was not found in memory.")));
    }

    private static string BuildKey(string containerName, string blobPath) =>
        $"{containerName.Trim().ToLowerInvariant()}/{blobPath.TrimStart('/')}";
}
