namespace Profitics.Infrastructure.Seeding;

/// <summary>
/// Configuration options controlling automatic synthetic HoReCa demo data generation on startup.
/// </summary>
public sealed class DemoModeOptions
{
    public const string SectionName = "DemoMode";

    public bool Enabled { get; set; }
}
