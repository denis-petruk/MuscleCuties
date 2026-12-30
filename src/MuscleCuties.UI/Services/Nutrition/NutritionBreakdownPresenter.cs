namespace MuscleCuties.UI.Services.Nutrition;

/// <summary>
/// Presentation state for the nutrition breakdown sheet, shared by the main Nutrition page and the
/// Daily Food Log. It never loads a date and never computes nutrients: the owning surface captures
/// its own date, calls the overview use case, and hands in values already mapped by
/// <see cref="NutritionPresentationMapper"/>. That is what keeps today's main-page state off a
/// historical Food Log date.
/// </summary>
public partial class NutritionBreakdownPresenter : ObservableObject
{
    private const string FiberName = "Fiber";

    private readonly Action? _onClosed;
    private readonly Func<MealItem, Task>? _editMealAsync;

    /// <summary>Takes the callback for the panel closing and the optional edit action, which decides whether the</summary>
    /// edit affordance appears at all.</summary>
    public NutritionBreakdownPresenter(Action? onClosed = null, Func<MealItem, Task>? editMealAsync = null)
    {
        _onClosed = onClosed;
        _editMealAsync = editMealAsync;
        CloseCommand = new RelayCommand(Close);
        EditMealCommand = new AsyncRelayCommand(EditMealAsync, () => CanEditMeal);
    }

