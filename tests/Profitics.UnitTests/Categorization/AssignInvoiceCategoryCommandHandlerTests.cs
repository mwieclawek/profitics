using FluentAssertions;
using Profitics.Application.Categorization;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Categorization;

public sealed class AssignInvoiceCategoryCommandHandlerTests
{
    private static readonly DateTimeOffset FixedOffset = new(2026, 10, 15, 9, 30, 0, TimeSpan.Zero);
    private static readonly string ValidSha256 = new('c', 64);

    [Fact]
    public async Task HandleAsync_WithCreateSupplierRuleTrueAndNoExistingRule_ShouldOverrideCategoryAndCreateNipRuleAtPriority10()
    {
        // Arrange - UT-CAT-05
        var invoice = CreateSampleInvoice("9990000037");
        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var ruleRepo = Substitute.For<ICategorizationRuleRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var timeProvider = new FakeTimeProvider(FixedOffset);

        invoiceRepo.GetByIdAsync(invoice.Id, Arg.Any<CancellationToken>()).Returns(invoice);
        invoiceRepo.CategoryExistsAsync(CostCategory.UtilitiesId, Arg.Any<CancellationToken>()).Returns(true);
        ruleRepo.ExistsActiveRuleAsync(RuleType.SupplierNip, "9990000037", Arg.Any<CancellationToken>()).Returns(false);

        var handler = new AssignInvoiceCategoryCommandHandler(invoiceRepo, ruleRepo, unitOfWork, timeProvider);
        var command = new AssignInvoiceCategoryCommand(invoice.Id, CostCategory.UtilitiesId, CreateSupplierRule: true);

        // Act
        var result = await handler.HandleAsync(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        invoice.CategoryId.Should().Be(CostCategory.UtilitiesId);
        invoice.CategorizationSource.Should().Be(CategorizationSource.ManualOverride);
        invoice.UpdatedAtUtc.Should().Be(FixedOffset.UtcDateTime);

        await ruleRepo.Received(1).AddAsync(
            Arg.Is<CategorizationRule>(r =>
                r.RuleType == RuleType.SupplierNip
                && r.Pattern == "9990000037"
                && r.TargetCategoryId == CostCategory.UtilitiesId
                && r.Priority == 10
                && r.IsActive),
            Arg.Any<CancellationToken>());

        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_WithCreateSupplierRuleTrueWhenActiveRuleAlreadyExists_ShouldNotCreateDuplicateRule()
    {
        // Arrange
        var invoice = CreateSampleInvoice("9990000037");
        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var ruleRepo = Substitute.For<ICategorizationRuleRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var timeProvider = new FakeTimeProvider(FixedOffset);

        invoiceRepo.GetByIdAsync(invoice.Id, Arg.Any<CancellationToken>()).Returns(invoice);
        invoiceRepo.CategoryExistsAsync(CostCategory.UtilitiesId, Arg.Any<CancellationToken>()).Returns(true);
        ruleRepo.ExistsActiveRuleAsync(RuleType.SupplierNip, "9990000037", Arg.Any<CancellationToken>()).Returns(true);

        var handler = new AssignInvoiceCategoryCommandHandler(invoiceRepo, ruleRepo, unitOfWork, timeProvider);
        var command = new AssignInvoiceCategoryCommand(invoice.Id, CostCategory.UtilitiesId, CreateSupplierRule: true);

        // Act
        var result = await handler.HandleAsync(command, CancellationToken.None);

        // Assert
        result.IsSuccess.Should().BeTrue();
        invoice.CategoryId.Should().Be(CostCategory.UtilitiesId);
        invoice.CategorizationSource.Should().Be(CategorizationSource.ManualOverride);
        await ruleRepo.DidNotReceive().AddAsync(Arg.Any<CategorizationRule>(), Arg.Any<CancellationToken>());
        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_WhenInvoiceNotFound_ShouldReturnNotFoundFailure()
    {
        // Arrange
        var missingId = Guid.NewGuid();
        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var ruleRepo = Substitute.For<ICategorizationRuleRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var timeProvider = new FakeTimeProvider(FixedOffset);

        invoiceRepo.GetByIdAsync(missingId, Arg.Any<CancellationToken>()).Returns((Invoice?)null);

        var handler = new AssignInvoiceCategoryCommandHandler(invoiceRepo, ruleRepo, unitOfWork, timeProvider);

        // Act
        var result = await handler.HandleAsync(new AssignInvoiceCategoryCommand(missingId, CostCategory.UtilitiesId));

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Invoice.NotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        await unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_WhenCategoryDoesNotExist_ShouldReturnCategoryNotFoundFailure()
    {
        // Arrange
        var invoice = CreateSampleInvoice("9990000037");
        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var ruleRepo = Substitute.For<ICategorizationRuleRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var timeProvider = new FakeTimeProvider(FixedOffset);

        invoiceRepo.GetByIdAsync(invoice.Id, Arg.Any<CancellationToken>()).Returns(invoice);
        invoiceRepo.CategoryExistsAsync(999, Arg.Any<CancellationToken>()).Returns(false);

        var handler = new AssignInvoiceCategoryCommandHandler(invoiceRepo, ruleRepo, unitOfWork, timeProvider);

        // Act
        var result = await handler.HandleAsync(new AssignInvoiceCategoryCommand(invoice.Id, 999));

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Categorization.CategoryNotFound");
        result.Error.Type.Should().Be(ErrorType.NotFound);
        await unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateCategorizationRule_WhenDuplicateActiveRuleExists_ShouldReturnConflictFailure()
    {
        // Arrange
        var invoiceRepo = Substitute.For<IInvoiceRepository>();
        var ruleRepo = Substitute.For<ICategorizationRuleRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var timeProvider = new FakeTimeProvider(FixedOffset);

        invoiceRepo.CategoryExistsAsync(CostCategory.KitchenId, Arg.Any<CancellationToken>()).Returns(true);
        ruleRepo.ExistsActiveRuleAsync(RuleType.SupplierNip, "9990000014", Arg.Any<CancellationToken>()).Returns(true);

        var handler = new CreateCategorizationRuleCommandHandler(ruleRepo, invoiceRepo, unitOfWork, timeProvider);
        var command = new CreateCategorizationRuleCommand(RuleType.SupplierNip, "PL 999-000-0014", CostCategory.KitchenId, 10);

        // Act
        var result = await handler.HandleAsync(command);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Categorization.DuplicateRule");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        await ruleRepo.DidNotReceive().AddAsync(Arg.Any<CategorizationRule>(), Arg.Any<CancellationToken>());
        await unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    private static Invoice CreateSampleInvoice(string supplierNip) =>
        Invoice.Create(
            rawKsefNumber: null,
            xmlSha256Hash: ValidSha256,
            rawInvoiceNumber: "FV/2026/10/200",
            rawSupplierNip: supplierNip,
            supplierName: "EkoEnergia Dystrybucja Sp. z o.o. - DEMO",
            rawBuyerNip: "9990000089",
            issueDate: new DateOnly(2026, 10, 10),
            saleDate: null,
            dueDate: new DateOnly(2026, 10, 24),
            isDueDateEstimated: false,
            currency: "PLN",
            totalNet: 500m,
            totalVat: 115m,
            totalGross: 615m,
            isInitiallyPaid: false,
            ingestionSource: IngestionSource.ManualUpload,
            rawXmlBlobPath: "2026/10/energy.xml",
            utcNow: FixedOffset.UtcDateTime,
            todayLocalDate: new DateOnly(2026, 10, 10)).Value;
}
