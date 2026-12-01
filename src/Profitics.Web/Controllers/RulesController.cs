using Profitics.Application.Common.Messaging;
using Profitics.Application.Common.Models;
using Profitics.Application.Common.Requests;
using Profitics.Domain.Common;
using Profitics.Domain.Enums;
using Profitics.Web.Models;
using Microsoft.AspNetCore.Mvc;

namespace Profitics.Web.Controllers;

/// <summary>
/// Manages KSeF invoice categorization rules, GoPOS sales product mapping rules,
/// and 1-click assignment of unmapped POS items.
/// </summary>
public sealed class RulesController : Controller
{
    private readonly IQueryHandler<GetCostCategoriesQuery, IReadOnlyList<CostCategoryDto>> _categoriesHandler;
    private readonly IQueryHandler<GetCategorizationRulesQuery, IReadOnlyList<CategorizationRuleDto>> _categorizationRulesHandler;
    private readonly IQueryHandler<GetSalesProductRulesQuery, IReadOnlyList<SalesProductRuleDto>> _salesRulesHandler;
    private readonly IQueryHandler<GetUnmappedSalesProductsQuery, IReadOnlyList<UnmappedProductDto>> _unmappedProductsHandler;
    private readonly ICommandHandler<CreateCategorizationRuleCommand, CategorizationRuleDto> _createCategorizationRuleHandler;
    private readonly ICommandHandler<ToggleCategorizationRuleCommand, UnitValue> _toggleCategorizationRuleHandler;
    private readonly ICommandHandler<DeleteCategorizationRuleCommand, UnitValue> _deleteCategorizationRuleHandler;
    private readonly ICommandHandler<UpsertSalesProductRuleCommand, SalesProductRuleDto> _upsertSalesRuleHandler;
    private readonly ICommandHandler<DeleteSalesProductRuleCommand, UnitValue> _deleteSalesRuleHandler;

