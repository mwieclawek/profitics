using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Application.Invoices.Import;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.Ksef;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Ksef;

public sealed class KsefHttpClientTests
{
    private const string SampleInvoiceXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <Faktura xmlns="http://crd.gov.pl/wzor/2023/06/29/12648/">
          <Naglowek>
            <KodFormularza kodSystemowy="FA (2)">FA</KodFormularza>
          </Naglowek>
          <Podmiot1>
            <DaneIdentyfikacyjne>
              <NIP>9990000014</NIP>
              <Nazwa>GastroHurt Sp. z o.o. - DEMO</Nazwa>
            </DaneIdentyfikacyjne>
          </Podmiot1>
          <Fa>
            <P_1>2026-10-15</P_1>
            <P_2>FV/KSEF/2026/1</P_2>
            <P_13_1>100.00</P_13_1>
            <P_14_1>23.00</P_14_1>
            <P_15>123.00</P_15>
            <FaWiersz>
              <NrWierszaFa>1</NrWierszaFa>
              <P_7>Filet z łososia</P_7>
              <P_11>100.00</P_11>
              <P_12>23</P_12>
            </FaWiersz>
          </Fa>
        </Faktura>
        """;

    [Fact]
    public async Task SyncKsefInvoices_WithPollyRetryAnd5MinOverlap_AuthenticatesQueriesSubject2AndDownloadsXml()
    {
        // UT-KSEF-09
        using var rsa = RSA.Create(2048);
        var certRequest = new CertificateRequest(
            "CN=Profitics KSeF Test, SERIALNUMBER=TINPL-9990000089",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var certificate = certRequest.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(30));

        const string ksefNumber = "9990000014-20261015-ABCDEF123456-01";
        var lastSyncUtc = new DateTime(2026, 10, 15, 10, 0, 0, DateTimeKind.Utc);
        var nowUtc = new DateTimeOffset(2026, 10, 15, 10, 15, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(nowUtc);

        var metadataAttempts = 0;
        var challengeRequestCount = 0;
        string? signedXadesRequestBody = null;
        string? capturedMetadataRequestBody = null;
        string? capturedDownloadAuthHeader = null;

        var handler = new StubHttpMessageHandler(async (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;

            if (path.EndsWith("/auth/challenge", StringComparison.Ordinal))
            {
                challengeRequestCount++;
                return JsonResponse(HttpStatusCode.OK, new
                {
                    challenge = "20261015-CR-TEST001",
                    timestamp = nowUtc.UtcDateTime
                });
            }

            if (path.EndsWith("/auth/xades-signature", StringComparison.Ordinal))
            {
                signedXadesRequestBody = await request.Content!.ReadAsStringAsync();
                return JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = new
                    {
                        token = "jwt-access-token-1",
                        validUntil = nowUtc.AddMinutes(15).UtcDateTime
                    },
                    refreshToken = new
                    {
                        token = "jwt-refresh-token-1",
                        validUntil = nowUtc.AddDays(7).UtcDateTime
                    }
                });
            }

            if (path.EndsWith("/invoices/query/metadata", StringComparison.Ordinal))
            {
                metadataAttempts++;
                capturedMetadataRequestBody = await request.Content!.ReadAsStringAsync();

                if (metadataAttempts <= 2)
                {
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                }

                return JsonResponse(HttpStatusCode.OK, new
                {
                    hasMore = false,
                    invoices = new[]
                    {
                        new
                        {
                            ksefNumber,
                            invoicingDate = "2026-10-15T10:05:00Z"
                        }
                    }
                });
            }

            if (path.EndsWith($"/invoices/ksef/{ksefNumber}", StringComparison.Ordinal))
            {
                capturedDownloadAuthHeader = request.Headers.Authorization?.ToString();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(SampleInvoiceXml, Encoding.UTF8, "application/xml")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var services = new ServiceCollection();
        services.AddHttpClient("KsefTest", client =>
        {
            client.BaseAddress = new Uri("https://api-test.ksef.mf.gov.pl/api/v2/");
        })
        .ConfigurePrimaryHttpMessageHandler(() => handler)
        .AddStandardResilienceHandler(options =>
        {
            options.Retry.Delay = TimeSpan.FromMilliseconds(5);
            options.Retry.UseJitter = false;
            options.Retry.MaxRetryAttempts = 3;
        });

        using var serviceProvider = services.BuildServiceProvider();
        var httpClientFactory = serviceProvider.GetRequiredService<IHttpClientFactory>();
        var resilienceHttpClient = httpClientFactory.CreateClient("KsefTest");

        var options = Options.Create(new KsefOptions
        {
            Mode = "Http",
            BaseUrl = "https://api-test.ksef.mf.gov.pl/api/v2",
            ContextNip = "9990000089",
            OverlapMinutes = 5
        });

        var signer = new KsefXadesSigner();
        using var tokenProvider = new KsefAuthTokenProvider(
            resilienceHttpClient,
            signer,
            options,
            timeProvider,
            NullLogger<KsefAuthTokenProvider>.Instance,
            certificate);

        var ksefClient = new KsefHttpClient(
            resilienceHttpClient,
            tokenProvider,
            NullLogger<KsefHttpClient>.Instance);

        var syncLogRepo = Substitute.For<IKsefSyncLogRepository>();
        syncLogRepo.GetLastSuccessfulSyncUtcAsync(Arg.Any<CancellationToken>()).Returns(lastSyncUtc);

        var uploadHandler = Substitute.For<ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto>>();
        uploadHandler.HandleAsync(Arg.Any<UploadInvoiceXmlCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new ImportInvoiceResultDto(
                Guid.NewGuid(),
                "FV/KSEF/2026/1",
                ksefNumber,
                new string('c', 64),
                CostCategory.KitchenId,
                "Kuchnia",
                CategorizationSource.SupplierNipRule,
                PaymentStatus.Unpaid,
                123.00m,
                "2026/10/ccc.xml")));

        var unitOfWork = Substitute.For<IUnitOfWork>();

        var syncHandler = new SyncKsefInvoicesCommandHandler(
            ksefClient,
            syncLogRepo,
            uploadHandler,
            unitOfWork,
            timeProvider,
            NullLogger<SyncKsefInvoicesCommandHandler>.Instance);

        var syncResult = await syncHandler.HandleAsync(new SyncKsefInvoicesCommand());

        syncResult.IsSuccess.Should().BeTrue();
        syncResult.Value.Status.Should().Be(SyncStatus.Succeeded);
        syncResult.Value.FetchedCount.Should().Be(1);
        syncResult.Value.ImportedCount.Should().Be(1);
        syncResult.Value.SkippedDuplicateCount.Should().Be(0);

        challengeRequestCount.Should().Be(1);
        metadataAttempts.Should().Be(3); // 2 x HTTP 503 + 1 x HTTP 200 via Polly retry
        capturedDownloadAuthHeader.Should().Be("Bearer jwt-access-token-1");

        signedXadesRequestBody.Should().NotBeNullOrWhiteSpace();
        signer.VerifySignature(signedXadesRequestBody!, certificate).Should().BeTrue();

        capturedMetadataRequestBody.Should().NotBeNullOrWhiteSpace();
        using var metadataDoc = JsonDocument.Parse(capturedMetadataRequestBody!);
        metadataDoc.RootElement.GetProperty("subjectType").GetString().Should().Be("Subject2");
        var dateRange = metadataDoc.RootElement.GetProperty("dateRange");
        dateRange.GetProperty("dateType").GetString().Should().Be("Invoicing");
        var sentSince = DateTime.Parse(dateRange.GetProperty("from").GetString()!).ToUniversalTime();
        sentSince.Should().Be(lastSyncUtc.AddMinutes(-5));

        await uploadHandler.Received(1).HandleAsync(
            Arg.Is<UploadInvoiceXmlCommand>(c =>
                c.ExplicitKsefNumber == ksefNumber
                && c.IngestionSource == IngestionSource.KsefApi
                && c.XmlBytes.Length > 0),
            Arg.Any<CancellationToken>());
        await syncLogRepo.Received(1).AddAsync(
            Arg.Is<KsefSyncLog>(log => log.Status == SyncStatus.Succeeded && log.ImportedCount == 1),
            Arg.Any<CancellationToken>());
        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AuthTokenProvider_CachesAccessTokenAndRefreshesBeforeExpiry()
    {
        using var rsa = RSA.Create(2048);
        var certRequest = new CertificateRequest(
            "CN=Profitics TokenCache Test",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var certificate = certRequest.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(30));

        var startTime = new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(startTime);

        var challengeCount = 0;
        var refreshCount = 0;
        string? refreshAuthHeader = null;

        var handler = new StubHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;

            if (path.EndsWith("/auth/challenge", StringComparison.Ordinal))
            {
                challengeCount++;
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { challenge = "CH-1" }));
            }

            if (path.EndsWith("/auth/xades-signature", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = new { token = "access-1", validUntil = startTime.AddMinutes(10).UtcDateTime },
                    refreshToken = new { token = "refresh-1", validUntil = startTime.AddDays(1).UtcDateTime }
                }));
            }

            if (path.EndsWith("/auth/token/refresh", StringComparison.Ordinal))
            {
                refreshCount++;
                refreshAuthHeader = request.Headers.Authorization?.ToString();
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = new { token = "access-2", validUntil = startTime.AddMinutes(25).UtcDateTime },
                    refreshToken = new { token = "refresh-2", validUntil = startTime.AddDays(2).UtcDateTime }
                }));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api-test.ksef.mf.gov.pl/api/v2/")
        };

        using var sut = new KsefAuthTokenProvider(
            httpClient,
            new KsefXadesSigner(),
            Options.Create(new KsefOptions { ContextNip = "9990000089" }),
            timeProvider,
            NullLogger<KsefAuthTokenProvider>.Instance,
            certificate);

        var first = await sut.GetAccessTokenAsync();
        var second = await sut.GetAccessTokenAsync();

        first.Value.Should().Be("access-1");
        second.Value.Should().Be("access-1");
        challengeCount.Should().Be(1);
        refreshCount.Should().Be(0);

        // Advance within the 60-second refresh buffer before access-1 expiry
        timeProvider.Advance(TimeSpan.FromMinutes(9).Add(TimeSpan.FromSeconds(10)));

        var third = await sut.GetAccessTokenAsync();

        third.IsSuccess.Should().BeTrue();
        third.Value.Should().Be("access-2");
        challengeCount.Should().Be(1);
        refreshCount.Should().Be(1);
        refreshAuthHeader.Should().Be("Bearer refresh-1");
    }

    [Fact]
    public async Task LocalKsefClient_ReturnsEmptyListWithoutThrowing()
    {
        var sut = new LocalKsefClient(NullLogger<LocalKsefClient>.Instance);

        var result = await sut.FetchIncomingInvoicesAsync(
            DateTime.UtcNow.AddDays(-1),
            DateTime.UtcNow);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEmpty();
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-02")]
    [Trait("Requirement", "REQ-KSEF-SYNC-05")]
    public async Task QueryInvoiceMetadataAsync_PaginatesAllPagesAndUsesInvoicingSubject2WithoutDownloadingXml()
    {
        // UT-SYNC-02
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=Profitics Pagination Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        var nowUtc = new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(nowUtc);
        var requestedPaths = new List<string>();
        var xmlDownloadCalls = 0;

        var handler = new StubHttpMessageHandler((request, _) =>
        {
            var pathAndQuery = request.RequestUri!.PathAndQuery;
            requestedPaths.Add(pathAndQuery);

            if (pathAndQuery.EndsWith("/auth/challenge", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { challenge = "CH-PAGE" }));
            }

            if (pathAndQuery.EndsWith("/auth/xades-signature", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = new { token = "jwt-page", validUntil = nowUtc.AddMinutes(15).UtcDateTime }
                }));
            }

            if (pathAndQuery.Contains("/invoices/query/metadata", StringComparison.Ordinal))
            {
                if (pathAndQuery.Contains("pageOffset=1", StringComparison.Ordinal))
                {
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                    {
                        hasMore = true,
                        invoices = new[] { new { ksefNumber = "9990000014-20261015-0002-01", permanentStorageDate = "2026-10-15T11:10:00Z" } }
                    }));
                }

                if (pathAndQuery.Contains("pageOffset=2", StringComparison.Ordinal))
                {
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                    {
                        hasMore = false,
                        invoices = new[] { new { ksefNumber = "9990000014-20261015-0003-01", invoicingDate = "2026-10-15T11:20:00Z" } }
                    }));
                }

                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    hasMore = true,
                    invoices = new[] { new { ksefNumber = "9990000014-20261015-0001-01", invoicingDate = "2026-10-15T11:00:00Z" } }
                }));
            }

            if (pathAndQuery.Contains("/invoices/ksef/", StringComparison.Ordinal))
            {
                xmlDownloadCalls++;
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api-test.ksef.mf.gov.pl/api/v2/") };
        using var tokenProvider = new KsefAuthTokenProvider(
            httpClient,
            new KsefXadesSigner(),
            Options.Create(new KsefOptions { ContextNip = "9990000089" }),
            timeProvider,
            NullLogger<KsefAuthTokenProvider>.Instance,
            certificate);

        var sut = new KsefHttpClient(httpClient, tokenProvider, NullLogger<KsefHttpClient>.Instance);
        var result = await sut.QueryInvoiceMetadataAsync(nowUtc.AddDays(-1).UtcDateTime, nowUtc.UtcDateTime);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(3);
        result.Value.Select(x => x.KsefNumber).Should().ContainInOrder(
            "9990000014-20261015-0001-01",
            "9990000014-20261015-0002-01",
            "9990000014-20261015-0003-01");
        xmlDownloadCalls.Should().Be(0);
        requestedPaths.Should().Contain(p => p.Contains("pageOffset=1&pageSize=100", StringComparison.Ordinal));
        requestedPaths.Should().Contain(p => p.Contains("pageOffset=2&pageSize=100", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-08")]
    public async Task QueryAndDownload_OnHttp429WithRetryAfter_HonorsDelayAndRetries()
    {
        // UT-SYNC-03
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=Profitics 429 Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        var nowUtc = new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(nowUtc);
        var downloadAttempts = 0;

        var handler = new StubHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/auth/challenge", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { challenge = "CH-429" }));
            }

            if (path.EndsWith("/auth/xades-signature", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = new { token = "jwt-429", validUntil = nowUtc.AddMinutes(15).UtcDateTime }
                }));
            }

            if (path.Contains("/invoices/ksef/", StringComparison.Ordinal))
            {
                downloadAttempts++;
                if (downloadAttempts == 1)
                {
                    var resp429 = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    resp429.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(150));
                    return Task.FromResult(resp429);
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(SampleInvoiceXml, Encoding.UTF8, "application/xml")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var services = new ServiceCollection();
        services.AddHttpClient("Ksef429Test", client =>
        {
            client.BaseAddress = new Uri("https://api-test.ksef.mf.gov.pl/api/v2/");
        })
        .ConfigurePrimaryHttpMessageHandler(() => handler)
        .AddStandardResilienceHandler(Profitics.Infrastructure.KsefStorageModuleExtensions.ConfigureKsefResilience);

        using var sp = services.BuildServiceProvider();
        var resilienceClient = sp.GetRequiredService<IHttpClientFactory>().CreateClient("Ksef429Test");

        using var tokenProvider = new KsefAuthTokenProvider(
            resilienceClient,
            new KsefXadesSigner(),
            Options.Create(new KsefOptions { ContextNip = "9990000089" }),
            timeProvider,
            NullLogger<KsefAuthTokenProvider>.Instance,
            certificate);

        var sut = new KsefHttpClient(resilienceClient, tokenProvider, NullLogger<KsefHttpClient>.Instance);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = await sut.DownloadInvoiceXmlAsync("9990000014-20261015-0001-01");
        sw.Stop();

        result.IsSuccess.Should().BeTrue();
        downloadAttempts.Should().Be(2);
        sw.ElapsedMilliseconds.Should().BeGreaterOrEqualTo(120);
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-03")]
    [Trait("Requirement", "REQ-KSEF-SYNC-09")]
    public async Task DynamicKsefClient_WithStoredTokenOrCertInErrorStatus_NeverFallsBackToLocalClient()
    {
        var utcNow = new DateTime(2026, 10, 15, 12, 0, 0, DateTimeKind.Utc);

        // Token config starts in ConnectionStatus.Error before TestConnection is clicked
        var tokenConfig = KsefConfiguration.Create(
            "9990000089",
            KsefEnvironment.Test,
            KsefAuthMode.Token,
            "encrypted-token",
            "1234",
            null,
            null,
            autoSyncEnabled: true,
            syncIntervalMinutes: 15,
            utcNow).Value;
        tokenConfig.ConnectionStatus.Should().Be(KsefConnectionStatus.Error);

        var configRepo = Substitute.For<IKsefConfigurationRepository>();
        configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(tokenConfig);

        // Stub HTTP client returning 401 Unauthorized to prove KsefHttpClient (not LocalKsefClient) is invoked
        var authFailHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        using var httpClient = new HttpClient(authFailHandler) { BaseAddress = new Uri("https://api-test.ksef.mf.gov.pl/api/v2/") };
        var secretProtector = Substitute.For<ISecretProtector>();
        secretProtector.Unprotect("encrypted-token").Returns("plain-token");

        using var tokenProvider = new KsefAuthTokenProvider(
            httpClient,
            new KsefXadesSigner(),
            Options.Create(new KsefOptions { Mode = "Local", ContextNip = "9990000089" }),
            new FakeTimeProvider(utcNow),
            NullLogger<KsefAuthTokenProvider>.Instance);

        var ksefHttp = new KsefHttpClient(httpClient, tokenProvider, NullLogger<KsefHttpClient>.Instance);
        var localKsef = new LocalKsefClient(NullLogger<LocalKsefClient>.Instance);
        var sut = new DynamicKsefClient(
            configRepo,
            Options.Create(new KsefOptions { Mode = "Local" }),
            ksefHttp,
            localKsef);

        var tokenResult = await sut.QueryInvoiceMetadataAsync(utcNow.AddDays(-1), utcNow);
        tokenResult.IsFailure.Should().BeTrue("Token credentials in DB must route to KsefHttpClient even when Ksef:Mode=Local and ConnectionStatus=Error");
        tokenResult.Error.Code.Should().Be("KsefApi.AuthenticationFailed");

        // Verify XadesCertificate config in Error status also routes to KsefHttpClient
        var certConfig = KsefConfiguration.Create(
            "9990000089",
            KsefEnvironment.Test,
            KsefAuthMode.XadesCertificate,
            null,
            null,
            "ksef-cert.p12",
            "enc-pwd",
            autoSyncEnabled: true,
            syncIntervalMinutes: 15,
            utcNow).Value;
        configRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(certConfig);

        var certResult = await sut.QueryInvoiceMetadataAsync(utcNow.AddDays(-1), utcNow);
        certResult.IsFailure.Should().BeTrue("XadesCertificate credentials in DB must route to KsefHttpClient even when ConnectionStatus=Error");
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, object payload) =>
        new(statusCode)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _responder(request, cancellationToken);
    }
}
