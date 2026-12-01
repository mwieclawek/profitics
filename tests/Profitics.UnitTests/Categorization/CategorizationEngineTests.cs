using System.Reflection;
using FluentAssertions;
using Profitics.Application.Categorization;
using Profitics.Application.Common.Interfaces;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Categorization;

public sealed class CategorizationEngineTests
{
    private static readonly DateTime FixedUtc = new(2026, 10, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly string ValidSha256 = new('b', 64);

    [Fact]
    public async Task CategorizeAsync_WhenSupplierNipRuleMatches_ShouldTakePrecedenceOverProductKeywords()
    {
        // Arrange - UT-CAT-01
        var invoice = CreateInvoice("9990000014", "GastroHurt Sp. z o.o. - DEMO");
        invoice.AddLine(1, "Piwo rzemieślnicze IPA", "l", 30m, 10m, 300m, "23", 69m, 369m);

        var nipRule = CategorizationRule.Create(RuleType.SupplierNip, "9990000014", CostCategory.KitchenId, 100, FixedUtc).Value;
        var keywordRule = CategorizationRule.Create(RuleType.ProductKeyword, "Piwo", CostCategory.BarId, 1, FixedUtc).Value;

        var engine = CreateEngine(new[] { keywordRule, nipRule });

        // Act
        var decision = await engine.CategorizeAsync(invoice);

        // Assert
        decision.CategoryId.Should().Be(CostCategory.KitchenId);
        decision.Source.Should().Be(CategorizationSource.SupplierNipRule);
    }

    [Fact]
    public async Task CategorizeAsync_WithMultipleKeywordMatches_ShouldPickHighestAccumulatedNetWeight()
    {
        // Arrange - UT-CAT-02
        var invoice = CreateInvoice("9990000072", "Hurtownia Wielobranżowa MakroMix - DEMO");
        invoice.AddLine(1, "Wódka 0.7L", "szt.", 2m, 60m, 120m, "23", 27.60m, 147.60m);
        invoice.AddLine(2, "Rękawiczki nitrylowe", "op.", 10m, 45m, 450m, "23", 103.50m, 553.50m);

        var vodkaRule = CategorizationRule.Create(RuleType.ProductKeyword, "Wódka", CostCategory.BarId, 10, FixedUtc).Value;
        var glovesRule = CategorizationRule.Create(RuleType.ProductKeyword, "Rękawiczki", CostCategory.ChemicalsPackagingId, 20, FixedUtc).Value;

        var engine = CreateEngine(new[] { vodkaRule, glovesRule });

        // Act
        var decision = await engine.CategorizeAsync(invoice);

        // Assert
        decision.CategoryId.Should().Be(CostCategory.ChemicalsPackagingId);
        decision.Source.Should().Be(CategorizationSource.KeywordRule);
    }

    [Fact]
    public async Task CategorizeAsync_WhenKeywordWeightsTie_ShouldPickLowestCategoryDisplayOrder()
    {
        // Arrange
        var invoice = CreateInvoice("9990000072", "Hurtownia Wielobranżowa MakroMix - DEMO");
        invoice.AddLine(1, "Pozycja A", "szt.", 1m, 100m, 100m, "23", 23m, 123m);
        invoice.AddLine(2, "Pozycja B", "szt.", 1m, 100m, 100m, "23", 23m, 123m);

        var ruleHigherIdLowerDisplayOrder = CategorizationRule.Create(RuleType.ProductKeyword, "Pozycja A", CostCategory.OtherId, 10, FixedUtc).Value;
        AttachCategory(ruleHigherIdLowerDisplayOrder, new CostCategory(CostCategory.OtherId, CostCategory.OtherCode, "Inne", 0, true, displayOrder: 1));

        var ruleLowerIdHigherDisplayOrder = CategorizationRule.Create(RuleType.ProductKeyword, "Pozycja B", CostCategory.BarId, 5, FixedUtc).Value;
        AttachCategory(ruleLowerIdHigherDisplayOrder, new CostCategory(CostCategory.BarId, CostCategory.BarCode, "Bar", 2, true, displayOrder: 5));

        var engine = CreateEngine(new[] { ruleLowerIdHigherDisplayOrder, ruleHigherIdLowerDisplayOrder });

        // Act
        var decision = await engine.CategorizeAsync(invoice);

        // Assert
        decision.CategoryId.Should().Be(CostCategory.OtherId);
        decision.Source.Should().Be(CategorizationSource.KeywordRule);
    }

    [Fact]
    public async Task CategorizeAsync_WhenLineNetAmountIsZero_ShouldFallbackToUnitWeightOfOne()
    {
        // Arrange
        var invoice = CreateInvoice("9990000072", "Hurtownia Wielobranżowa MakroMix - DEMO");
        invoice.AddLine(1, "Kawa gratis", "op.", 1m, 0m, 0m, "23", 0m, 0m);

        var coffeeRule = CategorizationRule.Create(RuleType.ProductKeyword, "Kawa", CostCategory.BarId, 10, FixedUtc).Value;
        var engine = CreateEngine(new[] { coffeeRule });

        // Act
        var decision = await engine.CategorizeAsync(invoice);

        // Assert
        decision.CategoryId.Should().Be(CostCategory.BarId);
        decision.Source.Should().Be(CategorizationSource.KeywordRule);
    }

    [Fact]
    public async Task CategorizeAsync_WhenMatchingRulesAreInactive_ShouldSkipThemAndFallThrough()
    {
        // Arrange - UT-CAT-03
        var invoice = CreateInvoice("9990000014", "GastroHurt Sp. z o.o. - DEMO");
        invoice.AddLine(1, "Filet z łososia", "kg", 5m, 50m, 250m, "5", 12.50m, 262.50m);

        var inactiveNipRule = CategorizationRule.Create(RuleType.SupplierNip, "9990000014", CostCategory.KitchenId, 1, FixedUtc).Value;
        inactiveNipRule.SetActive(false);

        var inactiveKeywordRule = CategorizationRule.Create(RuleType.ProductKeyword, "łososia", CostCategory.KitchenId, 2, FixedUtc).Value;
        inactiveKeywordRule.SetActive(false);

        var engine = CreateEngine(new[] { inactiveNipRule, inactiveKeywordRule });

        // Act
        var decision = await engine.CategorizeAsync(invoice);

        // Assert
        decision.CategoryId.Should().Be(CostCategory.UnassignedId);
        decision.Source.Should().Be(CategorizationSource.FallbackUnassigned);
    }

    [Fact]
    public async Task CategorizeAsync_WhenNoRuleMatches_ShouldReturnFallbackUnassignedCategory()
    {
        // Arrange - UT-CAT-04
        var invoice = CreateInvoice("9990000072", "Hurtownia Wielobranżowa MakroMix - DEMO");
        invoice.AddLine(1, "Usługa konsultingowa XYZ", "usł.", 1m, 1000m, 1000m, "23", 230m, 1230m);

        var unrelatedNipRule = CategorizationRule.Create(RuleType.SupplierNip, "9990000014", CostCategory.KitchenId, 10, FixedUtc).Value;
        var unrelatedKeywordRule = CategorizationRule.Create(RuleType.ProductKeyword, "Kawa", CostCategory.BarId, 20, FixedUtc).Value;

        var engine = CreateEngine(new[] { unrelatedNipRule, unrelatedKeywordRule });

        // Act
        var decision = await engine.CategorizeAsync(invoice);

        // Assert
        decision.CategoryId.Should().Be(CostCategory.UnassignedId);
        decision.Source.Should().Be(CategorizationSource.FallbackUnassigned);
    }

    private static CategorizationEngine CreateEngine(IReadOnlyList<CategorizationRule> rules)
    {
        var repository = Substitute.For<ICategorizationRuleRepository>();
        repository.GetAllAsync(true, Arg.Any<CancellationToken>()).Returns(rules);

        ICategorizationStrategy[] strategies =
        [
            new FallbackCategorizationStrategy(),
            new ProductKeywordCategorizationStrategy(),
            new SupplierNipCategorizationStrategy()
        ];

        return new CategorizationEngine(repository, strategies);
    }

    private static Invoice CreateInvoice(string supplierNip, string supplierName)
    {
        var result = Invoice.Create(
            rawKsefNumber: null,
            xmlSha256Hash: ValidSha256,
            rawInvoiceNumber: "FV/2026/10/100",
            rawSupplierNip: supplierNip,
            supplierName: supplierName,
            rawBuyerNip: "9990000089",
            issueDate: new DateOnly(2026, 10, 10),
            saleDate: null,
            dueDate: new DateOnly(2026, 10, 24),
            isDueDateEstimated: false,
            currency: "PLN",
            totalNet: 1000m,
            totalVat: 230m,
            totalGross: 1230m,
            isInitiallyPaid: false,
            ingestionSource: IngestionSource.ManualUpload,
            rawXmlBlobPath: "2026/10/test.xml",
            utcNow: FixedUtc,
            todayLocalDate: new DateOnly(2026, 10, 10));

        return result.Value;
    }

    private static void AttachCategory(CategorizationRule rule, CostCategory category)
    {
        var property = typeof(CategorizationRule).GetProperty(
            nameof(CategorizationRule.TargetCategory),
            BindingFlags.Instance | BindingFlags.Public);
        property!.SetValue(rule, category);
    }
}
