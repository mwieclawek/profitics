using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Profitics.Application.Common.Interfaces;
using Profitics.Infrastructure.Storage;
using Xunit;

namespace Profitics.UnitTests.Storage;

public sealed class LocalFileSystemBlobStorageServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _storageBaseDir;
    private readonly LocalFileSystemBlobStorageService _sut;

    public LocalFileSystemBlobStorageServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"profitics-stor-test-{Guid.NewGuid():N}");
        _storageBaseDir = Path.Combine(_tempRoot, "storage");

        var options = Options.Create(new StorageOptions
        {
            Provider = "LocalFileSystem",
            LocalBasePath = _storageBaseDir
        });

        _sut = new LocalFileSystemBlobStorageService(options, NullLogger<LocalFileSystemBlobStorageService>.Instance);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors on temp directories
        }
    }

    [Fact]
    public async Task UploadAndDownload_ValidRelativePath_ShouldRoundtripExactBytes()
    {
        // Arrange - UT-STOR-01 (roundtrip)
        var payload = Encoding.UTF8.GetBytes("<Faktura><Numer>FV/2026/10/001</Numer></Faktura>");

        // Act
        var uploadResult = await _sut.UploadAsync(
            BlobContainers.RawInvoices,
            "2026/10/test.xml",
            payload,
            "application/xml");

        // Assert upload
        uploadResult.IsSuccess.Should().BeTrue();
        uploadResult.Value.Should().Be("raw-invoices/2026/10/test.xml");

        var expectedDiskPath = Path.Combine(_storageBaseDir, "raw-invoices", "2026", "10", "test.xml");
        File.Exists(expectedDiskPath).Should().BeTrue();

        // Act download (both relative and container-prefixed path)
        var downloadRelative = await _sut.DownloadAsync(BlobContainers.RawInvoices, "2026/10/test.xml");
        var downloadPrefixed = await _sut.DownloadAsync(BlobContainers.RawInvoices, uploadResult.Value);

        // Assert download
        downloadRelative.IsSuccess.Should().BeTrue();
        downloadRelative.Value.Should().Equal(payload);
        downloadPrefixed.IsSuccess.Should().BeTrue();
        downloadPrefixed.Value.Should().Equal(payload);
    }

    [Theory]
    [InlineData("../../evil.txt")]
    [InlineData(@"..\..\evil.txt")]
    [InlineData("/../../evil.txt")]
    [InlineData("../outside/secret.txt")]
    public async Task UploadAndDownload_PathTraversalAttempt_ShouldReturnFailureWithoutWritingOutsideBaseDirectory(
        string maliciousPath)
    {
        // Arrange - UT-STOR-01 (path-traversal guard)
        var payload = Encoding.UTF8.GetBytes("evil");
        var escapedFile = Path.Combine(_tempRoot, "evil.txt");

        // Act
        var uploadResult = await _sut.UploadAsync(
            BlobContainers.RawInvoices,
            maliciousPath,
            payload,
            "text/plain");

        var downloadResult = await _sut.DownloadAsync(
            BlobContainers.RawInvoices,
            maliciousPath);

        // Assert
        uploadResult.IsFailure.Should().BeTrue();
        uploadResult.Error.Code.Should().Be("Storage.UploadFailed");
        downloadResult.IsFailure.Should().BeTrue();
        downloadResult.Error.Code.Should().Be("Storage.UploadFailed");
        File.Exists(escapedFile).Should().BeFalse();
    }
}
