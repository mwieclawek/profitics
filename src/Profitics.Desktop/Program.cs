using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Photino.NET;
using Profitics.Web;

namespace Profitics.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var defaultBaseDir = string.IsNullOrWhiteSpace(localAppData)
            ? AppContext.BaseDirectory
            : Path.Combine(localAppData, "Profitics");

        var defaultStoragePath = Path.Combine(defaultBaseDir, "storage");
        Directory.CreateDirectory(defaultStoragePath);

        var app = ProfiticsWebAppBuilder.BuildWebApp(args, builder =>
        {
            var baseConfigPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            if (File.Exists(baseConfigPath))
            {
                builder.Configuration.AddJsonFile(baseConfigPath, optional: true, reloadOnChange: false);
            }

            var envConfigPath = Path.Combine(AppContext.BaseDirectory, $"appsettings.{builder.Environment.EnvironmentName}.json");
            if (File.Exists(envConfigPath))
            {
                builder.Configuration.AddJsonFile(envConfigPath, optional: true, reloadOnChange: false);
            }

            var desktopDefaults = new Dictionary<string, string?>
            {
                ["Storage:Provider"] = "LocalFileSystem",
                ["DataProtection:Storage"] = "FileSystem"
            };

            if (string.IsNullOrWhiteSpace(builder.Configuration["Storage:LocalBasePath"]))
            {
                desktopDefaults["Storage:LocalBasePath"] = defaultStoragePath;
            }

            builder.Configuration.AddInMemoryCollection(desktopDefaults);
            builder.Configuration.AddEnvironmentVariables();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        });

        try
        {
            Task.Run(async () =>
            {
                await ProfiticsWebAppBuilder.InitializeDatabaseAsync(app);
                await app.StartAsync();
            }).GetAwaiter().GetResult();

            var addresses = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()?
                .Addresses;

            var boundUrl = addresses?.FirstOrDefault() ?? app.Urls.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(boundUrl))
            {
                throw new InvalidOperationException("Nie udało się ustalić lokalnego adresu HTTP dla Profitics.Desktop.");
            }

            new PhotinoWindow()
                .SetTitle("Profitics — Kontrola Kosztów HoReCa")
                .SetSize(1400, 900)
                .Center()
                .Load(boundUrl)
                .WaitForClose();
        }
        finally
        {
            Task.Run(async () =>
            {
                using var shutdownCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await app.StopAsync(shutdownCts.Token);
                await app.DisposeAsync();
            }).GetAwaiter().GetResult();
        }
    }
}
