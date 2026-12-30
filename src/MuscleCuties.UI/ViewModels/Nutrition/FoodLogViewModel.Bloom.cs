using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>Bloom B16 diary display values: the hero eyebrow, macro summary lines and a percent that stays
/// empty when the target is missing or the day is above it. A day that failed to load reads as unknown,
/// never as zero against the default targets.</summary>
public partial class FoodLogViewModel
{
    private const float DiaryPercentScale = 100f;
    // The day failed to load: the error above says so, the figures stay empty.
    // A no-break space keeps the line's height, so nothing moves when the figure arrives.
    private const string BlankValue = "\u00A0";

    /// <summary>False when the selected day failed to load, so nothing on screen describes it.</summary>
    public bool IsDayAvailable => !IsLoadError && !IsDayPending;

    /// <summary>False only when the selected day failed to load; the buttons work and the water and notes cards keep their place while it loads.</summary>
    public bool ShowsDayCards => !IsLoadError;

    /// <summary>True until the selected day's log is on screen; its figures stay blank and keep their place.</summary>
    [ObservableProperty] private bool _isDayPending = true;
    private DateOnly? _shownDay;

    /// <summary>True while the day shown is the one Nutrition had loaded; its amounts and notes come with the diary's own answer.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSaveNotes))] private bool _isDayPreview;
    private Guid? _previewAccountId;

    /// <summary>Puts Nutrition's day on the first frame.</summary>
    private readonly LoadedNutritionDay? _loadedDay;
    private DailyNutritionLogSnapshot? _previewLog;

    /// <summary>Shows the day Nutrition has now, until the diary's own answer is there. A diary built ahead of the tap
    /// calls it again when it opens, because more may have been logged since.</summary>
    internal void ShowLoadedDay()
    {
        if (!IsDayPreview && !IsDayPending)
            return;
        if (_loadedDay?.Find(SelectedDate) is not { } loaded)
        {
            if (IsDayPreview) DropPreview();
        }
        else if (!IsDayPreview || !ReferenceEquals(loaded.Log, _previewLog))
        {
            StartFrom(loaded.AccountId, loaded.Log, SelectedDate);
            _previewLog = loaded.Log;
        }
    }

    private void StartFrom(Guid accountId, DailyNutritionLogSnapshot log, DateOnly date)
    {
        ApplyLog(log, date);
        foreach (var section in MealSections)
            for (var i = 0; i < section.Items.Count; i++)
                section.Items[i] = section.Items[i] with { IsPreview = true };
        ShowMealRows();
        _previewAccountId = accountId;
        IsDayPreview = true;
    }

    /// <summary>Takes a day of another account off the page before anything else is read.</summary>
    private void DropPreview()
    {
        IsDayPreview = false;
        _shownDay = null;
        IsDayPending = true;
    }

    private bool AgreesWithPreview(DailyNutritionLogSnapshot saved) =>
        saved.Entries.Count == MealSections.Sum(section => section.Items.Count) && Number(saved.TotalCalories) == Number(TotalCalories);

    partial void OnIsDayPendingChanged(bool value)
    {
        ShowMealSections();
        foreach (var name in new[]
                 {
                     nameof(CalorieProgressRatio), nameof(ProteinProgressRatio), nameof(CarbsProgressRatio), nameof(FatProgressRatio),
                     nameof(IsDayAvailable), nameof(CanSaveNotes), nameof(CaloriesSummaryText),
                     nameof(ProteinSummaryText), nameof(CarbsSummaryText), nameof(FatSummaryText),
                     nameof(CaloriesPercentText), nameof(DiaryMacrosAccessibilityText)
                 })
            OnPropertyChanged(name);
    }

    partial void OnIsLoadErrorChanged(bool value) => ShowMealSections();

    /// <summary>The meal cards to list; none until the day is known, so no empty card reads as zero. The list stays the
    /// same object, because the page's list view adds and removes cards but must not be given a new source.</summary>
    public ObservableCollection<MealSectionUiGroup> VisibleMealSections { get; } = [];

    private void ShowMealSections()
    {
        if (IsLoadError)
            VisibleMealSections.Clear();
        else if (IsDayPending)
            // On a change of date the cards stay where they are, without the other day's food.
            foreach (var section in VisibleMealSections)
                section.ShowPending();
        else if (VisibleMealSections.Count == 0)
            foreach (var section in MealSections)
                VisibleMealSections.Add(section);
        ShowMealRows();
    }

    /// <summary>The day's meals as one list, a row for each dish or food that was logged. A meal without food has no row.</summary>
    public ObservableCollection<DiaryMealRow> MealRows { get; } = [];

    /// <summary>True when the day is known and nothing was logged on it.</summary>
    public bool HasNoMeals => IsDayAvailable && MealRows.Count == 0;

