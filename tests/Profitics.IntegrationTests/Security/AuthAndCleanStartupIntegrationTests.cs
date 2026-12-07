using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Profitics.Application.Common.Models;
using Profitics.Domain.Enums;
using Profitics.Infrastructure.Seeding;
using Profitics.IntegrationTests.Infrastructure;
using Profitics.Web.Api;
using Xunit;

namespace Profitics.IntegrationTests.Security;

[Collection(MsSqlIntegrationCollection.Name)]
public sealed class AuthAndCleanStartupIntegrationTests : IAsyncLifetime
{
    private readonly MsSqlContainerFixture _fixture;

    public AuthAndCleanStartupIntegrationTests(MsSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task IT_CLEAN_01_CleanStartupWithDemoDisabled_ShouldSeedOnlyBaselineCategoriesAndDefaultAdmin()
    {
        // Arrange
        await using var sp = _fixture.BuildServiceProvider(demoModeEnabled: false);
        await using var scope = sp.CreateAsyncScope();

        var baselineSeeder = scope.ServiceProvider.GetRequiredService<SystemBaselineSeeder>();
        var demoSeeder = scope.ServiceProvider.GetRequiredService<DemoDataSeeder>();

        // Act
        await baselineSeeder.SeedAsync();
        await demoSeeder.SeedAsync();

        // Assert
        await using var db = _fixture.CreateDbContext();
        (await db.CostCategories.CountAsync()).Should().Be(7);
        (await db.Invoices.CountAsync()).Should().Be(0);
        (await db.SalesRecords.CountAsync()).Should().Be(0);
        (await db.CategorizationRules.CountAsync()).Should().Be(0);

        var users = await db.AppUsers.ToListAsync();
        users.Should().ContainSingle();
        users[0].Email.Should().Be(SystemBaselineSeeder.DefaultAdminEmail);
        users[0].MustChangePassword.Should().BeTrue();
        users[0].Role.Should().Be(UserRole.Admin);
        users[0].IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task IT_AUTH_01_UnauthenticatedRequests_ShouldBlockProtectedRoutesAndAllowPublicEndpoints()
    {
        // Arrange
        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString);
        using var client = factory.CreateUnauthenticatedClient();

        // Act & Assert - public endpoints
        (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/Account/Login")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Act & Assert - protected MVC routes redirect to login
        var rootResponse = await client.GetAsync("/");
        rootResponse.StatusCode.Should().Be(HttpStatusCode.Found);
        rootResponse.Headers.Location?.OriginalString.Should().Contain("/Account/Login");

        var invoicesResponse = await client.GetAsync("/Invoices");
        invoicesResponse.StatusCode.Should().Be(HttpStatusCode.Found);
        invoicesResponse.Headers.Location?.OriginalString.Should().Contain("/Account/Login");

        // Act & Assert - protected API routes return 401 Unauthorized
        var apiResponse = await client.GetAsync("/api/v1/invoices");
        apiResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task IT_AUTH_02_DefaultAdminLogin_ShouldEnforceForcedPasswordChangeUntilCompleted()
    {
        // Arrange
        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString);
        await factory.SeedBaselineAdminAsync();
        using var client = factory.CreateUnauthenticatedClient();

        // 1. Sign in via real /Account/Login form with anti-forgery token
        var loginPage = await client.GetAsync("/Account/Login");
        loginPage.StatusCode.Should().Be(HttpStatusCode.OK);
        var loginHtml = await loginPage.Content.ReadAsStringAsync();
        var loginToken = ProfiticsWebFactory.ExtractRequestVerificationToken(loginHtml);

        using var loginForm = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("Email", SystemBaselineSeeder.DefaultAdminEmail),
            new KeyValuePair<string, string>("Password", ProfiticsWebFactory.DefaultAdminPassword),
            new KeyValuePair<string, string>("__RequestVerificationToken", loginToken)
        ]);

        var loginPost = await client.PostAsync("/Account/Login", loginForm);
        loginPost.StatusCode.Should().Be(HttpStatusCode.Found);
        loginPost.Headers.Location?.OriginalString.Should().Contain("/Account/ChangePassword");

        // 2. While MustChangePassword == true, MVC '/' redirects to /Account/ChangePassword and API returns 403
        var blockedRoot = await client.GetAsync("/");
        blockedRoot.StatusCode.Should().Be(HttpStatusCode.Found);
        blockedRoot.Headers.Location?.OriginalString.Should().Contain("/Account/ChangePassword");

        var blockedApi = await client.GetAsync("/api/v1/invoices");
        blockedApi.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 3. Submit forced /Account/ChangePassword form
        var changePage = await client.GetAsync("/Account/ChangePassword");
        changePage.StatusCode.Should().Be(HttpStatusCode.OK);
        var changeHtml = await changePage.Content.ReadAsStringAsync();
        var changeToken = ProfiticsWebFactory.ExtractRequestVerificationToken(changeHtml);

        using var changeForm = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("CurrentPassword", ProfiticsWebFactory.DefaultAdminPassword),
            new KeyValuePair<string, string>("NewPassword", "MyNewAdminPassword2026!"),
            new KeyValuePair<string, string>("ConfirmPassword", "MyNewAdminPassword2026!"),
            new KeyValuePair<string, string>("__RequestVerificationToken", changeToken)
        ]);

        var changePost = await client.PostAsync("/Account/ChangePassword", changeForm);
        changePost.StatusCode.Should().Be(HttpStatusCode.Found);
        changePost.Headers.Location?.OriginalString.Should().NotContain("/Account/ChangePassword");

        // 4. After password change, '/' returns 200 OK and SQL Server has MustChangePassword == false
        var dashboard = await client.GetAsync("/");
        dashboard.StatusCode.Should().Be(HttpStatusCode.OK);

        await using var db = _fixture.CreateDbContext();
        var admin = await db.AppUsers.SingleAsync(u => u.Email == SystemBaselineSeeder.DefaultAdminEmail);
        admin.MustChangePassword.Should().BeFalse();
        admin.LastLoginAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task IT_KCFG_01_KsefSettings_ShouldEncryptTokenAtRestMaskApiResponseAndGuardSyncBeforeConfig()
    {
        // Arrange
        const string rawToken = "secret-ksef-token-9876";

        await using var factory = new ProfiticsWebFactory(_fixture.ConnectionString);
        using var client = await factory.CreateAuthenticatedClientAsync();

        // 1. Before configuration, /Uploads shows link to /Settings/Ksef and disabled sync button
        var uploadsBefore = await client.GetAsync("/Uploads");
        uploadsBefore.StatusCode.Should().Be(HttpStatusCode.OK);
        var uploadsHtml = await uploadsBefore.Content.ReadAsStringAsync();
        uploadsHtml.Should().Contain("/Settings/Ksef");
        uploadsHtml.Should().Contain("disabled");

        // Sync API is blocked while KSeF is NotConfigured
        var syncBefore = await client.PostAsync("/api/v1/ksef/sync", content: null);
        syncBefore.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var syncProblemJson = await syncBefore.Content.ReadAsStringAsync();
        syncProblemJson.Should().Contain("KsefApi.NotConfigured");

        // 2. Save KSeF settings via PUT /api/settings/ksef
        var putResponse = await client.PutAsJsonAsync(
            "/api/settings/ksef",
            new SaveKsefSettingsJsonRequest(
                CompanyNip: "9990000089",
                Environment: KsefEnvironment.Test,
                AuthMode: KsefAuthMode.Token,
                PlaintextToken: rawToken,
                AutoSyncEnabled: true,
                SyncIntervalMinutes: 15));

        putResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var putRawJson = await putResponse.Content.ReadAsStringAsync();
        putRawJson.Should().NotContain(rawToken);

        var putDto = JsonSerializer.Deserialize<KsefConfigurationDto>(
            putRawJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        putDto.Should().NotBeNull();
        putDto!.HasToken.Should().BeTrue();
        putDto.MaskedToken.Should().Be("****-9876");

        // 3. Verify database stores encrypted token (not plaintext)
        await using var db = _fixture.CreateDbContext();
        var dbConfig = await db.KsefConfigurations.SingleAsync();
        dbConfig.EncryptedToken.Should().NotBeNullOrWhiteSpace();
        dbConfig.EncryptedToken.Should().NotBe(rawToken);
        dbConfig.TokenLast4.Should().Be("9876");

        // 4. GET /api/settings/ksef returns masked token and zero plaintext
        var getResponse = await client.GetAsync("/api/settings/ksef");
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var getRawJson = await getResponse.Content.ReadAsStringAsync();
        getRawJson.Should().NotContain(rawToken);

        var getDto = JsonSerializer.Deserialize<KsefConfigurationDto>(
            getRawJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        getDto.Should().NotBeNull();
        getDto!.HasToken.Should().BeTrue();
        getDto.MaskedToken.Should().Be("****-9876");
    }
}
