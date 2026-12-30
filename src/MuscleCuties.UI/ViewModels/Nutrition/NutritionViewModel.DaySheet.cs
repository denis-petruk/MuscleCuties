// What today adds up to: the menu's one line and the sheet behind "Whole day".
// Part of NutritionViewModel; both read the same numbers, so they cannot disagree.

using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>The day's totals: eaten meals from the diary and open dishes from the plan.</summary>
public partial class NutritionViewModel
{
    [ObservableProperty] private bool _isDaySheetVisible;
    [ObservableProperty] private string _dayMenuTotalText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsDayLegend))]
    private IReadOnlyList<DayCoverageRow> _dayMacroRows = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDayNutrients))]
    [NotifyPropertyChangedFor(nameof(ShowsDayLegend))]
    private IReadOnlyList<DayCoverageRow> _dayNutrientRows = [];

    /// <summary>True when the plan carries vitamins and minerals to list.</summary>
    public bool HasDayNutrients => DayNutrientRows.Count > 0;
    /// <summary>True while some bars hold both shades, eaten and planned; one shade needs no legend.</summary>
    public bool ShowsDayLegend => DayMacroRows.Concat(DayNutrientRows).Any(row => row.EatenShare > 0f) &&
                                  DayMacroRows.Concat(DayNutrientRows).Any(row => row.PlannedShare > 0f);
    /// <summary>True when the plan has a food without full data to name.</summary>
    public bool HasDayPlanUnknownNote => DayPlanUnknownNote.Length > 0;
    /// <summary>True while the breakfast choice still changes the menu: breakfast is planned and not eaten.</summary>
    public bool CanChooseBreakfast => DayPlanMeals.Any(item => item.MealType == MealType.Breakfast && !item.IsAlreadyLogged);
    /// <summary>True when at least one open dish can be replaced and none is being replaced now.</summary>
    public bool CanMakeNewMenu => DayPlanMeals.Any(item => item.CanRefresh) && !DayPlanMeals.Any(item => item.IsRefreshing);

    /// <summary>Opens the day's totals; the plan refreshes behind them.</summary>
    private void StartDayPlan()
    {
        IsMealEntryModalVisible = false;
        IsDaySheetVisible = true;
        _ = LoadDayPlanAsync();
    }

    /// <summary>Closes the day's totals.</summary>
    [RelayCommand]
    private void CloseDaySheet() => IsDaySheetVisible = false;

    /// <summary>Replaces every dish that is not eaten yet, one after another, each planned around the others.</summary>
    [RelayCommand]
    private void MakeNewMenu()
    {
        if (!CanMakeNewMenu) return;
        foreach (var item in DayPlanMeals.Where(item => item.CanRefresh).ToList())
            RefreshDayMeal(item);
    }

    /// <summary>Works out the day once for the menu's line and the sheet: eaten plus still planned against the targets.
    /// A slot eaten off the plan is counted with what the diary knows, not with the dish that was planned.</summary>
    private void DescribeDayMenu()
    {
        OnPropertyChanged(nameof(CanChooseBreakfast));
        OnPropertyChanged(nameof(CanMakeNewMenu));
        var plan = _dayPlan;
        var open = DayPlanMeals.Where(item => !item.IsAlreadyLogged).Select(item => item.Suggestion).OfType<MealSuggestionItem>().ToList();
        if (!HasCaloriesTarget || !HasDayMenu || plan is null || (open.Count == 0 && DayPlanMeals.All(item => !item.IsAlreadyLogged)))
        {
            DayMenuTotalText = string.Empty;
            DayMenuTruthText = string.Empty;
            DayMacroRows = [];
            DayNutrientRows = [];
            return;
        }

        DayMenuTotalText = UiTextCatalog.Format("Nutrition_DayMenu_TotalFormat",
            DisplayFormat.WholeNumber(ConsumedCalories + open.Sum(dish => dish.Macros.Calories)), DisplayFormat.WholeNumber(TargetCalories));
        var nutrients = DayNutrients(plan, open);
        DayMenuTruthText = nutrients.Count == 0 ? DayMenuTotalText : $"{DayMenuTotalText} · {DescribeLowest(nutrients)}";
        DayNutrientRows = nutrients.Select(item => DayCoverageRow.Create(UiTextCatalog.TranslateRuntimeText(item.Name),
            UiTextCatalog.Format("Nutrition_DaySheet_PercentFormat", item.Percent), item.Eaten, item.Planned, item.Goal)).ToList();
        DayMacroRows =
        [
            MacroRow("Nutrition_Macro_Protein", ConsumedProtein, open.Sum(dish => dish.Macros.Protein), TargetProtein),
            MacroRow("Nutrition_Macro_Carbs", ConsumedCarbs, open.Sum(dish => dish.Macros.Carbs), TargetCarbs),
            MacroRow("Nutrition_Macro_Fat", ConsumedFats, open.Sum(dish => dish.Macros.Fats), TargetFats)
        ];
    }

    private static DayCoverageRow MacroRow(string nameKey, float eaten, float planned, float target) => DayCoverageRow.Create(
        UiTextCatalog.Get(nameKey), DisplayFormat.EatenOfGoal(eaten + planned, target, DisplayFormat.UnitLabel("g")), eaten, planned, target);

    /// <summary>Every tracked nutrient with a goal, the weakest first. A food without data counts as zero in these amounts, so
    /// a nutrient that reaches the floor does so without it.</summary>
    private List<DayNutrient> DayNutrients(DayPlanSnapshot plan, List<MealSuggestionItem> open)
    {
        if (plan.Items.Count == 0 || plan.Items[0] is not { DayMicronutrients: { Count: > 0 } tracked }) return [];
        // The day's total covers every slot unless one is neither planned nor described by the answer; then the diary counts.
        var isWhole = plan.Items.All(item => DayPlanSnapshot.Eaten(item) is not null);
        var anyEaten = plan.Items.Any(item => item.IsAlreadyLogged || item.Logged is not null);
        return tracked.Where(item => item.Goal > 0f).Select(item =>
        {
            var stillOpen = open.Sum(dish => dish.Micronutrients.FirstOrDefault(known => known.Name == item.Name)?.Amount ?? 0f);
            if (!isWhole)
                return new DayNutrient(item.Name, Micronutrients.FirstOrDefault(known => known.Name == item.Name)?.Amount ?? 0f, stillOpen, item.Goal);
            // The total already holds what was eaten, planned or not.
            var planned = anyEaten ? Math.Min(stillOpen, item.Amount) : item.Amount;
            return new DayNutrient(item.Name, item.Amount - planned, planned, item.Goal);
        }).OrderBy(item => item.Ratio).ToList();
    }

    private static string DescribeLowest(List<DayNutrient> nutrients) => nutrients[0].Ratio >= MicronutrientFloor
        ? UiTextCatalog.Format("Nutrition_DayMenu_FloorMet", (int)(MicronutrientFloor * 100))
        : UiTextCatalog.Format("Nutrition_DayMenu_LowestFormat", UiTextCatalog.TranslateRuntimeText(nutrients[0].Name), nutrients[0].Percent);
}
