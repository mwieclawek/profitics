using Profitics.Application.Common.Models;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;

namespace Profitics.Application.Common.Interfaces;

public interface ISecretProtector
{
    string Protect(string plaintext);

    string Unprotect(string ciphertext);

    string MaskSecret(string? plaintextOrLast4);
}

public interface IPasswordHasherService
{
    string HashPassword(AppUser user, string password);

    bool VerifyPassword(AppUser user, string password);
}

public interface IUserRepository
{
    Task<AppUser?> GetByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default);

    Task<AppUser?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<bool> AnyUsersExistAsync(CancellationToken cancellationToken = default);

    Task AddAsync(AppUser user, CancellationToken cancellationToken = default);
}

public interface IKsefConfigurationRepository
{
    Task<KsefConfiguration?> GetAsync(CancellationToken cancellationToken = default);

    Task UpsertAsync(KsefConfiguration configuration, CancellationToken cancellationToken = default);
}

public interface IKsefConnectionTester
{
    Task<Result<string>> TestConnectionAsync(KsefConfiguration configuration, CancellationToken cancellationToken = default);
}

public interface IInvoiceCsvExporter
{
    byte[] Export(IReadOnlyList<InvoiceSummaryDto> invoices);
}

public interface IInvoicePdfGenerator
{
    byte[] Generate(InvoiceDetailDto invoice);
}
