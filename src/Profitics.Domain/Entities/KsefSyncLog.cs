using Profitics.Domain.Common;
using Profitics.Domain.Enums;

namespace Profitics.Domain.Entities;

/// <summary>
/// Audit log and checkpoint entity for incremental and historical backfill KSeF 2.0 synchronization runs.
/// </summary>
public sealed class KsefSyncLog : Entity<Guid>
{
    public const int MaxAutoResumeAttempts = 3;
    private const int MaxErrorLength = 2000;

    private KsefSyncLog() { }

    private KsefSyncLog(
        Guid id,
        DateTime startedAtUtc,
        SyncStatus initialStatus,
        KsefSyncMode mode,
        DateTime? requestedFromUtc,
        DateTime? requestedToUtc,
        int totalChunks)
    {
        Id = id;
        StartedAtUtc = startedAtUtc;
        UpdatedAtUtc = startedAtUtc;
        Status = initialStatus;
        Mode = mode;
        RequestedFromUtc = requestedFromUtc;
        RequestedToUtc = requestedToUtc;
        TotalChunks = totalChunks;
    }

    public DateTime StartedAtUtc { get; private set; }

    public DateTime? CompletedAtUtc { get; private set; }

    public SyncStatus Status { get; private set; }

    public KsefSyncMode Mode { get; private set; } = KsefSyncMode.Incremental;

    public DateTime? RequestedFromUtc { get; private set; }

    public DateTime? RequestedToUtc { get; private set; }

    public DateTime? CurrentChunkFromUtc { get; private set; }

    public DateTime? CurrentChunkToUtc { get; private set; }

    public DateTime? LastCompletedChunkEndUtc { get; private set; }

    public int TotalChunks { get; private set; }

    public int CompletedChunks { get; private set; }

    public int FetchedCount { get; private set; }

    public int ImportedCount { get; private set; }

    public int SkippedDuplicateCount { get; private set; }

    public int FailedCount { get; private set; }

    public int ResumeAttemptCount { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public string? ErrorMessage { get; private set; }

    public static KsefSyncLog Start(DateTime startedAtUtc) =>
        new(Guid.NewGuid(), startedAtUtc, SyncStatus.Succeeded, KsefSyncMode.Incremental, null, null, 0);

    public static KsefSyncLog CreateQueued(
        KsefSyncMode mode,
        DateTime requestedFromUtc,
        DateTime requestedToUtc,
        int totalChunks,
        DateTime utcNow) =>
        new(
            Guid.NewGuid(),
            PolishTimeHelper.EnsureUtc(utcNow),
            SyncStatus.Queued,
            mode,
            PolishTimeHelper.EnsureUtc(requestedFromUtc),
            PolishTimeHelper.EnsureUtc(requestedToUtc),
            Math.Max(0, totalChunks));

    public void MarkRunning(DateTime utcNow)
    {
        Status = SyncStatus.Running;
        UpdatedAtUtc = PolishTimeHelper.EnsureUtc(utcNow);
    }

    public void BeginChunk(DateTime chunkFromUtc, DateTime chunkToUtc, DateTime utcNow)
    {
        Status = SyncStatus.Running;
        CurrentChunkFromUtc = PolishTimeHelper.EnsureUtc(chunkFromUtc);
        CurrentChunkToUtc = PolishTimeHelper.EnsureUtc(chunkToUtc);
        UpdatedAtUtc = PolishTimeHelper.EnsureUtc(utcNow);
    }

    public void RecordChunkCheckpoint(
        DateTime chunkEndUtc,
        int fetchedDelta,
        int importedDelta,
        int skippedDuplicateDelta,
        int failedDelta,
        string? chunkErrorSummary,
        DateTime utcNow)
    {
        LastCompletedChunkEndUtc = PolishTimeHelper.EnsureUtc(chunkEndUtc);
        CompletedChunks++;
        FetchedCount += Math.Max(0, fetchedDelta);
        ImportedCount += Math.Max(0, importedDelta);
        SkippedDuplicateCount += Math.Max(0, skippedDuplicateDelta);
        FailedCount += Math.Max(0, failedDelta);
        UpdatedAtUtc = PolishTimeHelper.EnsureUtc(utcNow);

        if (!string.IsNullOrWhiteSpace(chunkErrorSummary))
        {
            AppendError(chunkErrorSummary);
        }
    }

    public void TouchProgress(DateTime utcNow)
    {
        UpdatedAtUtc = PolishTimeHelper.EnsureUtc(utcNow);
    }

    public void IncrementResumeAttempt(DateTime utcNow)
    {
        ResumeAttemptCount++;
        Status = SyncStatus.Queued;
        UpdatedAtUtc = PolishTimeHelper.EnsureUtc(utcNow);
    }

    public void CompleteRun(
        DateTime completedAtUtc,
        SyncStatus finalStatus,
        string? errorMessage = null)
    {
        var normalizedCompletedAtUtc = PolishTimeHelper.EnsureUtc(completedAtUtc);
        CompletedAtUtc = normalizedCompletedAtUtc;
        UpdatedAtUtc = normalizedCompletedAtUtc;
        Status = finalStatus;
        CurrentChunkFromUtc = null;
        CurrentChunkToUtc = null;

        if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            ErrorMessage = TruncateError(errorMessage);
        }
    }

    public void MarkFailed(DateTime completedAtUtc, string errorMessage)
    {
        var normalizedCompletedAtUtc = PolishTimeHelper.EnsureUtc(completedAtUtc);
        CompletedAtUtc = normalizedCompletedAtUtc;
        UpdatedAtUtc = normalizedCompletedAtUtc;
        Status = SyncStatus.Failed;
        CurrentChunkFromUtc = null;
        CurrentChunkToUtc = null;
        AppendError(errorMessage);
    }

    public void MarkCancelled(DateTime completedAtUtc, string reason)
    {
        var normalizedCompletedAtUtc = PolishTimeHelper.EnsureUtc(completedAtUtc);
        CompletedAtUtc = normalizedCompletedAtUtc;
        UpdatedAtUtc = normalizedCompletedAtUtc;
        Status = SyncStatus.Cancelled;
        CurrentChunkFromUtc = null;
        CurrentChunkToUtc = null;
        AppendError(reason);
    }

    public void Complete(
        DateTime completedAtUtc,
        SyncStatus status,
        int fetchedCount,
        int importedCount,
        int skippedDuplicateCount,
        string? errorMessage = null)
    {
        var normalizedCompletedAtUtc = PolishTimeHelper.EnsureUtc(completedAtUtc);
        CompletedAtUtc = normalizedCompletedAtUtc;
        UpdatedAtUtc = normalizedCompletedAtUtc;
        Status = status;
        FetchedCount = fetchedCount;
        ImportedCount = importedCount;
        SkippedDuplicateCount = skippedDuplicateCount;
        ErrorMessage = errorMessage is null ? null : TruncateError(errorMessage);
    }

    private void AppendError(string message)
    {
        var trimmed = message.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return;
        }

        var combined = string.IsNullOrWhiteSpace(ErrorMessage)
            ? trimmed
            : $"{ErrorMessage}; {trimmed}";

        ErrorMessage = TruncateError(combined);
    }

    private static string TruncateError(string value) =>
        value.Length > MaxErrorLength ? value[..MaxErrorLength] : value;
}
