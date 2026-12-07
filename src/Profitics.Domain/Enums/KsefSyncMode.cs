namespace Profitics.Domain.Enums;

/// <summary>
/// Execution mode for KSeF synchronization runs.
/// </summary>
public enum KsefSyncMode
{
    Incremental = 1,
    Backfill = 2
}
