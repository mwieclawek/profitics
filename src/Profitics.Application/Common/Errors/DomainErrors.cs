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
