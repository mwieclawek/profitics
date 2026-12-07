namespace Profitics.Domain.Enums;

public enum SyncStatus
{
    Succeeded = 1,
    PartiallyFailed = 2,
    Failed = 3,
    Queued = 4,
    Running = 5,
    Cancelled = 6
}
