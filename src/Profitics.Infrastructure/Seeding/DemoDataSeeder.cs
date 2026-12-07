using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Profitics.Infrastructure.Seeding;

/// <summary>
/// Populates synthetic Polish HoReCa demo data (KSeF FA(2)/FA(3) invoices, supplier NIP rules,
/// partial payments, and 90-day GoPOS sales CSV) when DemoMode:Enabled is true and tables are empty.
/// </summary>
public sealed class DemoDataSeeder
{
    private readonly DemoModeOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly IInvoiceRepository _invoiceRepository;
    private readonly ICategorizationRuleRepository _ruleRepository;
    private readonly ISalesRepository _salesRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> _uploadInvoiceHandler;
    private readonly ICommandHandler<RecordPartialPaymentCommand, UnitValue> _partialPaymentHandler;
    private readonly ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto> _importCsvHandler;
    private readonly ILogger<DemoDataSeeder> _logger;

    public DemoDataSeeder(
        IOptions<DemoModeOptions> options,
        TimeProvider timeProvider,
        IInvoiceRepository invoiceRepository,
        ICategorizationRuleRepository ruleRepository,
        ISalesRepository salesRepository,
        IUnitOfWork unitOfWork,
        ICommandHandler<UploadInvoiceXmlCommand, ImportInvoiceResultDto> uploadInvoiceHandler,
        ICommandHandler<RecordPartialPaymentCommand, UnitValue> partialPaymentHandler,
        ICommandHandler<ImportGoPosCsvCommand, ImportSalesResultDto> importCsvHandler,
        ILogger<DemoDataSeeder> logger)
    {
        _options = options.Value;
        _timeProvider = timeProvider;
        _invoiceRepository = invoiceRepository;
        _ruleRepository = ruleRepository;
        _salesRepository = salesRepository;
        _unitOfWork = unitOfWork;
        _uploadInvoiceHandler = uploadInvoiceHandler;
        _partialPaymentHandler = partialPaymentHandler;
        _importCsvHandler = importCsvHandler;
        _logger = logger;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
        {
            _logger.LogDebug("DemoMode is disabled; skipping DemoDataSeeder.");
            return;
        }

        var today = PolishTimeHelper.GetToday(_timeProvider);

        if (!await _invoiceRepository.AnyInvoicesExistAsync(cancellationToken))
        {
            await SeedSupplierNipRulesAsync(cancellationToken);
            await SeedSyntheticInvoicesAsync(today, cancellationToken);
        }

        if (!await _salesRepository.AnySalesExistAsync(cancellationToken))
        {
            await SeedSyntheticSalesAsync(today, cancellationToken);
        }
    }

