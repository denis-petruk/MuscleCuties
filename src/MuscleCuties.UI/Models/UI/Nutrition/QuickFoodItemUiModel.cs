
using MuscleCuties.UI.Models.UI.Common;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>A quick-add row with its own selection state, so the list can show a checkmark without</summary>
/// rebuilding the items.</summary>
public partial class QuickFoodItemUiModel : ObservableObject
{
    private readonly Action<QuickFoodItemUiModel>? _onSelectionChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionAccessibilityText), nameof(SelectionStateText))]
    private bool _isSelected;

    /// <summary>Wraps a quick add and optionally reports selection changes back to the owning view model.</summary>
    public QuickFoodItemUiModel(QuickFood item, Action<QuickFoodItemUiModel>? onSelectionChanged = null)
    {
        Item = item;
        _onSelectionChanged = onSelectionChanged;
    }

    /// <summary>The quick food this row presents.</summary>
    public QuickFood Item { get; }

    private TileArt? _picture;

    /// <summary>The food's own drawing, shown at the row's left.</summary>
    public TileArt Picture => _picture ??=
        FoodTileArt.ForProduct(Item.CatalogFoodSeedCode, Item.Name, Item.Category);

    /// <summary>S01: the visual checkmark alone does not communicate selection to VoiceOver.</summary>
    public string SelectionAccessibilityText =>
        $"{DisplayName} — {SelectionStateText}";

    /// <summary>Selection is a state trait of the row, not part of its name.</summary>
    public string SelectionStateText =>
        UiTextCatalog.Get(IsSelected
            ? "Nutrition_QuickFood_Selected"
            : "Nutrition_QuickFood_NotSelected");

    /// <summary>The calories of the food's amount, as the row shows them.</summary>
    public string CaloriesText => DisplayFormat.Calories(Calories);

    /// <summary>The row read as one phrase: the food, its amount and its calories.</summary>
    public string RowAccessibilityText => $"{DisplayName}, {Detail}, {DisplayFormat.Calories(Calories)}";

    /// <summary>Food name shown in the row.</summary>
    public string Name => Item.Name;

    /// <summary>The name as it is shown: in her language when known, an outside name without its USDA tail. The logged name is <see cref="Name"/>.</summary>
    public string DisplayName => UiTextCatalog.TranslateRuntimeText(LoggedMealName.Display(PlanFoodLookup.DisplayFoodName(Item.Name)));
    /// <summary>The serving size in the food's unit.</summary>
    public double ServingSize => Item.ServingSize;
    /// <summary>The unit the serving is measured in.</summary>
    public string ServingUnit => Item.ServingUnit;
    /// <summary>How many servings the entry counts.</summary>
    public double ServingsCount => Item.ServingsCount;
    /// <summary>The calories in the serving.</summary>
    public double Calories => Item.Calories;
    /// <summary>The protein in the serving.</summary>
    public double Protein => Item.Protein;
    /// <summary>The carbs in the serving.</summary>
    public double Carbs => Item.Carbs;
    /// <summary>The fat in the serving.</summary>
    public double Fat => Item.Fat;
    /// <summary>The logged amount. The server words a serving in English, so the app writes that one itself.</summary>
    public string Detail => string.Equals(Item.ServingUnit?.Trim(), "serving", StringComparison.OrdinalIgnoreCase)
        ? UiTextCatalog.Format("Nutrition_FoodLog_ServingsFormat", DisplayFormat.Decimal2(ServingsCount))
        : Item.Detail;
    /// <summary>The catalog id of the source food.</summary>
    public Guid? SourceId => Item.SourceId;
    /// <summary>The ingredient food id when this is part of a recipe.</summary>
    public int? IngredientFoodItemId => Item.IngredientFoodItemId;
    /// <summary>The ingredients when the food is a composed recipe.</summary>
    public IReadOnlyList<FoodHistoryIngredient> Ingredients => Item.Ingredients;

    /// <summary>Refreshes the selection visuals when the row is toggled.</summary>
    partial void OnIsSelectedChanged(bool value)
    {
        _onSelectionChanged?.Invoke(this);
    }
}
