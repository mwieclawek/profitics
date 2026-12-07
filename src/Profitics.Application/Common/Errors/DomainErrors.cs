using Profitics.Domain.Common;

namespace Profitics.Application.Common.Errors;

public static class DomainErrors
{
    public static class Invoice
    {
        public static Error NotFound(Guid id) =>
            new("Invoice.NotFound", $"Invoice with ID '{id}' was not found.", ErrorType.NotFound);

        public static Error DuplicateXmlHash(string hash) =>
            new("Invoice.DuplicateXmlHash", $"Invoice with XML SHA-256 '{hash}' has already been imported.", ErrorType.Conflict);

        public static Error DuplicateKsefNumber(string ksefNumber) =>
            new("Invoice.DuplicateKsefNumber", $"Invoice with KSeF number '{ksefNumber}' has already been imported.", ErrorType.Conflict);

        public static Error EmptyFile =>
            new("Invoice.EmptyFile", "Uploaded XML file is empty.", ErrorType.Validation);

        public static Error FileTooLarge(long maxBytes) =>
            new("Invoice.FileTooLarge", $"XML file exceeds maximum allowed size of {maxBytes / (1024 * 1024)} MB.", ErrorType.Validation);
    }

    public static class KsefXml
    {
        public static Error SecurityViolation(string detail) =>
            new("KsefXml.SecurityViolation", $"XML security check failed: {detail}", ErrorType.Security);

        public static Error InvalidStructure(string detail) =>
            new("KsefXml.InvalidStructure", $"Invalid KSeF XML structure: {detail}", ErrorType.Validation);

        public static Error UnsupportedSchema(string? schema) =>
            new("KsefXml.UnsupportedSchema", $"Unsupported KSeF schema '{schema ?? "unknown"}'. Supported schemas: FA (2), FA (3).", ErrorType.Validation);
    }

    public static class Storage
    {
        public static Error UploadFailed(string detail) =>
            new("Storage.UploadFailed", $"Failed to store artifact in Blob Storage: {detail}", ErrorType.ExternalService);
    }

    public static class KsefApi
    {
        public static Error SyncFailed(string detail) =>
            new("KsefApi.SyncFailed", $"KSeF 2.0 synchronization failed: {detail}", ErrorType.ExternalService);

        public static Error AuthenticationFailed(string detail) =>
            new("KsefApi.AuthenticationFailed", $"KSeF 2.0 authentication failed: {detail}", ErrorType.ExternalService);

        public static Error NotConfigured =>
            new("KsefApi.NotConfigured", "KSeF integration is not configured yet. Configure NIP and credentials in Settings / KSeF first.", ErrorType.Validation);

        public static Error SyncAlreadyRunning =>
            new("KsefApi.SyncAlreadyRunning", "Synchronizacja KSeF jest już uruchomiona lub oczekuje w kolejce.", ErrorType.Conflict);

        public static Error InvalidDateRange(string detail) =>
            new("KsefApi.InvalidDateRange", detail, ErrorType.Validation);
    }

    public static class Auth
    {
        public static Error InvalidCredentials =>
            new("Auth.InvalidCredentials", "Nieprawidłowy adres e-mail lub hasło.", ErrorType.Validation);

        public static Error UserInactive =>
            new("Auth.UserInactive", "Konto użytkownika jest nieaktywne.", ErrorType.Validation);

        public static Error InvalidCurrentPassword =>
            new("Auth.InvalidCurrentPassword", "Obecne hasło jest nieprawidłowe.", ErrorType.Validation);

        public static Error WeakPassword =>
            new("Auth.WeakPassword", "Nowe hasło musi mieć co najmniej 8 znaków.", ErrorType.Validation);

        public static Error UserNotFound =>
            new("Auth.UserNotFound", "Użytkownik nie istnieje.", ErrorType.NotFound);
    }

    public static class KsefConfig
    {
        public static Error NotFound =>
            new("KsefConfig.NotFound", "Konfiguracja KSeF nie została jeszcze zapisana.", ErrorType.NotFound);

        public static Error MissingToken =>
            new("KsefConfig.MissingToken", "Wklej token autoryzacyjny KSeF.", ErrorType.Validation);

        public static Error MissingCertificate =>
            new("KsefConfig.MissingCertificate", "Prześlij plik certyfikatu (.p12 / .pfx) i podaj hasło.", ErrorType.Validation);
    }

    public static class Categorization
    {
        public static Error CategoryNotFound(int categoryId) =>
            new("Categorization.CategoryNotFound", $"Cost category '{categoryId}' does not exist.", ErrorType.NotFound);

        public static Error RuleNotFound(Guid ruleId) =>
            new("Categorization.RuleNotFound", $"Categorization rule '{ruleId}' was not found.", ErrorType.NotFound);

        public static Error DuplicateRule =>
            new("Categorization.DuplicateRule", "An identical active categorization rule already exists.", ErrorType.Conflict);
    }

    public static class SalesCsv
    {
        public static Error EmptyFile =>
            new("SalesCsv.EmptyFile", "Uploaded CSV file is empty.", ErrorType.Validation);

        public static Error DuplicateFile(string hash) =>
            new("SalesCsv.DuplicateFile", $"CSV file with SHA-256 '{hash}' has already been imported.", ErrorType.Conflict);

        public static Error MissingRequiredColumn(string columnName) =>
            new("SalesCsv.MissingRequiredColumn", $"Required CSV column '{columnName}' could not be located.", ErrorType.Validation);

        public static Error InvalidRow(int rowNumber, string detail) =>
            new("SalesCsv.InvalidRow", $"CSV row {rowNumber} is invalid: {detail}", ErrorType.Validation);

        public static Error RuleNotFound(Guid ruleId) =>
            new("SalesCsv.RuleNotFound", $"Sales product rule '{ruleId}' was not found.", ErrorType.NotFound);
    }
}