    [ObservableProperty] private bool _isVisible;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorText = string.Empty;
    [ObservableProperty] private string _title = string.Empty;
    /// <summary>How many vitamins and minerals reached their goal; empty while nothing was eaten.</summary>
    [ObservableProperty] private string _nutrientSummaryText = string.Empty;
    /// <summary>One line instead of a list of zeros without a word; the goals stay below it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNothingLogged))]
    private string _nothingLoggedText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCoverageText))]
    private string _coverageText = string.Empty;
    /// <summary>Calories, macros and fiber, eaten against the day's goal.</summary>
    [ObservableProperty] private IReadOnlyList<DayCoverageRow> _macroRows = [];
    /// <summary>Vitamins and minerals, eaten against the day's goal.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNutrientRows))]
    private IReadOnlyList<DayCoverageRow> _nutrientRows = [];
    [ObservableProperty] private MealItem? _selectedMeal;

    /// <summary>True when the breakdown has an error to show.</summary>
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    /// <summary>True when nothing was eaten yet.</summary>
    public bool HasNothingLogged => NothingLoggedText.Length > 0;
    /// <summary>True when there are vitamins and minerals to list.</summary>
    public bool HasNutrientRows => NutrientRows.Count > 0;
    /// <summary>True when the breakdown has coverage text.</summary>
    public bool HasCoverageText => !string.IsNullOrWhiteSpace(CoverageText);
    /// <summary>True when the shown meal can be edited.</summary>
    public bool CanEditMeal => SelectedMeal is not null && _editMealAsync is not null;

    /// <summary>The command that closes the breakdown.</summary>
    public RelayCommand CloseCommand { get; }
    /// <summary>The command that opens the shown meal for editing.</summary>
    public AsyncRelayCommand EditMealCommand { get; }

    /// <summary>Opens the panel in its loading state, clearing any previous meal, error and coverage text.</summary>
    public void ShowLoading(string title)
    {
        Title = title;
        IsVisible = true;
        IsLoading = true;
        ErrorText = string.Empty;
        SelectedMeal = null;
        ClearRows();
        EditMealCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanEditMeal));
    }

    /// <summary>Opens the panel showing a failure instead of a meal, with no edit affordance.</summary>
    public void ShowError(string title, string message)
    {
        Title = title;
        IsVisible = true;
        IsLoading = false;
        SelectedMeal = null;
        ClearRows();
        ErrorText = message;
        EditMealCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanEditMeal));
    }

    /// <summary>Presents what was eaten against the day's goals: each value once, in one line.</summary>
    public void Show(
        string title,
        NutritionMacros macros,
        NutritionMealTarget goals,
        IEnumerable<DailyMicronutrientItem> micronutrients,
        MealItem? meal,
        string coverageText = "")
    {
        var nutrients = micronutrients.ToList();
        // Fiber is counted in grams like the macros and is neither a vitamin nor a mineral.
        var minor = nutrients.Where(item => item.Name != FiberName).ToList();
        var isEmpty = macros.Calories <= 0f && macros.Protein <= 0f && macros.Carbs <= 0f && macros.Fats <= 0f &&
                      nutrients.All(item => item.Amount <= 0f);
        Title = title;
        MacroRows =
        [
            Row(UiTextCatalog.Get("Nutrition_Macro_Calories"), macros.Calories, goals.Calories, UiTextCatalog.Get("Common_Unit_Kcal")),
            Row(UiTextCatalog.Get("Nutrition_Macro_Protein"), macros.Protein, goals.Protein, DisplayFormat.UnitLabel("g")),
            Row(UiTextCatalog.Get("Nutrition_Macro_Carbs"), macros.Carbs, goals.Carbs, DisplayFormat.UnitLabel("g")),
            Row(UiTextCatalog.Get("Nutrition_Macro_Fat"), macros.Fats, goals.Fats, DisplayFormat.UnitLabel("g")),
            .. nutrients.Except(minor).Select(Row)
        ];
        NutrientRows = minor.Select(Row).ToList();
        NothingLoggedText = isEmpty ? UiTextCatalog.Get("Nutrition_Breakdown_NothingLogged") : string.Empty;
        NutrientSummaryText = isEmpty ? string.Empty : BuildNutrientSummary(minor);
        CoverageText = isEmpty ? string.Empty : coverageText;
        SelectedMeal = meal;
        ErrorText = string.Empty;
        IsLoading = false;
        IsVisible = true;
        EditMealCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanEditMeal));
    }

    private static DayCoverageRow Row(DailyMicronutrientItem item) =>
        Row(UiTextCatalog.TranslateRuntimeText(item.Name), item.Amount, item.Goal, DisplayFormat.UnitLabel(item.Unit));

    private static DayCoverageRow Row(string name, float eaten, float goal, string unitLabel) =>
        DayCoverageRow.Create(name, DisplayFormat.EatenOfGoal(eaten, goal, unitLabel), eaten, 0f, goal);

    private void ClearRows()
    {
        MacroRows = [];
        NutrientRows = [];
        NothingLoggedText = string.Empty;
        NutrientSummaryText = string.Empty;
        CoverageText = string.Empty;
    }

    /// <summary>Empties the panel and hides it, leaving nothing of the previous meal behind.</summary>
    public void Clear()
    {
        IsVisible = false;
        IsLoading = false;
        ErrorText = string.Empty;
        SelectedMeal = null;
        Title = string.Empty;
        ClearRows();
        EditMealCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanEditMeal));
    }

    /// <summary>Hides the panel and reports the close, without changing what it holds.</summary>
    private void Close()
    {
        IsVisible = false;
        _onClosed?.Invoke();
    }

    /// <summary>Hides the panel and hands the selected meal to the edit action, doing nothing when there is no meal</summary>
    /// or no edit action.</summary>
    private async Task EditMealAsync()
    {
        if (SelectedMeal is not { } meal || _editMealAsync is null)
            return;

        IsVisible = false;
        _onClosed?.Invoke();
        await _editMealAsync(meal);
    }

    /// <summary>The one-line micronutrient summary: how many targets were reached out of how many, or a message when</summary>
    /// the day has no micronutrient data.</summary>
    public static string BuildNutrientSummary(IEnumerable<DailyMicronutrientItem> micronutrients)
    {
        var items = micronutrients.ToList();
        if (items.Count == 0)
            return UiTextCatalog.Get("Ui_Nutrition_NoMicronutrients");

        var complete = items.Count(item => item.IsGoalHit);
        return UiTextCatalog.Format("Nutrition_Breakdown_TargetsReachedFormat", complete, items.Count);
    }

    /// <summary>
    /// NM03: states what the micronutrient totals cover. Presentation parity alone never claims data
    /// coverage, and a response without the additive field simply shows no note.
    /// </summary>
    public static string DescribeCoverage(MicronutrientCoverage? coverage)
    {
        if (coverage is null)
            return string.Empty;

        var value = coverage.GetValueOrDefault();
        var status = value.Status switch
        {
            "Complete" => string.Empty,  // Full coverage needs no sentence; the note only reports what is missing.
            "Partial" => UiTextCatalog.Format("Nutrition_Breakdown_CoveragePartial",
                value.CoveredItemCount, value.CoveredItemCount + value.UncoveredItemCount),
            "Unavailable" => UiTextCatalog.Get("Nutrition_Breakdown_CoverageUnavailable"),
            "KnownZero" => UiTextCatalog.Get("Nutrition_Breakdown_CoverageKnownZero"),
            _ => string.Empty
        };

        if (value.UnavailableItemNames.Count == 0)
            return status;

        var names = UiTextCatalog.Format("Nutrition_Breakdown_CoverageNames",
            string.Join(", ", value.UnavailableItemNames));
        return string.IsNullOrEmpty(status) ? names : $"{status} {names}";
    }
}