    public RulesController(
        IQueryHandler<GetCostCategoriesQuery, IReadOnlyList<CostCategoryDto>> categoriesHandler,
        IQueryHandler<GetCategorizationRulesQuery, IReadOnlyList<CategorizationRuleDto>> categorizationRulesHandler,
        IQueryHandler<GetSalesProductRulesQuery, IReadOnlyList<SalesProductRuleDto>> salesRulesHandler,
        IQueryHandler<GetUnmappedSalesProductsQuery, IReadOnlyList<UnmappedProductDto>> unmappedProductsHandler,
        ICommandHandler<CreateCategorizationRuleCommand, CategorizationRuleDto> createCategorizationRuleHandler,
        ICommandHandler<ToggleCategorizationRuleCommand, UnitValue> toggleCategorizationRuleHandler,
        ICommandHandler<DeleteCategorizationRuleCommand, UnitValue> deleteCategorizationRuleHandler,
        ICommandHandler<UpsertSalesProductRuleCommand, SalesProductRuleDto> upsertSalesRuleHandler,
        ICommandHandler<DeleteSalesProductRuleCommand, UnitValue> deleteSalesRuleHandler)
    {
        _categoriesHandler = categoriesHandler;
        _categorizationRulesHandler = categorizationRulesHandler;
        _salesRulesHandler = salesRulesHandler;
        _unmappedProductsHandler = unmappedProductsHandler;
        _createCategorizationRuleHandler = createCategorizationRuleHandler;
        _toggleCategorizationRuleHandler = toggleCategorizationRuleHandler;
        _deleteCategorizationRuleHandler = deleteCategorizationRuleHandler;
        _upsertSalesRuleHandler = upsertSalesRuleHandler;
        _deleteSalesRuleHandler = deleteSalesRuleHandler;
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken = default)
    {
        var categoriesResult = await _categoriesHandler.HandleAsync(new GetCostCategoriesQuery(), cancellationToken);
        var catRulesResult = await _categorizationRulesHandler.HandleAsync(new GetCategorizationRulesQuery(ActiveOnly: false), cancellationToken);
        var salesRulesResult = await _salesRulesHandler.HandleAsync(new GetSalesProductRulesQuery(ActiveOnly: false), cancellationToken);
        var unmappedResult = await _unmappedProductsHandler.HandleAsync(new GetUnmappedSalesProductsQuery(), cancellationToken);

        var viewModel = new RulesViewModel
        {
            CostCategories = categoriesResult.IsSuccess ? categoriesResult.Value : [],
            CategorizationRules = catRulesResult.IsSuccess ? catRulesResult.Value : [],
            SalesRules = salesRulesResult.IsSuccess ? salesRulesResult.Value : [],
            UnmappedProducts = unmappedResult.IsSuccess ? unmappedResult.Value : []
        };

        return View(viewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateCategorizationRule(
        RuleType ruleType,
        string? pattern,
        int targetCategoryId,
        int priority = 100,
        CancellationToken cancellationToken = default)
    {
        var result = await _createCategorizationRuleHandler.HandleAsync(
            new CreateCategorizationRuleCommand(ruleType, pattern ?? string.Empty, targetCategoryId, priority),
            cancellationToken);

        if (result.IsSuccess)
        {
            TempData["SuccessMessage"] =
                $"Dodano regułę kategoryzacji faktur ({PolishUiFormatter.GetRuleTypeLabel(result.Value.RuleType)}: {result.Value.Pattern}).";
        }
        else
        {
            TempData["ErrorMessage"] = $"Nie udało się dodać reguły faktur: {result.Error.Message}";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleCategorizationRule(
        Guid id,
        bool isActive,
        CancellationToken cancellationToken = default)
    {
        var result = await _toggleCategorizationRuleHandler.HandleAsync(
            new ToggleCategorizationRuleCommand(id, isActive),
            cancellationToken);

        if (result.IsSuccess)
        {
            TempData["SuccessMessage"] = isActive ? "Reguła została aktywowana." : "Reguła została dezaktywowana.";
        }
        else
        {
            TempData["ErrorMessage"] = $"Nie udało się zmienić statusu reguły: {result.Error.Message}";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCategorizationRule(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var result = await _deleteCategorizationRuleHandler.HandleAsync(
            new DeleteCategorizationRuleCommand(id),
            cancellationToken);

        if (result.IsSuccess)
        {
            TempData["SuccessMessage"] = "Usunięto regułę kategoryzacji faktur.";
        }
        else
        {
            TempData["ErrorMessage"] = $"Nie udało się usunąć reguły: {result.Error.Message}";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpsertSalesRule(
        SalesRuleMatchType matchType,
        string? pattern,
        SalesCategory targetSalesCategory,
        int priority = 100,
        CancellationToken cancellationToken = default)
    {
        var result = await _upsertSalesRuleHandler.HandleAsync(
            new UpsertSalesProductRuleCommand(matchType, pattern ?? string.Empty, targetSalesCategory, priority),
            cancellationToken);

        if (result.IsSuccess)
        {
            var (label, _) = PolishUiFormatter.GetSalesCategoryBadge(result.Value.TargetSalesCategory);
            TempData["SuccessMessage"] =
                $"Zapisano regułę GoPOS ('{result.Value.Pattern}' → {label}) i zaktualizowano nieprzypisane pozycje sprzedaży.";
        }
        else
        {
            TempData["ErrorMessage"] = $"Nie udało się zapisać reguły GoPOS: {result.Error.Message}";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSalesRule(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var result = await _deleteSalesRuleHandler.HandleAsync(
            new DeleteSalesProductRuleCommand(id),
            cancellationToken);

        if (result.IsSuccess)
        {
            TempData["SuccessMessage"] = "Usunięto regułę produktu GoPOS.";
        }
        else
        {
            TempData["ErrorMessage"] = $"Nie udało się usunąć reguły GoPOS: {result.Error.Message}";
        }

        return RedirectToAction(nameof(Index));
    }
}
