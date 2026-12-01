using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Domain.Entities;

/// <summary>
/// Audit log entry for periodic or manual KSeF 2.0 incremental synchronization runs.
/// </summary>
public sealed class KsefSyncLog : Entity<Guid>
{
    private KsefSyncLog() { }

    private KsefSyncLog(Guid id, DateTime startedAtUtc)
    {
        Id = id;
        StartedAtUtc = startedAtUtc;
        Status = SyncStatus.Succeeded;
    }

    public DateTime StartedAtUtc { get; private set; }

    public DateTime? CompletedAtUtc { get; private set; }

    public SyncStatus Status { get; private set; }

    public int FetchedCount { get; private set; }

    public int ImportedCount { get; private set; }

    public int SkippedDuplicateCount { get; private set; }

    public string? ErrorMessage { get; private set; }

    public static KsefSyncLog Start(DateTime startedAtUtc) => new(Guid.NewGuid(), startedAtUtc);

    public void Complete(
        DateTime completedAtUtc,
        SyncStatus status,
        int fetchedCount,
        int importedCount,
        int skippedDuplicateCount,
        string? errorMessage = null)
    {
        CompletedAtUtc = completedAtUtc;
        Status = status;
        FetchedCount = fetchedCount;
        ImportedCount = importedCount;
        SkippedDuplicateCount = skippedDuplicateCount;
        ErrorMessage = errorMessage is { Length: > 2000 } ? errorMessage[..2000] : errorMessage;
    }
}