    private void ShowMealRows()
    {
        // While another day loads the rows keep their places, without the food.
        var rows = IsLoadError ? []
            : IsDayPending ? MealRows.Select(row => row with { Entry = null }).ToArray()
            : MealSections.SelectMany(section => section.Items.Select((entry, index) =>
                new DiaryMealRow(section.MealType, entry, section.CanEditMeal, index == 0))).ToArray();
        for (var i = 0; i < rows.Length; i++)
            if (i >= MealRows.Count) MealRows.Add(rows[i]);
            else if (MealRows[i] != rows[i]) MealRows[i] = rows[i];
        while (MealRows.Count > rows.Length) MealRows.RemoveAt(MealRows.Count - 1);
        OnPropertyChanged(nameof(HasNoMeals));
        OnPropertyChanged(nameof(CanCopyYesterday));
    }

    /// <summary>Opens the row's own edit sheet: the whole meal, or the one food.</summary>
    [RelayCommand]
    private Task OpenMealRowAsync(DiaryMealRow? row) =>
        row?.Entry is { } entry ? OpenEditFoodCoreAsync(entry, row.IsWholeMeal) : Task.CompletedTask;

    /// <summary>Saves the meal that the open entry belongs to as a template, as it stands in the diary.</summary>
    [RelayCommand]
    private Task SaveEditedMealAsTemplateAsync() =>
        MealSections.FirstOrDefault(section => section.Items.Any(item => item.Id == EditingItemId)) is { } section
            ? SaveMealAsTemplateAsync(section.MealType)
            : Task.CompletedTask;

    /// <summary>The day's calories against the target, e.g. "665 / 1,900 kcal".</summary>
    public string CaloriesSummaryText => !IsDayAvailable ? BlankValue : UiTextCatalog.Format("Nutrition_FoodLog_CaloriesSummaryFormat",
        DisplayFormat.WholeNumber(TotalCalories),
        DisplayFormat.WholeNumber(TargetCalories));

    /// <summary>Protein as "82 / 124 g" for the macro summary card.</summary>
    public string ProteinSummaryText => MacroSummary(TotalProtein, TargetProtein);

    /// <summary>Carbohydrates as "135 / 235 g" for the macro summary card.</summary>
    public string CarbsSummaryText => MacroSummary(TotalCarbs, TargetCarbs);

    /// <summary>Fat as "42 / 86 g" for the macro summary card.</summary>
    public string FatSummaryText => MacroSummary(TotalFat, TargetFat);

    /// <summary>Whole-percent progress, shown only when a real target exists and the value is not above it.</summary>
    public string CaloriesPercentText =>
        IsDayAvailable ? FormatPercent(TotalCalories, TargetCalories) : string.Empty;

    /// <summary>Spoken summary of the three macro rows with grams and unknown targets named.</summary>
    public string DiaryMacrosAccessibilityText => IsLoadError
        ? UiTextCatalog.Get("Nutrition_FoodLog_LoadError")
        : IsDayPending ? UiTextCatalog.Get("Dashboard_Shared_LoadingYourData")
        : UiTextCatalog.Format("Nutrition_Bloom_MacrosSummaryFormat",
        MacroSpoken("Nutrition_Macro_Protein", TotalProtein, TargetProtein),
        MacroSpoken("Nutrition_Macro_Carbs", TotalCarbs, TargetCarbs),
        MacroSpoken("Nutrition_Macro_Fat", TotalFat, TargetFat));

    private string MacroSummary(double consumed, double target) =>
        IsDayAvailable
            ? $"{Number(consumed)} / {Number(target)}\u00A0{UiTextCatalog.Get("Nutrition_Unit_GramsShort")}"
            : BlankValue;

    private static int Number(double value) => (int)Math.Round(double.IsFinite(value) ? value : 0d);

    private static string FormatPercent(double consumed, double target)
    {
        if (!double.IsFinite(consumed) || !double.IsFinite(target) || target <= 0d || consumed <= 0d ||
            consumed > target)
            return string.Empty;
        return UiTextCatalog.Format("Nutrition_Bloom_PercentFormat",
            (int)Math.Round(consumed / target * DiaryPercentScale));
    }

    private static string MacroSpoken(string nameKey, double consumed, double target) =>
        double.IsFinite(target) && target > 0d
            ? UiTextCatalog.Format("Nutrition_Bloom_MacroSpokenFormat", UiTextCatalog.Get(nameKey),
                Number(consumed), Number(target))
            : UiTextCatalog.Format("Nutrition_Bloom_MacroSpokenUnknownFormat", UiTextCatalog.Get(nameKey),
                Number(consumed));
}
