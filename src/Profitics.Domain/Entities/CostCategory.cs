using Profitics.Domain.Common;

namespace Profitics.Domain.Entities;

/// <summary>
/// Cost category used to classify purchase invoices and correlate them with GoPOS sales groups.
/// </summary>
public sealed class CostCategory : Entity<int>
{
    public const int KitchenId = 1;
    public const int BarId = 2;
    public const int UtilitiesId = 3;
    public const int RentFixedId = 4;
    public const int ChemicalsPackagingId = 5;
    public const int OtherId = 6;
    public const int UnassignedId = 7;

    public const string KitchenCode = "KITCHEN";
    public const string BarCode = "BAR";
    public const string UtilitiesCode = "UTILITIES";
    public const string RentFixedCode = "RENT_FIXED";
    public const string ChemicalsPackagingCode = "CHEMICALS_PACKAGING";
    public const string OtherCode = "OTHER";
    public const string UnassignedCode = "UNASSIGNED";

    private CostCategory() { }

    public CostCategory(int id, string code, string name, int salesGroupCorrelation, bool isSystem, int displayOrder)
    {
        Id = id;
        Code = code;
        Name = name;
        SalesGroupCorrelation = salesGroupCorrelation;
        IsSystem = isSystem;
        DisplayOrder = displayOrder;
    }

    public string Code { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    /// <summary>
    /// 0 = None, 1 = Kitchen (Food Cost %), 2 = Bar (Beverage Cost %).
    /// </summary>
    public int SalesGroupCorrelation { get; private set; }

    public bool IsSystem { get; private set; }

    public int DisplayOrder { get; private set; }
}
