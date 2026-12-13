namespace Profitics.Infrastructure.Ksef;

/// <summary>
/// Ambient async-local heartbeat dispatcher so metadata queries, XML batch downloads,
/// and Polly HTTP retry handlers can refresh sync progress without coupling to EF Core.
/// </summary>
public static class KsefSyncHeartbeatContext
{
    private static readonly AsyncLocal<Func<CancellationToken, Task>?> CurrentCallback = new();

    public static IDisposable Push(Func<CancellationToken, Task>? onHeartbeat)
    {
        var previous = CurrentCallback.Value;
        CurrentCallback.Value = onHeartbeat;
        return new Scope(previous);
    }

    public static async Task BeatAsync(CancellationToken cancellationToken)
    {
        var callback = CurrentCallback.Value;
        if (callback is null)
        {
            return;
        }

        try
        {
            await callback(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Heartbeat updates are best-effort and must never abort an active sync.
        }
    }

    private sealed class Scope : IDisposable
    {
        private readonly Func<CancellationToken, Task>? _previous;
        private bool _disposed;

        public Scope(Func<CancellationToken, Task>? previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            CurrentCallback.Value = _previous;
            _disposed = true;
        }
    }
}

/// <summary>
/// Inner HTTP handler executed on every Polly attempt (including right after 429 Retry-After delays)
/// to emit a liveness heartbeat on the active KSeF synchronization run.
/// </summary>
public sealed class KsefRetryHeartbeatHandler : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        await KsefSyncHeartbeatContext.BeatAsync(cancellationToken);
        var response = await base.SendAsync(request, cancellationToken);
        await KsefSyncHeartbeatContext.BeatAsync(cancellationToken);
        return response;
    }
}
