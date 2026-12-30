using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>One day in the diary's week strip, carrying its own selected state.</summary>
public partial class DateStripDayItem : ObservableObject
{
    [ObservableProperty] private bool _isSelected;

    /// <summary>Builds the cell's labels once, so scrolling the strip does not reformat them.</summary>
    public DateStripDayItem(DateOnly date, bool isToday)
    {
        Date = date;
        DayName = DisplayFormat.DayOfWeekShortCapitalised(date.ToDateTime(TimeOnly.MinValue));
        DayNumber = DisplayFormat.DayNumber(date);
        IsToday = isToday;
    }

    /// <summary>The day this strip cell shows.</summary>
    public DateOnly Date { get; }
    /// <summary>The cell's weekday name.</summary>
    public string DayName { get; }
    /// <summary>The cell's day of the month.</summary>
    public string DayNumber { get; }
    /// <summary>True when the cell is today.</summary>
    public bool IsToday { get; }

    /// <summary>True when the cell shows the today marker.</summary>
    public bool ShowTodayDot => IsToday && !IsSelected;

    /// <summary>Spoken label for the cell: the date, plus "today" when it is.</summary>
    public string AccessibilityDescription => IsToday
        ? $"{DisplayFormat.DayMonthWithWeekday(Date)}, {UiTextCatalog.Get("Common_Today")}"
        : DisplayFormat.DayMonthWithWeekday(Date);

    /// <summary>Zero-based slot in the visible week strip.</summary>
    public int Position { get; set; }

    /// <summary>Refreshes the marker when the cell's selection changes.</summary>
    partial void OnIsSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowTodayDot));
    }
}

/// <summary>One row of the diary: the dish or food that was logged, under the name of its meal. Without an entry the row
/// only holds its place while another day loads.</summary>
public sealed record DiaryMealRow(MealType MealType, FoodLogEntry? Entry, bool IsWholeMeal, bool IsFirstOfMeal)
{
    private const string Blank = "\u00A0";
    private string MealName => UiTextCatalog.Get($"Nutrition_MealType_{MealType}");
    /// <summary>The meal, said once above its first food.</summary>
    public string Heading => IsFirstOfMeal ? MealName : string.Empty;
    /// <summary>The dish or the food, in the words of the menu.</summary>
    public string Title => Entry?.DisplayName ?? Blank;
    /// <summary>Calories and protein, as on the menu; the amount follows for a single food.</summary>
    public string DetailText => Entry is null ? Blank : IsWholeMeal
        ? Totals(Entry)
        : DisplayFormat.Joined(Totals(Entry), Entry.AmountText);
    /// <summary>What a screen reader says for the row.</summary>
    public string AccessibilityText => Entry is null ? MealName : $"{MealName}, {Title}, {DetailText}";
    /// <summary>The picture of the dish or food.</summary>
    public TileArt? Picture => Entry?.Picture;
    /// <summary>The outline of the meal, for a row without a picture.</summary>
    public string MealTypeIconData => MealTypeVisuals.GetIconData(MealType.ToString());

    private static string Totals(FoodLogEntry entry) => UiTextCatalog.Format("Nutrition_MealCards_DetailFormat",
        DisplayFormat.WholeNumber(entry.Calories), DisplayFormat.WholeNumber(entry.Protein));
}

/// <summary>One meal's card in the diary: its totals, the single line that names what was eaten, and</summary>
/// whether the meal can be edited as one unit or must be opened row by row.</summary>
public partial class MealSectionUiGroup : ObservableObject
{
    private const int MaxSummaryIngredients = 4;

    [ObservableProperty] private bool _hasItems;

    [ObservableProperty] private string _summaryText = "0 kcal";

    [ObservableProperty] private string _timeText = string.Empty;

    [ObservableProperty] private string _caloriesText = "0 kcal";

    [ObservableProperty] private string _macrosText = "P 0g · C 0g · F 0g";

    [ObservableProperty] private bool _canEditMeal;

    [ObservableProperty] private string _cardName = string.Empty;

    [ObservableProperty] private string _ingredientsText = string.Empty;

    [ObservableProperty] private bool _showItemRows;

    /// <summary>Creates the section for a meal type; its items are added afterwards.</summary>
    public MealSectionUiGroup(MealType mealType, string title)
    {
        MealType = mealType;
        Title = title;
    }

    /// <summary>The meal this section groups.</summary>
    public MealType MealType { get; }
    /// <summary>The section's heading.</summary>
    public string Title { get; }
    /// <summary>Outline glyph for the section's meal type.</summary>
    public string MealTypeIconData => MealTypeVisuals.GetIconData(MealType.ToString());

    /// <summary>The entries in this section.</summary>
    public ObservableCollection<FoodLogEntry> Items { get; } = [];

    /// <summary>Empties the card while another day loads: its name and place stay, its figures are blank.</summary>
    public void ShowPending()
    {
        Items.Clear();
        RefreshSummary();
        CardName = CaloriesText = MacrosText = SummaryText = "\u00A0";
    }

    /// <summary>Recalculates the card from its items: calorie and macro totals, the name shown, the ingredient
    /// line, and whether rows or the edit action are shown.</summary>
    public void RefreshSummary()
    {
        HasItems = Items.Count > 0;
        var cals = Math.Round(Items.Sum(i => i.Calories), 0);
        var p = Math.Round(Items.Sum(i => i.Protein), 1);
        var c = Math.Round(Items.Sum(i => i.Carbs), 1);
        var f = Math.Round(Items.Sum(i => i.Fat), 1);

        SummaryText = Items.Count == 0
            ? DisplayFormat.Calories(0)
            : DisplayFormat.Joined(DisplayFormat.Calories(cals), DisplayFormat.Macros(p, c, f));
        CaloriesText = DisplayFormat.Calories(cals);
        // Same N0 macro summary as Nutrition's meal card; one block reads the same on both pages.
        MacrosText = DisplayFormat.Macros(p, c, f);
        TimeText = Items.Count == 0
            ? string.Empty
            : DisplayFormat.Time(Items[0].LoggedAtTimestamp);
        CardName = Items.Count switch
        {
            0 => UiTextCatalog.Get("Nutrition_FoodLog_NothingLoggedYet"),
            1 when Items[0].IsGroupedMeal || Items[0].LoggedMealId is > 0 =>
                Items[0].DisplayName,
            1 => string.Empty,
            _ => UiTextCatalog.Format("Nutrition_FoodLog_FoodCountFormat", Items.Count)
        };

        var ingredientNames = (Items.Count == 1
                ? Items[0].Ingredients.Select(i => i.Name)
                : Items.Select(i => i.DisplayName))
            .Select(PlanFoodLookup.KitchenName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxSummaryIngredients)
            .ToList();
        var ingredientSummary = string.Join(" + ", ingredientNames);
        CanEditMeal = Items.Count == 1 &&
                      (Items[0].IsGroupedMeal || Items[0].LoggedMealId is > 0);
        ShowItemRows = Items.Count > 1 || (Items.Count == 1 && !CanEditMeal);
        // The rows below already name each food.
        IngredientsText = ShowItemRows || string.Equals(ingredientSummary, CardName, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : ingredientSummary;
    }
}
