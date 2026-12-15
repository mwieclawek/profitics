using System.Net;
using System.Text.RegularExpressions;
using Hangfire;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Profitics.Application.Common.Interfaces;
using Profitics.Infrastructure.Seeding;

namespace Profitics.IntegrationTests.Infrastructure;

/// <summary>
/// Real ASP.NET Core test host backed by the Testcontainers MS SQL Server database
/// with Hangfire background workers disabled, isolated DataProtection keys,
/// and Blob Storage replaced by an in-memory double.
/// </summary>
public sealed partial class ProfiticsWebFactory : WebApplicationFactory<Program>
{
    public const string DefaultAdminPassword = "TestAdminPassword123!";

    private readonly string _connectionString;
    private readonly TimeProvider? _timeProvider;
    private readonly string _keyRingPath;

    public ProfiticsWebFactory(string connectionString, TimeProvider? timeProvider = null)
    {
        _connectionString = connectionString;
        _timeProvider = timeProvider;
        _keyRingPath = Path.Combine(Path.GetTempPath(), $"profitics-test-keys-{Guid.NewGuid():N}");
        BlobStorage = new InMemoryBlobStorageService();
    }

    public InMemoryBlobStorageService BlobStorage { get; }

    public async Task SeedBaselineAdminAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = Services.CreateAsyncScope();
        var baselineSeeder = scope.ServiceProvider.GetRequiredService<SystemBaselineSeeder>();
        await baselineSeeder.SeedAsync(cancellationToken);
    }

    public HttpClient CreateUnauthenticatedClient() =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    public async Task<HttpClient> CreateAuthenticatedClientAsync(
        string newPassword = "TestStrongPassword123!",
        CancellationToken cancellationToken = default)
    {
        await SeedBaselineAdminAsync(cancellationToken);

        var client = CreateUnauthenticatedClient();
        var loginResponse = await SubmitLoginAsync(client, SystemBaselineSeeder.DefaultAdminEmail, DefaultAdminPassword, cancellationToken);

        if (loginResponse.StatusCode == HttpStatusCode.OK)
        {
            // Retry with the new password if the default admin already changed it in this test run.
            loginResponse = await SubmitLoginAsync(client, SystemBaselineSeeder.DefaultAdminEmail, newPassword, cancellationToken);
        }

        if (loginResponse.StatusCode != HttpStatusCode.Redirect &&
            loginResponse.StatusCode != HttpStatusCode.Found)
        {
            throw new InvalidOperationException(
                $"Expected redirect after login, but received {(int)loginResponse.StatusCode} {loginResponse.StatusCode}.");
        }

        var location = loginResponse.Headers.Location?.OriginalString ?? string.Empty;
        if (location.Contains("/Account/ChangePassword", StringComparison.OrdinalIgnoreCase))
        {
            var changeGet = await client.GetAsync("/Account/ChangePassword", cancellationToken);
            changeGet.EnsureSuccessStatusCode();
            var changeHtml = await changeGet.Content.ReadAsStringAsync(cancellationToken);
            var changeToken = ExtractRequestVerificationToken(changeHtml);

            using var changeForm = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("CurrentPassword", DefaultAdminPassword),
                new KeyValuePair<string, string>("NewPassword", newPassword),
                new KeyValuePair<string, string>("ConfirmPassword", newPassword),
                new KeyValuePair<string, string>("__RequestVerificationToken", changeToken)
            ]);

            var changePost = await client.PostAsync("/Account/ChangePassword", changeForm, cancellationToken);
            if (changePost.StatusCode != HttpStatusCode.Redirect &&
                changePost.StatusCode != HttpStatusCode.Found)
            {
                throw new InvalidOperationException(
                    $"Expected redirect after forced password change, but received {(int)changePost.StatusCode} {changePost.StatusCode}.");
            }
        }

        return client;
    }

    public static string ExtractRequestVerificationToken(string html)
    {
        ArgumentException.ThrowIfNullOrEmpty(html);

        var match = AntiForgeryTokenNameFirstRegex().Match(html);
        if (match.Success)
        {
            return WebUtility.HtmlDecode(match.Groups["token"].Value);
        }

        match = AntiForgeryTokenValueFirstRegex().Match(html);
        if (match.Success)
        {
            return WebUtility.HtmlDecode(match.Groups["token"].Value);
        }

        throw new InvalidOperationException("Could not find '__RequestVerificationToken' hidden input in HTML response.");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _connectionString,
                ["ConnectionStrings:BlobStorage"] = "UseDevelopmentStorage=true",
                ["Storage:Provider"] = "Azurite",
                ["DataProtection:Storage"] = "FileSystem",
                ["DataProtection:KeyRingPath"] = _keyRingPath,
                ["AUTH_DEFAULT_ADMIN_PASSWORD"] = DefaultAdminPassword,
                ["Hangfire:Enabled"] = "false",
                ["Database:AutoMigrateOnStartup"] = "false",
                ["DemoMode:Enabled"] = "false",
                ["Ksef:Mode"] = "Local"
            });
        });

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IBlobStorageService>();
            services.AddSingleton<IBlobStorageService>(BlobStorage);

            if (_timeProvider is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(_timeProvider);
            }

            // Ensure no Hangfire hosted service runs during HTTP integration tests.
            var hangfireHosted = services
                .Where(d => d.ServiceType == typeof(IHostedService)
                            && (d.ImplementationType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) ?? false))
                .ToList();

            foreach (var descriptor in hangfireHosted)
            {
                services.Remove(descriptor);
            }

            services.RemoveAll<IBackgroundJobClient>();
            services.RemoveAll<IRecurringJobManager>();
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            CleanupKeyRingDirectory();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        CleanupKeyRingDirectory();
    }

    private static async Task<HttpResponseMessage> SubmitLoginAsync(
        HttpClient client,
        string email,
        string password,
        CancellationToken cancellationToken)
    {
        var loginPage = await client.GetAsync("/Account/Login", cancellationToken);
        loginPage.EnsureSuccessStatusCode();
        var loginHtml = await loginPage.Content.ReadAsStringAsync(cancellationToken);
        var token = ExtractRequestVerificationToken(loginHtml);

        using var form = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("Email", email),
            new KeyValuePair<string, string>("Password", password),
            new KeyValuePair<string, string>("__RequestVerificationToken", token)
        ]);

        return await client.PostAsync("/Account/Login", form, cancellationToken);
    }

    private void CleanupKeyRingDirectory()
    {
        try
        {
            if (Directory.Exists(_keyRingPath))
            {
                Directory.Delete(_keyRingPath, recursive: true);
            }
        }
        catch
        {
            // Ignore temp key ring cleanup errors on dispose.
        }
    }

    [GeneratedRegex("<input[^>]*name=[\"']__RequestVerificationToken[\"'][^>]*value=[\"'](?<token>[^\"']+)[\"']", RegexOptions.IgnoreCase)]
    private static partial Regex AntiForgeryTokenNameFirstRegex();

    [GeneratedRegex("<input[^>]*value=[\"'](?<token>[^\"']+)[\"'][^>]*name=[\"']__RequestVerificationToken[\"']", RegexOptions.IgnoreCase)]
    private static partial Regex AntiForgeryTokenValueFirstRegex();
}
