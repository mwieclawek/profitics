using FluentAssertions;
using Profitics.Application.Categorization;
using Profitics.Application.Common.Interfaces;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Entities;
using Profitics.Domain.Enums;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Xunit;

namespace Profitics.UnitTests.Categorization;

public sealed class CategorizationRuleHandlersTests
{
    [Fact]
    public async Task CreateRule_ValidNipRule_NormalizesNipChecksDuplicatesAndSaves()
    {
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 8, 0, 0, TimeSpan.Zero));
        var ruleRepository = Substitute.For<ICategorizationRuleRepository>();
        var invoiceRepository = Substitute.For<IInvoiceRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();

        invoiceRepository.CategoryExistsAsync(CostCategory.KitchenId, Arg.Any<CancellationToken>()).Returns(true);
        invoiceRepository.GetCategoryNameAsync(CostCategory.KitchenId, Arg.Any<CancellationToken>()).Returns("Kuchnia");
        ruleRepository.ExistsActiveRuleAsync(RuleType.SupplierNip, "9990000014", Arg.Any<CancellationToken>()).Returns(false);

        var handler = new CreateCategorizationRuleCommandHandler(
            ruleRepository,
            invoiceRepository,
            unitOfWork,
            timeProvider);

        var result = await handler.HandleAsync(new CreateCategorizationRuleCommand(
            RuleType.SupplierNip,
            "PL 999-000-0014",
            CostCategory.KitchenId,
            Priority: 15));

        result.IsSuccess.Should().BeTrue();
        result.Value.Pattern.Should().Be("9990000014");
        result.Value.TargetCategoryName.Should().Be("Kuchnia");
        result.Value.Priority.Should().Be(15);
        result.Value.IsActive.Should().BeTrue();

        await ruleRepository.Received(1).AddAsync(Arg.Any<CategorizationRule>(), Arg.Any<CancellationToken>());
        await unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateRule_DuplicateActiveRule_ReturnsConflictError()
    {
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 10, 15, 8, 0, 0, TimeSpan.Zero));
        var ruleRepository = Substitute.For<ICategorizationRuleRepository>();
        var invoiceRepository = Substitute.For<IInvoiceRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();

        invoiceRepository.CategoryExistsAsync(CostCategory.BarId, Arg.Any<CancellationToken>()).Returns(true);
        ruleRepository.ExistsActiveRuleAsync(RuleType.ProductKeyword, "kawa", Arg.Any<CancellationToken>()).Returns(true);

        var handler = new CreateCategorizationRuleCommandHandler(
            ruleRepository,
            invoiceRepository,
            unitOfWork,
            timeProvider);

        var result = await handler.HandleAsync(new CreateCategorizationRuleCommand(
            RuleType.ProductKeyword,
            "kawa",
            CostCategory.BarId));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Categorization.DuplicateRule");
        result.Error.Type.Should().Be(ErrorType.Conflict);
        await unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Validator_InvalidNipPattern_ReportsValidationFailure()
    {
        var validator = new CreateCategorizationRuleCommandValidator();
        var command = new CreateCategorizationRuleCommand(
            RuleType.SupplierNip,
            "9990000050",
            CostCategory.KitchenId,
            Priority: 10);

        var validation = validator.Validate(command);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().Contain(e => e.PropertyName == nameof(CreateCategorizationRuleCommand.Pattern));
    }

    [Fact]
    public async Task ToggleAndDeleteRule_ValidRule_UpdatesAndDeletesSuccessfully()
    {
        var rule = CategorizationRule.Create(
            RuleType.ProductKeyword,
            "łosoś",
            CostCategory.KitchenId,
            10,
            new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)).Value;

        var ruleRepository = Substitute.For<ICategorizationRuleRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        ruleRepository.GetByIdAsync(rule.Id, Arg.Any<CancellationToken>()).Returns(rule);

        var toggleHandler = new ToggleCategorizationRuleCommandHandler(ruleRepository, unitOfWork);
        var toggleResult = await toggleHandler.HandleAsync(new ToggleCategorizationRuleCommand(rule.Id, IsActive: false));

        toggleResult.IsSuccess.Should().BeTrue();
        rule.IsActive.Should().BeFalse();

        var deleteHandler = new DeleteCategorizationRuleCommandHandler(ruleRepository, unitOfWork);
        var deleteResult = await deleteHandler.HandleAsync(new DeleteCategorizationRuleCommand(rule.Id));

        deleteResult.IsSuccess.Should().BeTrue();
        ruleRepository.Received(1).Remove(rule);
        await unitOfWork.Received(2).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetCostCategories_AndGetRules_ReturnMappedDtos()
    {
        var invoiceRepository = Substitute.For<IInvoiceRepository>();
        var ruleRepository = Substitute.For<ICategorizationRuleRepository>();

        IReadOnlyList<CostCategoryDto> categories =
        [
            new(CostCategory.KitchenId, CostCategory.KitchenCode, "Kuchnia", 1, true, 1)
        ];
        invoiceRepository.GetAllCategoriesAsync(Arg.Any<CancellationToken>()).Returns(categories);

        var rule = CategorizationRule.Create(
            RuleType.SupplierNip,
            "9990000014",
            CostCategory.KitchenId,
            10,
            new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)).Value;
        ruleRepository.GetAllAsync(true, Arg.Any<CancellationToken>()).Returns(new[] { rule });

        var categoriesHandler = new GetCostCategoriesQueryHandler(invoiceRepository);
        var rulesHandler = new GetCategorizationRulesQueryHandler(ruleRepository);

        var categoriesResult = await categoriesHandler.HandleAsync(new GetCostCategoriesQuery());
        var rulesResult = await rulesHandler.HandleAsync(new GetCategorizationRulesQuery(ActiveOnly: true));

        categoriesResult.IsSuccess.Should().BeTrue();
        categoriesResult.Value.Should().ContainSingle(c => c.Code == CostCategory.KitchenCode);

        rulesResult.IsSuccess.Should().BeTrue();
        rulesResult.Value.Should().ContainSingle(r => r.Pattern == "9990000014");
    }
}
