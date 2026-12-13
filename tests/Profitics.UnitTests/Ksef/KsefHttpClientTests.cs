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
        dateRange.GetProperty("dateType").GetString().Should().Be("PermanentStorage");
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
        var services = new ServiceCollection();
        services.AddScoped(_ => configRepo);
        using var sp = services.BuildServiceProvider();

        var secretProtector = Substitute.For<ISecretProtector>();
        secretProtector.Unprotect("encrypted-token").Returns("plain-token");
        var blobStorage = Substitute.For<IBlobStorageService>();
        var httpFactory = Substitute.For<IHttpClientFactory>();
        httpFactory.CreateClient(KsefAuthTokenProvider.HttpClientName).Returns(httpClient);

        using var tokenProvider = new KsefAuthTokenProvider(
            httpFactory,
            new KsefXadesSigner(),
            Options.Create(new KsefOptions { Mode = "Local", ContextNip = "9990000089" }),
            new FakeTimeProvider(utcNow),
            NullLogger<KsefAuthTokenProvider>.Instance,
            sp.GetRequiredService<IServiceScopeFactory>(),
            blobStorage,
            secretProtector);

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

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-01")]
    public async Task UT_KSEF_FIX_01_DynamicKsefClient_ConcurrentXmlDownloads_SerializesAndCachesConfigResolution()
    {
        var utcNow = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
        var tokenConfig = KsefConfiguration.Create(
            "9990000089",
            KsefEnvironment.Production,
            KsefAuthMode.Token,
            "encrypted-token",
            "1234",
            null,
            null,
            autoSyncEnabled: true,
            syncIntervalMinutes: 15,
            utcNow).Value;
        tokenConfig.MarkConnected(utcNow);

        var activeDbReads = 0;
        var maxConcurrentDbReads = 0;
        var totalDbReads = 0;

        var dynamicConfigRepo = Substitute.For<IKsefConfigurationRepository>();
#pragma warning disable CS8620
        dynamicConfigRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            var concurrent = Interlocked.Increment(ref activeDbReads);
            Interlocked.Increment(ref totalDbReads);
            if (concurrent > maxConcurrentDbReads)
            {
                maxConcurrentDbReads = concurrent;
            }

            await Task.Delay(30);
            Interlocked.Decrement(ref activeDbReads);
            return tokenConfig;
        });
