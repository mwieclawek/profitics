using Profitics.Application.Common.Errors;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;

namespace Profitics.Application.KsefSettings;

/// <summary>
/// Executes a live KSeF 2.0 connection/authentication check and persists the updated status.
/// </summary>
public sealed class TestKsefConnectionCommandHandler
    : ICommandHandler<TestKsefConnectionCommand, KsefConnectionTestResultDto>
{
    private readonly IKsefConfigurationRepository _configRepository;
    private readonly IKsefConnectionTester _connectionTester;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public TestKsefConnectionCommandHandler(
        IKsefConfigurationRepository configRepository,
        IKsefConnectionTester connectionTester,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _configRepository = configRepository ?? throw new ArgumentNullException(nameof(configRepository));
        _connectionTester = connectionTester ?? throw new ArgumentNullException(nameof(connectionTester));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<KsefConnectionTestResultDto>> HandleAsync(
        TestKsefConnectionCommand command,
        CancellationToken cancellationToken = default)
    {
        var configuration = await _configRepository.GetAsync(cancellationToken);
        if (configuration is null)
        {
            return DomainErrors.KsefConfig.NotFound;
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var testResult = await _connectionTester.TestConnectionAsync(configuration, cancellationToken);

        if (testResult.IsSuccess)
        {
            configuration.MarkConnected(utcNow);
            await _configRepository.UpsertAsync(configuration, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return new KsefConnectionTestResultDto(
                Succeeded: true,
                configuration.ConnectionStatus,
                utcNow,
                testResult.Value);
        }

        configuration.MarkError(testResult.Error.Message, utcNow);
        await _configRepository.UpsertAsync(configuration, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new KsefConnectionTestResultDto(
            Succeeded: false,
            configuration.ConnectionStatus,
            utcNow,
            configuration.LastErrorMessage);
    }
}
