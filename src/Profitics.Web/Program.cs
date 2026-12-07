using Profitics.Web;

var app = ProfiticsWebAppBuilder.BuildWebApp(args);
await ProfiticsWebAppBuilder.InitializeDatabaseAsync(app);
app.Run();

public partial class Program;
