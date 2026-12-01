using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Requests;
using Hangfire;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Profitics.Infrastructure.BackgroundJobs;

/// <summary>
/// Recurring Hangfire background job transitioning past-due open invoices to <c>Overdue</c>.
/// </summary>
public sealed class OverdueInvoicesJob
{
    private readonly ICommandHandler<RefreshOverdueInvoicesCommand, int> _handler;
    private readonly ILogger<OverdueInvoicesJob> _logger;

    public OverdueInvoicesJob(
        ICommandHandler<RefreshOverdueInvoicesCommand, int> handler,
        ILogger<OverdueInvoicesJob>? logger = null)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _logger = logger ?? NullLogger<OverdueInvoicesJob>.Instance;
    }

    [AutomaticRetry(Attempts = 3)]
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        var result = await _handler.HandleAsync(new RefreshOverdueInvoicesCommand(), cancellationToken);
        if (result.IsFailure)
        {
            _logger.LogWarning(
                "Overdue invoices sweep failed with {ErrorCode}: {ErrorMessage}",
                result.Error.Code,
                result.Error.Message);
            return;
        }

        _logger.LogInformation(
            "Overdue invoices sweep finished. Transitioned {TransitionedCount} invoice(s).",
            result.Value);
    }
}