    private async Task SeedSupplierNipRulesAsync(CancellationToken cancellationToken)
    {
        // Note: 9990000072 (MakroMix) is intentionally NOT seeded as a SupplierNip rule
        // so ProductKeywordCategorizationStrategy demonstrates weighted keyword classification.
        (RuleType Type, string Pattern, int CategoryId, int Priority)[] demoRules =
        [
            (RuleType.SupplierNip, SyntheticKsefXmlGenerator.GastroHurtNip, CostCategory.KitchenId, 10),
            (RuleType.SupplierNip, SyntheticKsefXmlGenerator.BrowarNip, CostCategory.BarId, 10),
            (RuleType.SupplierNip, SyntheticKsefXmlGenerator.EkoEnergiaNip, CostCategory.UtilitiesId, 10),
            (RuleType.SupplierNip, SyntheticKsefXmlGenerator.KamienicaNip, CostCategory.RentFixedId, 10),
            (RuleType.SupplierNip, SyntheticKsefXmlGenerator.CzystyLokalNip, CostCategory.ChemicalsPackagingId, 10),
            (RuleType.ProductKeyword, "łosoś", CostCategory.KitchenId, 10),
            (RuleType.ProductKeyword, "masło", CostCategory.KitchenId, 11),
            (RuleType.ProductKeyword, "wołowin", CostCategory.KitchenId, 12),
            (RuleType.ProductKeyword, "mąka", CostCategory.KitchenId, 13),
            (RuleType.ProductKeyword, "oliwa", CostCategory.KitchenId, 14),
            (RuleType.ProductKeyword, "kawa", CostCategory.BarId, 20),
            (RuleType.ProductKeyword, "piwo", CostCategory.BarId, 21),
            (RuleType.ProductKeyword, "wino", CostCategory.BarId, 22),
            (RuleType.ProductKeyword, "tonik", CostCategory.BarId, 23),
            (RuleType.ProductKeyword, "rękawiczk", CostCategory.ChemicalsPackagingId, 30),
            (RuleType.ProductKeyword, "pojemnik", CostCategory.ChemicalsPackagingId, 31),
            (RuleType.ProductKeyword, "detergent", CostCategory.ChemicalsPackagingId, 32),
            (RuleType.ProductKeyword, "energia elektryczna", CostCategory.UtilitiesId, 40),
            (RuleType.ProductKeyword, "czynsz", CostCategory.RentFixedId, 50)
        ];

        var existingRules = await _ruleRepository.GetAllAsync(activeOnly: false, cancellationToken);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var addedCount = 0;

        foreach (var (ruleType, pattern, categoryId, priority) in demoRules)
        {
            var alreadyExists = existingRules.Any(r =>
                r.RuleType == ruleType &&
                string.Equals(r.Pattern, pattern, StringComparison.OrdinalIgnoreCase));

            if (alreadyExists)
            {
                continue;
            }

            var ruleResult = CategorizationRule.Create(ruleType, pattern, categoryId, priority, utcNow);
            if (ruleResult.IsFailure)
            {
                _logger.LogWarning("Failed to create demo rule '{Pattern}': {Error}", pattern, ruleResult.Error.Message);
                continue;
            }

            await _ruleRepository.AddAsync(ruleResult.Value, cancellationToken);
            addedCount++;
        }

        if (addedCount > 0)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Seeded {Count} demo SupplierNip categorization rules.", addedCount);
        }
    }

    private async Task SeedSyntheticInvoicesAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var documents = SyntheticKsefXmlGenerator.Generate(today);
        var importedCount = 0;

        foreach (var doc in documents)
        {
            var command = new UploadInvoiceXmlCommand(
                doc.FileName,
                doc.XmlBytes,
                doc.ExplicitKsefNumber,
                IngestionSource.DemoSeeder);

            var result = await _uploadInvoiceHandler.HandleAsync(command, cancellationToken);
            if (result.IsFailure)
            {
                _logger.LogWarning(
                    "Demo invoice seed skipped or failed for {FileName}: [{Code}] {Message}",
                    doc.FileName,
                    result.Error.Code,
                    result.Error.Message);
                continue;
            }

            importedCount++;

            if (doc.MarkAsPartiallyPaidInDemo && result.Value.PaymentStatus != PaymentStatus.Paid)
            {
                var partialAmount = decimal.Round(result.Value.TotalGross * 0.40m, 2, MidpointRounding.AwayFromZero);
                if (partialAmount > 0m)
                {
                    var paymentResult = await _partialPaymentHandler.HandleAsync(
                        new RecordPartialPaymentCommand(result.Value.InvoiceId, partialAmount),
                        cancellationToken);

                    if (paymentResult.IsFailure)
                    {
                        _logger.LogWarning(
                            "Failed to apply demo partial payment to invoice {InvoiceId}: {Error}",
                            result.Value.InvoiceId,
                            paymentResult.Error.Message);
                    }
                }
            }
        }

        _logger.LogInformation("DemoDataSeeder imported {Imported}/{Total} synthetic KSeF XML invoices.", importedCount, documents.Count);
    }

    private async Task SeedSyntheticSalesAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var csvBytes = SyntheticGoPosCsvGenerator.Generate(today);
        var command = new ImportGoPosCsvCommand("gopos-sprzedaz-demo-90dni.csv", csvBytes);

        var result = await _importCsvHandler.HandleAsync(command, cancellationToken);
        if (result.IsFailure)
        {
            _logger.LogWarning(
                "Demo GoPOS CSV seed failed: [{Code}] {Message}",
                result.Error.Code,
                result.Error.Message);
            return;
        }

        _logger.LogInformation(
            "DemoDataSeeder imported GoPOS CSV batch {BatchId}: {TotalRows} rows ({Inserted} inserted, {Updated} updated, {Unmapped} unmapped).",
            result.Value.BatchId,
            result.Value.TotalRowsParsed,
            result.Value.InsertedCount,
            result.Value.UpdatedCount,
            result.Value.UnmappedProductCount);
    }
}