#pragma warning restore CS8620

        var tokenProviderConfigRepo = Substitute.For<IKsefConfigurationRepository>();
        tokenProviderConfigRepo.GetAsync(Arg.Any<CancellationToken>()).Returns(tokenConfig);

        var handler = new StubHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/auth/challenge", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { challenge = "CH-CONC" }));
            }

            if (path.EndsWith("/auth/ksef-token", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    authenticationToken = new { token = "auth-tok", validUntil = utcNow.AddMinutes(5) },
                    referenceNumber = "REF-CONC"
                }));
            }

            if (path.EndsWith("/auth/token/redeem", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = new { token = "jwt-conc", validUntil = utcNow.AddMinutes(15) },
                    refreshToken = new { token = "ref-conc", validUntil = utcNow.AddHours(1) }
                }));
            }

            if (path.Contains("/invoices/ksef/", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(SampleInvoiceXml, Encoding.UTF8, "application/xml")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.ksef.mf.gov.pl/api/v2/") };
        var httpFactory = Substitute.For<IHttpClientFactory>();
        httpFactory.CreateClient(KsefAuthTokenProvider.HttpClientName).Returns(httpClient);
        var secretProtector = Substitute.For<ISecretProtector>();
        secretProtector.Unprotect("encrypted-token").Returns("plain-token");

        var services = new ServiceCollection();
        services.AddScoped(_ => tokenProviderConfigRepo);
        using var sp = services.BuildServiceProvider();

        using var tokenProvider = new KsefAuthTokenProvider(
            httpFactory,
            new KsefXadesSigner(),
            Options.Create(new KsefOptions { Mode = "Http", ContextNip = "9990000089" }),
            new FakeTimeProvider(new DateTimeOffset(utcNow, TimeSpan.Zero)),
            NullLogger<KsefAuthTokenProvider>.Instance,
            sp.GetRequiredService<IServiceScopeFactory>(),
            Substitute.For<IBlobStorageService>(),
            secretProtector);

        var ksefHttp = new KsefHttpClient(httpClient, tokenProvider, NullLogger<KsefHttpClient>.Instance);
        var localKsef = new LocalKsefClient(NullLogger<LocalKsefClient>.Instance);
        using var sut = new DynamicKsefClient(
            dynamicConfigRepo,
            Options.Create(new KsefOptions()),
            ksefHttp,
            localKsef,
            NullLogger<DynamicKsefClient>.Instance);

        var downloads = await Task.WhenAll(
            sut.DownloadInvoiceXmlAsync("9990000014-20261201-0001-01"),
            sut.DownloadInvoiceXmlAsync("9990000014-20261201-0002-01"),
            sut.DownloadInvoiceXmlAsync("9990000014-20261201-0003-01"),
            sut.DownloadInvoiceXmlAsync("9990000014-20261201-0004-01"));

        downloads.Should().OnlyContain(r => r.IsSuccess);
        maxConcurrentDbReads.Should().Be(1);
        totalDbReads.Should().Be(1, "DynamicKsefClient resolves configuration once per scope");
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-06")]
    public async Task UT_KSEF_FIX_07_QueryInvoiceMetadataAsync_SupportsPermanentStorageDefaultAndInvoicingOverrideWithRealJsonAndHeartbeats()
    {
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=Profitics V2 Contract Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        var nowUtc = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(nowUtc);
        var capturedDateTypes = new List<string?>();
        var attemptCount429 = 0;

        var handler = new StubHttpMessageHandler(async (request, _) =>
        {
            var path = request.RequestUri!.PathAndQuery;
            if (path.EndsWith("/auth/challenge", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, new { challenge = "CH-V2" });
            }

            if (path.EndsWith("/auth/xades-signature", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = new { token = "jwt-v2", validUntil = nowUtc.AddMinutes(15).UtcDateTime }
                });
            }

            if (path.Contains("/invoices/query/metadata", StringComparison.Ordinal))
            {
                var body = await request.Content!.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                capturedDateTypes.Add(doc.RootElement.GetProperty("dateRange").GetProperty("dateType").GetString());

                attemptCount429++;
                if (attemptCount429 == 1)
                {
                    var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    rateLimited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(60));
                    return rateLimited;
                }

                return JsonResponse(HttpStatusCode.OK, new
                {
                    hasMore = false,
                    isTruncated = false,
                    invoiceMetadataList = new object[]
                    {
                        new { ksefNumber = "8992860074-20261114-4249A4000000-B6", permanentStorageDate = "2026-11-14T10:05:00+01:00" },
                        new { ksefNumber = "5251577627-20261116-3F7118800217-B1", invoicingDate = "2026-11-16T08:30:00Z" }
                    }
                });
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var services = new ServiceCollection();
        var builder = services.AddHttpClient("KsefContractTest", c => c.BaseAddress = new Uri("https://api-test.ksef.mf.gov.pl/api/v2/"));
        builder.ConfigurePrimaryHttpMessageHandler(() => handler);
        builder.AddStandardResilienceHandler(Profitics.Infrastructure.KsefStorageModuleExtensions.ConfigureKsefResilience);
        builder.AddHttpMessageHandler(() => new KsefRetryHeartbeatHandler());

        using var sp = services.BuildServiceProvider();
        var resilienceClient = sp.GetRequiredService<IHttpClientFactory>().CreateClient("KsefContractTest");

        using var tokenProvider = new KsefAuthTokenProvider(
            resilienceClient,
            new KsefXadesSigner(),
            Options.Create(new KsefOptions { ContextNip = "8982334355" }),
            timeProvider,
            NullLogger<KsefAuthTokenProvider>.Instance,
            certificate);

        var heartbeats = 0;
        using var heartbeatScope = KsefSyncHeartbeatContext.Push(_ =>
        {
            Interlocked.Increment(ref heartbeats);
            return Task.CompletedTask;
        });

        // Default QueryDateType = PermanentStorage
        var defaultClient = new KsefHttpClient(resilienceClient, tokenProvider, NullLogger<KsefHttpClient>.Instance);
        var defaultResult = await defaultClient.QueryInvoiceMetadataAsync(nowUtc.AddDays(-30).UtcDateTime, nowUtc.UtcDateTime);

        defaultResult.IsSuccess.Should().BeTrue();
        defaultResult.Value.Should().HaveCount(2);
        defaultResult.Value[0].InvoicingTimestampUtc.Should().Be(new DateTime(2026, 11, 14, 9, 5, 0, DateTimeKind.Utc));
        defaultResult.Value[0].InvoicingTimestampUtc.Kind.Should().Be(DateTimeKind.Utc);
        capturedDateTypes.Should().Contain("PermanentStorage");
        heartbeats.Should().BeGreaterOrEqualTo(3, "heartbeats fire before/after 429 retry wait and on metadata page parse");

        // Explicit Invoicing override
        var invoicingClient = new KsefHttpClient(
            resilienceClient,
            tokenProvider,
            NullLogger<KsefHttpClient>.Instance,
            options: Options.Create(new KsefOptions { QueryDateType = "Invoicing" }));
        var overrideResult = await invoicingClient.QueryInvoiceMetadataAsync(nowUtc.AddDays(-7).UtcDateTime, nowUtc.UtcDateTime);

        overrideResult.IsSuccess.Should().BeTrue();
        capturedDateTypes.Last().Should().Be("Invoicing");
    }

    [Fact]
    [Trait("Requirement", "REQ-KSEF-SYNC-FIX-06")]
    public async Task UT_KSEF_FIX_08_QueryInvoiceMetadataAsync_WhenIsTruncatedWithHasMoreFalse_ReturnsFailureInsteadOfSilentPartialSuccess()
    {
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=Profitics Truncation Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        var nowUtc = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/auth/challenge", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { challenge = "CH-TRUNC" }));
            }

            if (path.EndsWith("/auth/xades-signature", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = new { token = "jwt-trunc", validUntil = nowUtc.AddMinutes(15).UtcDateTime }
                }));
            }

            if (path.Contains("/invoices/query/metadata", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    hasMore = false,
                    isTruncated = true,
                    invoices = new[] { new { ksefNumber = "9990000014-20261208-0001-01", permanentStorageDate = "2026-12-08T10:00:00Z" } }
                }));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api-test.ksef.mf.gov.pl/api/v2/") };
        using var tokenProvider = new KsefAuthTokenProvider(
            httpClient,
            new KsefXadesSigner(),
            Options.Create(new KsefOptions { ContextNip = "9990000089" }),
            new FakeTimeProvider(nowUtc),
            NullLogger<KsefAuthTokenProvider>.Instance,
            certificate);

        var sut = new KsefHttpClient(httpClient, tokenProvider, NullLogger<KsefHttpClient>.Instance);
        var result = await sut.QueryInvoiceMetadataAsync(nowUtc.AddDays(-30).UtcDateTime, nowUtc.UtcDateTime);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("KsefApi.SyncFailed");
        result.Error.Message.Should().Contain("isTruncated=true");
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
