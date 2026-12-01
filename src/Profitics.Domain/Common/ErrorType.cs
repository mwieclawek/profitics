namespace Profitics.Domain.Common;

/// <summary>
/// Categorizes domain and application errors for clean HTTP / UI mapping without exceptions.
/// </summary>
public enum ErrorType
{
    Validation = 0,
    NotFound = 1,
    Conflict = 2,
    Security = 3,
    ExternalService = 4,
    Failure = 5
}
