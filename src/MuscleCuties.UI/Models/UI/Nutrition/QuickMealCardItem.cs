using MuscleCuties.UI.Models.UI.Common;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>One food card in the B28 Add meal sheet: a real saved meal or recent food with its per-serving macros.</summary>
public partial class QuickMealCardItem : ObservableObject
{
    /// <summary>Name shown on the card and in the receipt.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>The food's name without its portion, as the diary saves it.</summary>
    public string FoodName { get; init; } = string.Empty;
    /// <summary>Grams or servings the card's calories belong to.</summary>
    public float PortionAmount { get; init; } = 1f;
    /// <summary>True when the portion is a weight; a saved meal counts in servings.</summary>
    public bool IsInGrams { get; init; }
    /// <summary>The same food has the same key on every list of the sheet.</summary>
    public string Key => CatalogFoodSeedCode ?? FoodName;
    /// <summary>Localized calories and protein line.</summary>
    public string Detail { get; set; } = string.Empty;
    /// <summary>Localized accessible name for the card.</summary>
    public string AccessibilityText { get; set; } = string.Empty;
    /// <summary>Seed code of the one catalog food behind the card; null for templates, typed and custom foods.</summary>
    public string? CatalogFoodSeedCode { get; init; }
    /// <summary>The food's drawing, a saved dish's main foods, or the bowl; never a letter.</summary>
    public TileArt Picture => _picture ??= CatalogFoodSeedCode is null ? FoodTileArt.ForLoggedMeal(Name) : FoodTileArt.ForFood(CatalogFoodSeedCode);
    private TileArt? _picture;
    /// <summary>Calories the card logs.</summary>
    public float Calories { get; set; }
    /// <summary>Protein grams the card logs.</summary>
    public float Protein { get; set; }
    /// <summary>Carbohydrate grams the card logs.</summary>
    public float Carbs { get; set; }
    /// <summary>Fat grams the card logs.</summary>
    public float Fats { get; set; }
    /// <summary>True when the food is among those the save action logs.</summary>
    [ObservableProperty] private bool _isSelected;
}
