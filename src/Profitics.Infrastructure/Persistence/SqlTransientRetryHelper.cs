using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;

namespace Profitics.Infrastructure.Persistence;

/// <summary>
/// Central Polly transient fault retry helper for MS SQL / Azure SQL Serverless auto-resume scenarios
/// (e.g., error 40613 database unavailable/resuming, 40197, 40501, 49918, -2 timeouts).
/// </summary>
public static class SqlTransientRetryHelper
{
    private static readonly HashSet<int> TransientSqlErrorNumbers =
    [
        -2,     // Client execution timeout expired (e.g., serverless resume cold start)
        64,     // Transport-level error
        233,    // Connection initialization error
        10053,  // Transport-level error
        10054,  // Existing connection forcibly closed
        10060,  // Network/instance error
        40143,  // Connection could not be initialized
        40197,  // Service encountered an error processing request
        40501,  // Service is currently busy
        40540,  // Cannot open server
        40613,  // Database is not currently available (Azure SQL Serverless auto-resume)
        40615,  // Cannot connect to server
        49918,  // Cannot process request: not enough resources
        49919,  // Cannot process create/update request
        49920,  // Cannot process request: too many operations
        10928,  // Resource ID limit reached
        10929   // Resource ID limit minimum guarantee
    ];

    public static bool IsTransientSqlErrorNumber(int errorNumber) =>
        TransientSqlErrorNumbers.Contains(errorNumber);

    public static bool IsTransientSqlException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlEx)
            {
                if (TransientSqlErrorNumbers.Contains(sqlEx.Number))
                {
                    return true;
                }

                foreach (SqlError error in sqlEx.Errors)
                {
                    if (TransientSqlErrorNumbers.Contains(error.Number))
                    {
                        return true;
                    }
                }
            }
            else if (current is TimeoutException)
            {
                return true;
            }
        }

        return false;
    }

    public static ResiliencePipeline CreatePipeline(
        ILogger? logger = null,
        string operationName = "SqlOperation",
        int maxRetryAttempts = 6,
        TimeSpan? initialDelay = null,
        TimeSpan? maxDelay = null)
    {
        var boundedAttempts = Math.Clamp(maxRetryAttempts, 1, 10);
        var baseDelay = initialDelay ?? TimeSpan.FromSeconds(1);
        var delayCap = maxDelay ?? TimeSpan.FromSeconds(15);

        return new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = boundedAttempts,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = baseDelay,
                MaxDelay = delayCap,
                ShouldHandle = new PredicateBuilder().Handle<Exception>(IsTransientSqlException),
                OnRetry = args =>
                {
                    logger?.LogWarning(
                        args.Outcome.Exception,
                        "Transient SQL error during {OperationName} (attempt {Attempt}/{MaxAttempts}); retrying in {DelayMs} ms.",
                        operationName,
                        args.AttemptNumber + 1,
                        boundedAttempts,
                        Math.Round(args.RetryDelay.TotalMilliseconds));

                    return ValueTask.CompletedTask;
                }
            })
            .Build();
    }

    public static async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        ILogger? logger = null,
        string operationName = "SqlOperation",
        CancellationToken cancellationToken = default,
        int maxRetryAttempts = 6,
        TimeSpan? initialDelay = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var pipeline = CreatePipeline(logger, operationName, maxRetryAttempts, initialDelay);
        return await pipeline.ExecuteAsync(
            async ct => await operation(ct),
            cancellationToken);
    }

    public static async Task ExecuteAsync(
        Func<CancellationToken, Task> operation,
        ILogger? logger = null,
        string operationName = "SqlOperation",
        CancellationToken cancellationToken = default,
        int maxRetryAttempts = 6,
        TimeSpan? initialDelay = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var pipeline = CreatePipeline(logger, operationName, maxRetryAttempts, initialDelay);
        await pipeline.ExecuteAsync(
            async ct => await operation(ct),
            cancellationToken);
    }
}
