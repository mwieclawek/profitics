using System.Text;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using FluentAssertions;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Common;
using Profitics.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Profitics.UnitTests.Storage;

public sealed class AzuriteBlobStorageServiceTests
{
    [Fact]
    public async Task UploadAsync_MultipleUploadsToSameContainer_CreatesContainerOnceAndReturnsPath()
    {
        var blobServiceClient = Substitute.For<BlobServiceClient>();
        var containerClient = Substitute.For<BlobContainerClient>();
        var blobClient1 = Substitute.For<BlobClient>();
        var blobClient2 = Substitute.For<BlobClient>();

        blobServiceClient.GetBlobContainerClient(BlobContainers.RawInvoices).Returns(containerClient);
        containerClient.CreateIfNotExistsAsync(PublicAccessType.None, null, Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(
                BlobsModelFactory.BlobContainerInfo(new ETag("etag"), DateTimeOffset.UtcNow),
                Substitute.For<Response>()));

        containerClient.GetBlobClient("2026/10/hash1.xml").Returns(blobClient1);
        containerClient.GetBlobClient("2026/10/hash2.xml").Returns(blobClient2);

        blobClient1.UploadAsync(Arg.Any<Stream>(), Arg.Any<BlobUploadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(
                BlobsModelFactory.BlobContentInfo(new ETag("etag1"), DateTimeOffset.UtcNow, Array.Empty<byte>(), "1", 1L),
                Substitute.For<Response>()));
        blobClient2.UploadAsync(Arg.Any<Stream>(), Arg.Any<BlobUploadOptions>(), Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(
                BlobsModelFactory.BlobContentInfo(new ETag("etag2"), DateTimeOffset.UtcNow, Array.Empty<byte>(), "1", 2L),
                Substitute.For<Response>()));

        using var sut = new AzuriteBlobStorageService(blobServiceClient, NullLogger<AzuriteBlobStorageService>.Instance);

        var first = await sut.UploadAsync(BlobContainers.RawInvoices, "/2026/10/hash1.xml", "<Faktura/>"u8.ToArray(), "application/xml");
        var second = await sut.UploadAsync(BlobContainers.RawInvoices, "2026/10/hash2.xml", "<Faktura/>"u8.ToArray(), "application/xml");

        first.IsSuccess.Should().BeTrue();
        first.Value.Should().Be("2026/10/hash1.xml");
        second.IsSuccess.Should().BeTrue();
        second.Value.Should().Be("2026/10/hash2.xml");

        await containerClient.Received(1).CreateIfNotExistsAsync(
            PublicAccessType.None,
            null,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DownloadAsync_ExistingBlob_ReturnsPayloadBytes()
    {
        var expectedBytes = Encoding.UTF8.GetBytes("<Faktura>ok</Faktura>");
        var blobServiceClient = Substitute.For<BlobServiceClient>();
        var containerClient = Substitute.For<BlobContainerClient>();
        var blobClient = Substitute.For<BlobClient>();

        blobServiceClient.GetBlobContainerClient(BlobContainers.RawInvoices).Returns(containerClient);
        containerClient.CreateIfNotExistsAsync(PublicAccessType.None, null, Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(
                BlobsModelFactory.BlobContainerInfo(new ETag("etag"), DateTimeOffset.UtcNow),
                Substitute.For<Response>()));
        containerClient.GetBlobClient("2026/10/hash1.xml").Returns(blobClient);

        blobClient.DownloadContentAsync(Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(
                BlobsModelFactory.BlobDownloadResult(BinaryData.FromBytes(expectedBytes), default!),
                Substitute.For<Response>()));

        using var sut = new AzuriteBlobStorageService(blobServiceClient, NullLogger<AzuriteBlobStorageService>.Instance);

        var result = await sut.DownloadAsync(BlobContainers.RawInvoices, "2026/10/hash1.xml");

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Equal(expectedBytes);
    }

    [Fact]
    public async Task UploadAsync_WhenStorageThrowsRequestFailedException_ReturnsUploadFailedError()
    {
        var blobServiceClient = Substitute.For<BlobServiceClient>();
        var containerClient = Substitute.For<BlobContainerClient>();
        var blobClient = Substitute.For<BlobClient>();

        blobServiceClient.GetBlobContainerClient(BlobContainers.RawInvoices).Returns(containerClient);
        containerClient.CreateIfNotExistsAsync(PublicAccessType.None, null, Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(
                BlobsModelFactory.BlobContainerInfo(new ETag("etag"), DateTimeOffset.UtcNow),
                Substitute.For<Response>()));
        containerClient.GetBlobClient("2026/10/fail.xml").Returns(blobClient);

        blobClient.UploadAsync(Arg.Any<Stream>(), Arg.Any<BlobUploadOptions>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new RequestFailedException(503, "Azurite unavailable"));

        using var sut = new AzuriteBlobStorageService(blobServiceClient, NullLogger<AzuriteBlobStorageService>.Instance);

        var result = await sut.UploadAsync(BlobContainers.RawInvoices, "2026/10/fail.xml", "<Faktura/>"u8.ToArray(), "application/xml");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Storage.UploadFailed");
        result.Error.Type.Should().Be(ErrorType.ExternalService);
    }
}
