namespace Profitics.Domain.Enums;

/// <summary>
/// Normalized HoReCa sales classification for GoPOS POS line items.
/// Only Kitchen and Bar contribute to Food Cost % and Beverage Cost % denominators.
/// </summary>
public enum SalesCategory
{
    Unmapped = 0,
    Kitchen = 1,
    Bar = 2,
    Packaging = 3,
    Excluded = 4
}
