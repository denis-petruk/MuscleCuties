using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Hydration.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using MuscleCuties.UseCases.Features.Nutrition.Recipes.Contracts;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>The diary for one day: the meal sections and their entries, the date strip, notes and water, plus the</summary>
/// editor that adds or changes one item.</summary>
public partial class FoodLogViewModel : ObservableObject, IDisposable
{
    private const int PreviousDayOffset = -1;
    private const int DaysPerWeek = 7;
    private readonly ILookupBarcodeUseCase? _barcodeUseCase;
    private readonly IBarcodeScannerHardwareService? _barcodeHardwareService;
    private readonly ISaveMealTemplateUseCase? _saveMealTemplateUseCase;
    private readonly IGetRecipesAndTemplatesUseCase? _getRecipesAndTemplatesUseCase;
    private readonly ICreateRecipeUseCase? _createRecipeUseCase;
    private readonly IRecipePortionUseCase _recipePortionUseCase;
    private readonly INutritionChangeNotifier? _changeNotifier;
    private readonly INutritionDailyLogUseCase _dailyLogUseCase;
    private readonly INutritionOverviewUseCase? _overviewUseCase;
    private readonly ICurrentProfileUserIdProvider? _userIdProvider;
    private readonly SemaphoreSlim _dateLoadLock = new(1, 1);
    private readonly CachedScreen<DailyNutritionLogSnapshot>? _daySnapshot;
    private readonly Func<CancellationToken, Task<Guid?>>? _accountIdProvider;
    // F02: hydration writes are serialized and only the confirmed total is trusted. A failed
    // write rolls the visible total back instead of silently claiming the amount was saved.
    private readonly Func<Task>? _navigateBackAsync;
    private Guid _currentLogId;
    private int _dateLoadVersion;

    private DateOnly _draftDate;
    private DateTime _draftTimestamp;
    private int? _editingLoggedMealId;
    private IReadOnlyList<NutritionMealIngredient> _editingMealIngredients = [];

    [ObservableProperty] private double _editingCalories;

    [ObservableProperty] private double _editingCarbs;

    [ObservableProperty] private double _editingFat;

    [ObservableProperty] private Guid _editingItemId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditModalTitle))]
    private string _editingItemName = string.Empty;


    [ObservableProperty] private MealType _editingMealType;

    [ObservableProperty] private double _editingProtein;

    [ObservableProperty] private double _editingServingsCount = 1.0;

    [ObservableProperty] private double _editingServingSize = 100;

    [ObservableProperty] private string _editingServingUnit = "g";

    private bool _isActive;

    [ObservableProperty] private bool _isDatePickerOpen;

    [ObservableProperty] private bool _isEditingExisting;
    [ObservableProperty] private bool _isMealContextLocked;

    // Modal state
    [ObservableProperty] private bool _isEditModalVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlainFoodEditor), nameof(ShowsPlainFoodFields))]
    private bool _isGroupedEditor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeHydration), nameof(CanSaveNotes), nameof(IsDayAvailable), nameof(ShowsDayCards))]
    [NotifyPropertyChangedFor(nameof(CaloriesSummaryText), nameof(ProteinSummaryText), nameof(CarbsSummaryText), nameof(FatSummaryText), nameof(CaloriesPercentText), nameof(DiaryMacrosAccessibilityText))]
    [NotifyCanExecuteChangedFor(nameof(OpenAddFoodCommand), nameof(OpenBreakdownCommand), nameof(CopyYesterdayDiaryCommand))]
    private bool _isLoadError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeHydration))]
    private bool _isLoading;

    [ObservableProperty] private bool _isStatusVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeHydration), nameof(CanSaveNotes))]
    private bool _isWriting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveNotes))]
    private string _notesText = string.Empty;

    private string _savedNotes = string.Empty;
    // The day the note on screen was written for.
    private DateOnly? _notesDate;

    partial void OnNotesTextChanged(string value) => _notesDate = SelectedDate;

    /// <summary>Notes can be saved once they differ from what is stored, so the save action is not offered for an</summary>
    /// unchanged day.</summary>
    public bool CanSaveNotes => IsDayAvailable && !IsDayPreview && !IsWriting &&
                                !string.Equals(NotesText, _savedNotes, StringComparison.Ordinal);

    [ObservableProperty] private DateTime _pickerDate;

    private QuickFood? _quickDraft;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedSelectedDate), nameof(IsSelectedDateToday))]
    private DateOnly _selectedDate;

    [ObservableProperty] private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CaloriesSummaryText), nameof(CalorieProgressRatio), nameof(CalorieRemainingText), nameof(CaloriesPercentText), nameof(DiaryMacrosAccessibilityText))]
    private double _targetCalories = 2000;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CarbsProgressRatio), nameof(CarbsSummaryText), nameof(DiaryMacrosAccessibilityText))]
    private double _targetCarbs = 220;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FatProgressRatio), nameof(FatSummaryText), nameof(DiaryMacrosAccessibilityText))]
    private double _targetFat = 65;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProteinProgressRatio), nameof(ProteinSummaryText), nameof(DiaryMacrosAccessibilityText))]
    private double _targetProtein = 130;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CalorieProgressRatio), nameof(CalorieRemainingText), nameof(TotalCaloriesText), nameof(CaloriesSummaryText), nameof(CaloriesPercentText), nameof(DiaryMacrosAccessibilityText))]
    private double _totalCalories;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CarbsProgressRatio), nameof(CarbsSummaryText), nameof(DiaryMacrosAccessibilityText))]
    private double _totalCarbs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FatProgressRatio), nameof(FatSummaryText), nameof(DiaryMacrosAccessibilityText))]
    private double _totalFat;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProteinProgressRatio), nameof(ProteinSummaryText), nameof(DiaryMacrosAccessibilityText))]
    private double _totalProtein;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaterSummaryAccessibility))]
    private int _waterIntakeMl;

    /// <summary>The water total as it is read aloud, with its unit and not just the number.</summary>
    public string WaterSummaryAccessibility =>
        UiTextCatalog.Format("Nutrition_Hydration_SummaryAccessibilityFormat", WaterIntakeMl);

    /// <summary>The meal a new entry most likely belongs to: from the clock for today, and breakfast for any other day,</summary>
    /// because there is no time of day to infer from.</summary>
    public MealType SuggestedAddMealType => IsSelectedDateToday
        ? DateTime.Now.Hour switch
        {
            < 11 => MealType.Breakfast,
            < 15 => MealType.Lunch,
            < 20 => MealType.Dinner,
            _ => MealType.Snack
        }
        : MealType.Breakfast;


    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWaterSaveError))]
    private string _waterSaveError = string.Empty;

    /// <summary>True when saving the water entry failed.</summary>
    public bool HasWaterSaveError => !string.IsNullOrWhiteSpace(WaterSaveError);

    /// <summary>Takes the use cases and the callbacks the diary reports to.</summary>
    public FoodLogViewModel(
        INutritionDailyLogUseCase dailyLogUseCase,
        IRecipePortionUseCase recipePortionUseCase,
        WaterQuickAddDefaults waterQuickAddDefaults,
        Func<Task>? navigateBackAsync = null,
        INutritionChangeNotifier? changeNotifier = null,
        ILookupBarcodeUseCase? barcodeUseCase = null,
        IBarcodeScannerHardwareService? barcodeHardwareService = null,
        ISaveMealTemplateUseCase? saveMealTemplateUseCase = null,
        IGetRecipesAndTemplatesUseCase? getRecipesAndTemplatesUseCase = null,
        ICreateRecipeUseCase? createRecipeUseCase = null,
        INutritionOverviewUseCase? overviewUseCase = null,
        HydrationClient? hydrationClient = null,
        AccountSessionGate? accountSessionGate = null,
        ILocalCacheService? snapshotCache = null,
        Func<CancellationToken, Task<Guid?>>? accountIdProvider = null,
        TimeProvider? clock = null,
        LoadedNutritionDay? loadedDay = null,
        ICurrentProfileUserIdProvider? userIdProvider = null)
    {
        _userIdProvider = userIdProvider;
        _dailyLogUseCase = dailyLogUseCase;
        _accountIdProvider = accountIdProvider;
        if (snapshotCache is not null)
            _daySnapshot = new CachedScreen<DailyNutritionLogSnapshot>(snapshotCache, clock ?? TimeProvider.System,
                "food-log-day", schemaVersion: 1, dateBound: true,
                comparer: JsonValueEqualityComparer<DailyNutritionLogSnapshot>.Instance);
        if (snapshotCache is not null)
            _hydrationSnapshot = new CachedScreen<HydrationDay>(snapshotCache, clock ?? TimeProvider.System,
                "hydration-day", schemaVersion: 1, dateBound: true);
        if (snapshotCache is not null)
            _shelfSnapshot = new CachedScreen<FoodShelfSnapshot>(snapshotCache, clock ?? TimeProvider.System,
                "food-log-shelf", schemaVersion: 1, comparer: JsonValueEqualityComparer<FoodShelfSnapshot>.Instance);
        _recipePortionUseCase = recipePortionUseCase;
        WaterPresetVolumesMl = new ObservableCollection<int>(waterQuickAddDefaults.VolumesMillilitres);
        RefreshWaterAmountChips();
        _navigateBackAsync = navigateBackAsync;
        _changeNotifier = changeNotifier;
        _barcodeUseCase = barcodeUseCase;
        _barcodeHardwareService = barcodeHardwareService;
        _saveMealTemplateUseCase = saveMealTemplateUseCase;
        _getRecipesAndTemplatesUseCase = getRecipesAndTemplatesUseCase;
        _createRecipeUseCase = createRecipeUseCase;
        _overviewUseCase = overviewUseCase;
        _hydrationClient = hydrationClient;
        _accountSessionGate = accountSessionGate ?? AccountSessionGate.Shared;
        _foodBatchSessionVersion = _accountSessionGate.Version;
        Breakdown = new NutritionBreakdownPresenter();

        MealSections.Add(BreakfastSection);
        MealSections.Add(LunchSection);
        MealSections.Add(DinnerSection);
        MealSections.Add(SnackSection);

        var today = DateOnly.FromDateTime(DateTime.Today);
        _selectedDate = today;
        _pickerDate = DateTime.Today;

        PopulateDateStrip(today);
        _loadedDay = loadedDay;
        ShowLoadedDay();
    }

    /// <summary>RM05: the same breakdown presentation the Nutrition page uses, loaded for this page's day.</summary>
    public NutritionBreakdownPresenter Breakdown { get; }

    /// <summary>True when the editor holds a single food.</summary>
    public bool IsPlainFoodEditor => !IsGroupedEditor;
    /// <summary>True when the edited food can be deleted.</summary>
    public bool CanDeleteEditingFood => IsEditingExisting && (!IsMealContextLocked || IsEditingLoggedMeal);
    /// <summary>True when the editor holds a whole logged meal, which is deleted with everything in it.</summary>
    private bool IsEditingLoggedMeal => _editingLoggedMealId is > 0 && _overviewUseCase is not null;
    /// <summary>The meal being edited, named as its diary row names it.</summary>
    [ObservableProperty] private string _editingMealName = string.Empty;
    /// <summary>Which meal and what time the draft is being written for, for the locked context row.</summary>
    public string MealContextSummary =>
        $"{UiTextCatalog.Get($"Nutrition_MealType_{EditingMealType}")} · {DisplayFormat.Time(_draftTimestamp)}";
    /// <summary>The sheet's heading, which tells editing apart from logging and names a whole meal when the editor was</summary>
    /// opened from the meal itself. A form opened from the sheet gives it its own name, and a picked food its product name.</summary>
    public string EditModalTitle => IsRecipeBuilderVisible ? UiTextCatalog.Get("Nutrition_Recipe_Title")
        : IsQuickAddCaloriesVisible ? UiTextCatalog.Get("Nutrition_QuickAdd_Title")
        : IsBarcodeScannerVisible ? UiTextCatalog.Get("Nutrition_FoodLog_ManualBarcodeLookup")
        : IsEditingExisting
        ? (IsMealContextLocked
            ? UiTextCatalog.Get("Nutrition_Breakdown_EditMeal")
            : UiTextCatalog.Get("Nutrition_FoodLog_EditEntryTitle"))
        : IsFastLoggingVisible ? UiTextCatalog.Get("Nutrition_FoodLog_LogEntryTitle")
        : IsPortionEditor ? EditingItemName
        : IsLabelForm ? UiTextCatalog.Get("Nutrition_Barcode_LabelTitle")
        : UiTextCatalog.Get("Nutrition_FoodLog_AddFoodManually");

    /// <summary>Draft totals for the meal being edited, so the sheet can open on what it contains.</summary>
    public string EditDraftCaloriesText => DisplayFormat.Calories(EditingIngredients.Sum(i => (double)i.MacrosForDraft.Calories));
    /// <summary>The draft's protein, summed over its ingredient editors as they are changed.</summary>
    public string EditDraftProteinText => DisplayFormat.Grams(EditingIngredients.Sum(i => (double)i.MacrosForDraft.Protein));
    /// <summary>The draft's carbohydrate, summed the same way.</summary>
    public string EditDraftCarbsText => DisplayFormat.Grams(EditingIngredients.Sum(i => (double)i.MacrosForDraft.Carbs));
    /// <summary>The draft's fat, summed the same way.</summary>
    public string EditDraftFatsText => DisplayFormat.Grams(EditingIngredients.Sum(i => (double)i.MacrosForDraft.Fats));
    /// <summary>The ingredients of the food being edited.</summary>
    public ObservableCollection<HistoryIngredientEditor> EditingIngredients { get; } = [];
    /// <summary>The meals a food can be logged in, as warm picker choices.</summary>
    public IReadOnlyList<SelectionOption<MealType>> MealCategories { get; } =
        Enum.GetValues<MealType>()
            .Select(type => new SelectionOption<MealType>(type, $"Nutrition_MealType_{type}"))
            .ToList();

    /// <summary>The chosen meal category, for the warm picker.</summary>
    public SelectionOption<MealType>? SelectedMealCategoryOption
    {
        get => MealCategories.FirstOrDefault(option => option.Value == EditingMealType);
        set { if (value is not null) EditingMealType = value.Value; }
    }

    /// <summary>Days shown either side of the selected day, so the seven cells fit one row.</summary>
    private const int DaysAroundSelectedDate = 3;

    /// <summary>The days shown in the date strip.</summary>
    public ObservableCollection<DateStripDayItem> DateStripDays { get; } = [];

    /// <summary>The breakfast group of the timeline.</summary>
    public MealSectionUiGroup BreakfastSection { get; } = new(MealType.Breakfast, "Breakfast");
    /// <summary>The lunch group of the timeline.</summary>
    public MealSectionUiGroup LunchSection { get; } = new(MealType.Lunch, "Lunch");
    /// <summary>The dinner group of the timeline.</summary>
    public MealSectionUiGroup DinnerSection { get; } = new(MealType.Dinner, "Dinner");
    /// <summary>The snack group of the timeline.</summary>
    public MealSectionUiGroup SnackSection { get; } = new(MealType.Snack, "Snacks");

    /// <summary>The meal groups in timeline order.</summary>
    public ObservableCollection<MealSectionUiGroup> MealSections { get; } = [];

    /// <summary>Calories as a 0–1 fraction of the target, capped so an overshoot does not draw past the end of the ring.</summary>
    public double CalorieProgressRatio =>
        !IsDayPending && TargetCalories > 0 ? Math.Clamp(TotalCalories / TargetCalories, 0.0, 1.0) : 0.0;
    /// <summary>The day's calories as a whole number.</summary>
    public string TotalCaloriesText => DisplayFormat.WholeNumber(TotalCalories);

    /// <summary>Protein as a capped fraction of its target.</summary>
    public double ProteinProgressRatio => !IsDayPending && TargetProtein > 0 ? Math.Clamp(TotalProtein / TargetProtein, 0.0, 1.0) : 0.0;
    /// <summary>Carbohydrate as a capped fraction of its target.</summary>
    public double CarbsProgressRatio => !IsDayPending && TargetCarbs > 0 ? Math.Clamp(TotalCarbs / TargetCarbs, 0.0, 1.0) : 0.0;
    /// <summary>Fat as a capped fraction of its target.</summary>
    public double FatProgressRatio => !IsDayPending && TargetFat > 0 ? Math.Clamp(TotalFat / TargetFat, 0.0, 1.0) : 0.0;

    public string CalorieRemainingText
    {
        get
        {
            var diff = TargetCalories - TotalCalories;
            var amount = DisplayFormat.Calories(Math.Abs(Math.Round(diff, 0)));
            return diff >= 0
                ? UiTextCatalog.Format("Nutrition_FoodLog_CaloriesRemaining", amount)
                : UiTextCatalog.Format("Nutrition_FoodLog_CaloriesOver", amount);
        }
    }

    /// <summary>Whether the diary is showing today, which decides whether a new entry defaults to the clock's meal or to</summary>
    /// breakfast.</summary>
    public bool IsSelectedDateToday => SelectedDate == DateOnly.FromDateTime(DateTime.Today);

    public string FormattedSelectedDate
    {
        get
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var prefix = SelectedDate == today
                ? UiTextCatalog.Get("Common_Today")
                : SelectedDate == today.AddDays(-1)
                    ? UiTextCatalog.Get("Common_Yesterday")
                    : SelectedDate == today.AddDays(1)
                        ? UiTextCatalog.Get("Common_Tomorrow")
                        : DisplayFormat.DayMonthWithWeekday(SelectedDate);

            return SelectedDate == today || SelectedDate == today.AddDays(-1) || SelectedDate == today.AddDays(1)
                ? UiTextCatalog.Format("Common_Format_RelativeDate", prefix, DisplayFormat.DayMonth(SelectedDate))
                : prefix;
        }
    }

    private bool _disposed;

    /// <summary>Releases the view model's subscriptions.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _isActive = false;
        CancelFoodSearch();
        ResetHydration();
        Breakdown.Clear();
        _barcodeScan?.Dispose();
        _dateLoadLock.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Reloads the diary when the nutrition data changes.</summary>
    private void OnNutritionChanged(object? sender, NutritionChangedEventArgs e)
    {
        if (_isActive && !IsWriting && e.Date == SelectedDate)
            _ = LoadLogForDateAsync(SelectedDate);
    }

    /// <summary>Starts listening for changes elsewhere in the app and loads the diary the page opens on.</summary>
    public async Task InitializeAsync()
    {
        if (!_isActive && _changeNotifier is not null)
            _changeNotifier.NutritionChanged += OnNutritionChanged;
        _isActive = true;
        // The hydration scope is created on activation, not in the constructor: a page can be
        // reactivated after Deactivate, and LoadHydrationAsync silently no-ops without a scope.
        if (_hydrationScope is null)
            ResetHydration();
        await LoadLogForDateAsync(SelectedDate);
    }

    /// <summary>Stops listening, drops hydration state and forgets the day, so a closed diary is not reloaded by another</summary>
    /// screen's changes.</summary>
    public void Deactivate()
    {
        _isActive = false;
        ResetHydration();
        Breakdown.Clear();
        CloseEditModal();
        if (_changeNotifier is not null) _changeNotifier.NutritionChanged -= OnNutritionChanged;
        CancelFoodSearch();
    }

    /// <summary>Retries the failed load.</summary>
    [RelayCommand]
    private Task RetryLoadAsync()
    {
        return LoadLogForDateAsync(SelectedDate);
    }

    /// <summary>
    /// RM05: opens the shared breakdown for the day this page is showing. The captured load version
    /// and date keep a slower response for a previous day from replacing the sheet.
    /// </summary>
    [RelayCommand(CanExecute = nameof(ShowsDayCards))]
    private async Task OpenBreakdownAsync()
    {
        var date = SelectedDate;
        var version = Volatile.Read(ref _dateLoadVersion);
        var title = UiTextCatalog.Get("Nutrition_Breakdown_DailyTitle");
        Breakdown.ShowLoading(title);

        if (_overviewUseCase is null)
        {
            Breakdown.ShowError(title, UiTextCatalog.Get("Nutrition_Breakdown_LoadFailed"));
            return;
        }

        try
        {
            var response = await _overviewUseCase.GetOverviewAsync(
                new NutritionOverviewRequest(date, "Savoury"));
            if (version != Volatile.Read(ref _dateLoadVersion) || date != SelectedDate)
                return;

            Breakdown.Show(
                $"{title} · {DisplayFormat.DayMonth(date)}",
                NutritionPresentationMapper.FromTotals(
                    response.Consumed.Calories, response.Consumed.Protein,
                    response.Consumed.Carbs, response.Consumed.Fats),
                new NutritionMealTarget(response.Targets.Calories, response.Targets.Protein, response.Targets.Carbs, response.Targets.Fats),
                response.Micronutrients.Select(NutritionPresentationMapper.FromMicronutrientItem),
                null,
                NutritionBreakdownPresenter.DescribeCoverage(
                    NutritionPresentationMapper.FromMicronutrientCoverage(response.MicronutrientCoverage)));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Breakdown load failed ({ex.GetType().Name}).");
            if (version == Volatile.Read(ref _dateLoadVersion) && date == SelectedDate)
                Breakdown.ShowError(title, UiTextCatalog.Get("Nutrition_Breakdown_LoadFailed"));
        }
    }

    /// <summary>Loads the newly selected day.</summary>
    partial void OnSelectedDateChanged(DateOnly value)
    {
        ResetHydration();
        // The sheet belongs to one day; moving the date closes it before any old response can land.
        Breakdown.Clear();
        CloseEditModal();
        foreach (var section in MealSections)
        {
            section.Items.Clear();
            section.RefreshSummary();
        }

        TotalCalories = TotalProtein = TotalCarbs = TotalFat = 0;
        WaterIntakeMl = 0;
        _savedNotes = string.Empty;
        NotesText = string.Empty;
        // Nothing of the new day is known yet, so its cards keep their place and show no figures.
        _shownDay = null;
        IsDayPreview = false;
        IsDayPending = true;
        ShowMealSections();
    }

    /// <summary>Opens one logged item for editing, and reports on the page when it cannot be read.</summary>
    public async Task OpenRecordAsync(Guid id)
    {
        try
        {
            var item = await _dailyLogUseCase.GetFoodItemAsync(id);
            if (item is null)
            {
                ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_EntryUnavailable"));
                return;
            }

            SelectedDate = item.LocalDate ?? SelectedDate;
            PickerDate = SelectedDate.ToDateTime(TimeOnly.MinValue);
            PopulateDateStrip(SelectedDate);
            await LoadLogForDateAsync(SelectedDate);
            await OpenEditFoodAsync(NutritionPresentationMapper.FromLoggedFood(item));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Opening food record failed ({ex.GetType().Name}).");
            ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_OpenEntryFailed"));
        }
    }

    /// <summary>Builds the surrounding days, marking today so the strip has an anchor.</summary>
    private void PopulateDateStrip(DateOnly centerDate)
    {
        DateStripDays.Clear();
        var today = DateOnly.FromDateTime(DateTime.Today);

        // The strip covers the week around the selected day rather than a longer rolling window.
        for (var offset = -DaysAroundSelectedDate; offset <= DaysAroundSelectedDate; offset++)
        {
            var dayNumber = centerDate.DayNumber + offset;
            if (dayNumber < DateOnly.MinValue.DayNumber || dayNumber > DateOnly.MaxValue.DayNumber)
                continue;
            var date = DateOnly.FromDayNumber(dayNumber);
            var item = new DateStripDayItem(date, date == today)
            {
                IsSelected = date == SelectedDate
            };
            item.Position = DateStripDays.Count;
            DateStripDays.Add(item);
        }
    }

    /// <summary>Selects a day from the strip.</summary>
    [RelayCommand]
    public async Task SelectDateAsync(DateStripDayItem day)
    {
        if (day.Date == SelectedDate)
            return;

        SelectedDate = day.Date;
        PickerDate = day.Date.ToDateTime(TimeOnly.MinValue);

        foreach (var d in DateStripDays)
            d.IsSelected = d.Date == SelectedDate;

        await LoadLogForDateAsync(SelectedDate);
    }

    /// <summary>Moves the log to today and reloads that day's entries.</summary>
    [RelayCommand]
    public async Task JumpToTodayAsync()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (SelectedDate == today)
            return;

        SelectedDate = today;
        PickerDate = DateTime.Today;
        PopulateDateStrip(today);

        foreach (var d in DateStripDays)
            d.IsSelected = d.Date == SelectedDate;

        await LoadLogForDateAsync(SelectedDate);
    }

    /// <summary>Moves to the same weekday a week earlier.</summary>
    [RelayCommand]
    public Task PreviousWeekAsync() => MoveByAsync(-DaysPerWeek);

    /// <summary>Moves to the same weekday a week later.</summary>
    [RelayCommand]
    public Task NextWeekAsync() => MoveByAsync(DaysPerWeek);

    private Task MoveByAsync(int days)
    {
        var target = SelectedDate.DayNumber + days;
        if (target < DateOnly.MinValue.DayNumber || target > DateOnly.MaxValue.DayNumber)
            return Task.CompletedTask;

        SelectedDate = DateOnly.FromDayNumber(target);
        PickerDate = SelectedDate.ToDateTime(TimeOnly.MinValue);
        PopulateDateStrip(SelectedDate);
        return LoadLogForDateAsync(SelectedDate);
    }

    /// <summary>Shows or hides the date picker.</summary>
    [RelayCommand]
    public void ToggleDatePicker()
    {
        IsDatePickerOpen = !IsDatePickerOpen;
    }

    /// <summary>Selects the day the picker returned.</summary>
    [RelayCommand]
    public async Task DatePickerSelectedAsync(DateTime newDate)
    {
        IsDatePickerOpen = false;
        var dateOnly = DateOnly.FromDateTime(newDate);
        if (dateOnly == SelectedDate)
            return;

        SelectedDate = dateOnly;
        PickerDate = newDate;
        PopulateDateStrip(dateOnly);

        foreach (var d in DateStripDays)
            d.IsSelected = d.Date == SelectedDate;

        await LoadLogForDateAsync(SelectedDate);
    }

    /// <summary>Opens the editor for a new food in the meal.</summary>
    [RelayCommand(CanExecute = nameof(ShowsDayCards))]
    public Task OpenAddFoodAsync(MealType mealType) => OpenAddFoodCoreAsync(mealType, null);

    /// <summary>Opens an empty entry for a meal, optionally at a given minute. The entry is saved by date, so the sheet
    /// does not wait for the day behind it; it refuses only during a write or after the day failed to load.</summary>
    private async Task OpenAddFoodCoreAsync(MealType mealType, int? minuteOfDay)
    {
        if (IsWriting || IsLoadError)
            return;
        StopPortionScaling();
        _draftDate = SelectedDate;
        // The Nutrition meal-entry sheet may hand over the time chosen there; otherwise, now.
        var hasLogTime = minuteOfDay is int minutes &&
                         minutes >= TimeSpan.Zero.TotalMinutes &&
                         minutes < TimeSpan.FromDays(1).TotalMinutes;
        var loggedAt = hasLogTime
            ? TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(minuteOfDay!.Value))
            : TimeOnly.FromDateTime(DateTime.Now);
        _draftTimestamp = SelectedDate.ToDateTime(loggedAt);
        _quickDraft = null;
        _editingLoggedMealId = null;
        LinkCatalogFood(null, null);
        _editingMealIngredients = [];
        IsMealContextLocked = false;
        SetIngredients([]);
        IsEditingExisting = false;
        EditingItemId = Guid.NewGuid();
        EditingMealType = mealType;
        EditingItemName = string.Empty;
        EditingServingSize = 100;
        EditingServingUnit = "g";
        EditingServingsCount = 1.0;
        // Nothing is invented: every nutrient field starts empty until she types it.
        ClearPlainNutrition();
        IsQuickAddCaloriesVisible = false;
        IsBarcodeScannerVisible = false;
        ShowsMoreWays = false;
        SpokenFoodsNote = string.Empty;
        IsFastLoggingVisible = true;
        IsEditModalVisible = true;
        await LoadFastLoggingShelvesAsync();
    }

    /// <summary>Opens the editor for an existing entry.</summary>
    [RelayCommand]
    public Task OpenEditFoodAsync(FoodLogEntry item) => OpenEditFoodCoreAsync(item, false);

    /// <summary>Opens an item for editing, locking the meal and time when the editor was reached from that meal's own</summary>
    /// sheet.</summary>
    private async Task OpenEditFoodCoreAsync(FoodLogEntry item, bool lockContext)
    {
        if (item.IsPreview)
        {
            // Nutrition's day has no amounts to edit; the diary's own answer follows within the same load.
            await _dateLoadLock.WaitAsync();
            _dateLoadLock.Release();
            if (MealSections.SelectMany(section => section.Items).FirstOrDefault(entry => entry.Id == item.Id && !entry.IsPreview)
                is not { } loaded) return;
            item = loaded;
        }

        if (IsWriting || IsLoadError)
            return;

        // The row belongs to the day on screen. Its timestamp can fall on another date.
        _draftDate = SelectedDate;
        _draftTimestamp = item.LoggedAtTimestamp;
        _quickDraft = null;
        _editingLoggedMealId = item.LoggedMealId;
        StopPortionScaling();
        LinkCatalogFood(item.CatalogFoodSeedCode, item.Name);
        _editingMealIngredients = [];
        SetIngredients(item.Ingredients);

        if (item.LoggedMealId is > 0 && _overviewUseCase is not null)
        {
            List<NutritionMealIngredient> ingredients;
            try
            {
                ingredients = (await _overviewUseCase.GetMealIngredientsAsync(item.LoggedMealId.Value))
                    .Select(NutritionPresentationMapper.ToMealIngredient)
                    .ToList();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[FoodLog] Loading meal ingredients failed ({ex.GetType().Name}).");
                ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_OpenMealFailed"));
                return;
            }

            if (ingredients.Count == 0)
            {
                ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_MealHasNoEditableIngredients"));
                return;
            }

            _editingMealIngredients = ingredients;
            SetMealIngredients(_editingMealIngredients);
        }

        IsFastLoggingVisible = false;
        IsQuickAddCaloriesVisible = false;
        IsBarcodeScannerVisible = false;
        IsEditingExisting = true;
        IsMealContextLocked = lockContext || item.LoggedMealId is > 0;
        EditingItemId = item.Id;
        EditingMealType = item.MealType;
        EditingItemName = item.Name;
        EditingMealName = item.DisplayName;
        EditingServingSize = item.ServingSize;
        EditingServingUnit = item.ServingUnit;
        EditingServingsCount = item.ServingsCount;
        LoadPlainNutrition(item.Calories, item.Protein, item.Carbs, item.Fat);
        // A catalog food keeps its nutrients per gram, so a changed amount changes the totals too.
        if (item.CatalogFoodSeedCode is not null) StartPortionScaling(showPortionEditor: false);

        // "Added to your diary" from an earlier save is not about the food being edited.
        IsStatusVisible = false;
        IsEditModalVisible = true;
    }

    /// <summary>Closes the food editor.</summary>
    [RelayCommand]
    public void CloseEditModal()
    {
        ResetRecipeBuilder();
        _barcodeScan?.Cancel();
        _barcodeScan?.NextRevision();
        IsEditModalVisible = false;
        IsQuickAddCaloriesVisible = false;
        IsBarcodeScannerVisible = false;
        IsQuickSelectionMode = false;
        ClearQuickFoodSelection();
        _editingLoggedMealId = null;
        LinkCatalogFood(null, null);
        StopPortionScaling();
        _editingMealIngredients = [];
        IsMealContextLocked = false;
        CancelFoodSearch();
    }

    /// <summary>Refreshes the editing context when the lock changes.</summary>
    partial void OnIsMealContextLockedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowsMealPicker));
        NotifyEditingContextProperties();
    }

    /// <summary>Refreshes the editing flags when the mode changes.</summary>
    partial void OnIsEditingExistingChanged(bool value) =>
        NotifyEditingContextProperties();

    /// <summary>Refreshes the editing flags when the meal changes.</summary>
    partial void OnEditingMealTypeChanged(MealType value)
    {
        OnPropertyChanged(nameof(MealContextSummary));
        OnPropertyChanged(nameof(SelectedMealCategoryOption));
    }

    /// <summary>Raises the editing properties the page binds.</summary>
    private void NotifyEditingContextProperties()
    {
        OnPropertyChanged(nameof(CanDeleteEditingFood));
        OnPropertyChanged(nameof(MealContextSummary));
        OnPropertyChanged(nameof(EditModalTitle));
    }

    /// <summary>Fills the ingredient editors from a stored meal and starts tracking their totals.</summary>
    private void SetIngredients(IReadOnlyList<FoodHistoryIngredient> ingredients)
    {
        EditingIngredients.Clear();
        foreach (var ingredient in ingredients)
            EditingIngredients.Add(new HistoryIngredientEditor(ingredient));
        IsGroupedEditor = ingredients.Count > 0;
        TrackEditingIngredientTotals();
    }

    /// <summary>
    /// The meal being edited arrives with per-100 g macros, so each row can show the nutrition of the
    /// portion it is about to save and the sheet can total them while quantities change.
    /// </summary>
    private void SetMealIngredients(IReadOnlyList<NutritionMealIngredient> ingredients)
    {
        EditingIngredients.Clear();
        foreach (var ingredient in ingredients)
            EditingIngredients.Add(new HistoryIngredientEditor(
                new FoodHistoryIngredient(ingredient.FoodItemId, ingredient.Name, ingredient.Grams),
                ingredient.Calories, ingredient.Protein, ingredient.Carbs, ingredient.Fats));
        IsGroupedEditor = ingredients.Count > 0;
        TrackEditingIngredientTotals();
    }

    /// <summary>Subscribes to each ingredient editor so a changed weight updates the draft's totals.</summary>
    private void TrackEditingIngredientTotals()
    {
        foreach (var editor in EditingIngredients)
        {
            editor.PropertyChanged -= OnEditingIngredientChanged;
            editor.PropertyChanged += OnEditingIngredientChanged;
        }

        NotifyEditingIngredientTotals();
    }

    /// <summary>Recalculates the editing totals when a field changes.</summary>
    private void OnEditingIngredientChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HistoryIngredientEditor.GramsText))
            NotifyEditingIngredientTotals();
    }

    /// <summary>Re-publishes the four draft totals after an ingredient changed.</summary>
    private void NotifyEditingIngredientTotals()
    {
        OnPropertyChanged(nameof(EditDraftCaloriesText));
        OnPropertyChanged(nameof(EditDraftProteinText));
        OnPropertyChanged(nameof(EditDraftCarbsText));
        OnPropertyChanged(nameof(EditDraftFatsText));
    }

    /// <summary>
    /// NM02: an incomplete or invalid amount draft blocks the commit instead of quietly resending
    /// the previous value for that ingredient.
    /// </summary>
    private bool ValidateEditingIngredients()
    {
        if (EditingIngredients.All(ingredient => ingredient.TryGetGrams(out _)))
            return true;

        ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_AmountError"));
        return false;
    }

    /// <summary>The entry the editor would save: its identity, context and the values currently entered.</summary>
    private FoodLogEntry BuildDraft()
    {
        return new(EditingItemId, _currentLogId, EditingMealType,
            EditingItemName.Trim(), EditingServingSize, EditingServingUnit, EditingServingsCount,
            EditingCalories, EditingProtein, EditingCarbs, EditingFat, _draftTimestamp)
        {
            Ingredients = EditingIngredients.Select(i => new FoodHistoryIngredient(i.FoodItemId, i.Name, i.Grams))
                .ToList(),
            LoggedMealId = _editingLoggedMealId,
            CatalogFoodSeedCode = LinkedCatalogFoodSeedCode
        };
    }

    /// <summary>Saves the food entry.</summary>
    [RelayCommand]
    public async Task SaveFoodItemAsync()
    {
        if (IsWriting || !IsEditModalVisible) return;
        if (string.IsNullOrWhiteSpace(EditingItemName))
        {
            ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_EnterFoodName"));
            return;
        }
        if (ShowsPlainFoodFields && !TryReadNutrient(PlainCaloriesText, out _))
        {
            ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_EnterCalories"));
            return;
        }

        if (IsLabelForm)
        {
            ContinueToAmount();
            return;
        }

        if (!ValidateEditingIngredients() || !ValidatePortion())
            return;

        var draft = BuildDraft();
        var date = _draftDate;
        var editing = IsEditingExisting;
        var quick = _quickDraft;
        var mealId = _editingLoggedMealId;

        // NM02: snapshot the validated portions and the meal context before the awaited write. Rows are
        // matched by row identity, so two occurrences of one food keep their own amounts, and an
        // untouched row keeps its original record instead of being resaved from a display value.
        var resolvedGrams = GroupedMealEditProjection.ResolveAmounts(
            _editingMealIngredients.Select(ingredient => ingredient.Grams).ToArray(),
            _editingMealIngredients.Select(ingredient => ingredient.FoodItemId).ToArray(),
            EditingIngredients
                .Select((row, index) => row.IsUnchanged
                    ? (IngredientPortionEdit?)null
                    : new IngredientPortionEdit(index, row.FoodItemId, row.Grams))
                .ToArray());
        var ingredientSnapshot = _editingMealIngredients
            .Select((original, index) => resolvedGrams[index] == original.Grams
                ? original
                : original with { Grams = resolvedGrams[index], Amount = resolvedGrams[index] })
            .ToArray();
        var mealType = EditingMealType;
        var mealTime = _draftTimestamp.TimeOfDay;
        var scanned = editing || _overviewUseCase is null ? null : _package?.ToPersonalFood();

        var outcome = await CommitFoodAsync(date, async () =>
        {
            var loggedItem = NutritionPresentationMapper.ToLoggedFood(draft);
            if (mealId is > 0)
            {
                if (_overviewUseCase is null)
                    throw new InvalidOperationException("Meal editing is unavailable.");

                var ingredientDtos = NutritionPresentationMapper.ToMealIngredients(ingredientSnapshot);
                await _overviewUseCase.UpdateMealAsync(new UpdateMealRequest(
                    mealId.Value, date, mealType.ToString(), mealTime, ingredientDtos));
            }
            else if (editing) await _dailyLogUseCase.SaveFoodItemAsync(date, loggedItem, true);
            else if (quick is not null)
                await _dailyLogUseCase.ReLogFoodAsync(date, draft.MealType,
                    NutritionPresentationMapper.ToQuickSnapshot(quick), loggedItem);
            else await _dailyLogUseCase.SaveFoodItemAsync(date, loggedItem);
        }, UiTextCatalog.Get(editing ? "Nutrition_FoodLog_ItemUpdated" : "Nutrition_FoodLog_ItemAdded"),
            added: editing ? null : AddedFood(draft));
        if (outcome == FoodWriteOutcome.Confirmed && scanned is not null)
            await RememberScannedFoodAsync(scanned);
    }

    private enum FoodWriteOutcome { NotStarted, Rejected, Unconfirmed, Confirmed }

    /// <summary>Saves an entry with a fixed success message.</summary>
    private Task<FoodWriteOutcome> CommitFoodAsync(DateOnly date, Func<Task> save, string success,
        string? unconfirmedStatusKey = null, FoodsFromSheet? added = null)
    {
        return CommitFoodAsync(date, save, () => success, unconfirmedStatusKey, added);
    }

    /// <summary>The one write path for an entry: refuses a second concurrent write, reloads the day afterwards and reports</summary>
    /// a failure without losing the draft.</summary>
    private async Task<FoodWriteOutcome> CommitFoodAsync(DateOnly date, Func<Task> save,
        Func<string> successMessageProvider, string? unconfirmedStatusKey = null, FoodsFromSheet? added = null)
    {
        if (IsWriting) return FoodWriteOutcome.NotStarted;
        IsWriting = true;
        var isPageSheet = LogThroughPageAsync is not null;
        var outcome = FoodWriteOutcome.Unconfirmed;
        await _dateLoadLock.WaitAsync();
        try
        {
            await save();
            outcome = FoodWriteOutcome.Confirmed;
            if (date == SelectedDate)
            {
                IsEditModalVisible = false;
                IsFastLoggingVisible = false;
                IsQuickAddCaloriesVisible = false;
                IsBarcodeScannerVisible = false;
            }

            CancelFoodSearch();
        }
        catch (ArgumentException)
        {
            outcome = FoodWriteOutcome.Rejected;
            ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_InvalidNutritionValues"));
        }
        catch (InvalidOperationException)
        {
            ShowStatus(UiTextCatalog.Get(unconfirmedStatusKey ?? "Nutrition_FoodLog_SaveFailedRefresh"));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Food commit failed ({ex.GetType().Name}).");
            ShowStatus(
                UiTextCatalog.Get(unconfirmedStatusKey ?? "Nutrition_FoodLog_SaveFailedDraftKept"));
        }
        finally { _dateLoadLock.Release(); }

        // A write without an answer may have arrived, so the other pages read the day again then too.
        if (outcome is not FoodWriteOutcome.Rejected && !(isPageSheet && outcome == FoodWriteOutcome.Confirmed))
            await NotifyDayChangedAsync(date);
        if (isPageSheet)
        {
            // The page under the sheet has its own day, note and Undo.
            IsWriting = false;
            if (outcome == FoodWriteOutcome.Confirmed && added is not null && LogThroughPageAsync is { } logThroughPage)
                await logThroughPage(added with { SaveAsync = () => Task.CompletedTask });
            return outcome;
        }

        if (outcome == FoodWriteOutcome.Confirmed)
        {
            await LoadLogForDateAsync(SelectedDate);
            if (Breakdown.IsVisible)
                await OpenBreakdownAsync();
            var success = successMessageProvider();
            if (!string.IsNullOrWhiteSpace(success))
            {
                ShowStatus(IsLoadError ? UiTextCatalog.Get("Nutrition_FoodLog_SavedButRefreshFailed") :
                    date == SelectedDate ? success : UiTextCatalog.Format("Nutrition_FoodLog_SavedForDateFormat", success, DisplayFormat.DayMonth(date)), isSaved: !IsLoadError);
                _undoableFoods = added;
                CanUndoLoggedFood = added is not null;
            }
        }

        IsWriting = false;
        return outcome;
    }

    /// <summary>Tells Nutrition and Today that the day changed, so neither keeps the old totals or a removed dish.</summary>
    private async Task NotifyDayChangedAsync(DateOnly date)
    {
        if (_changeNotifier is null || _userIdProvider is null) return;
        try
        {
            var userId = await _userIdProvider.GetCurrentUserIdAsync();
            if (userId > 0) _changeNotifier.NotifyNutritionChanged(userId, date);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Change notice failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Deletes the food entry.</summary>
    [RelayCommand]
    public async Task DeleteFoodItemAsync()
    {
        if (IsWriting || !CanDeleteEditingFood || !IsEditModalVisible) return;
        var confirmed = await ConfirmAsync(
            UiTextCatalog.Get("Nutrition_FoodLog_DeleteItemTitle"),
            UiTextCatalog.Get("Nutrition_FoodLog_DeleteItemMessage"),
            UiTextCatalog.Get("Common_Delete"),
            UiTextCatalog.Get("Common_Cancel"));
        if (!confirmed) return;
        var id = EditingItemId;
        var overview = IsEditingLoggedMeal ? _overviewUseCase : null;
        await CommitFoodAsync(_draftDate,
            () => overview is null ? _dailyLogUseCase.DeleteFoodItemAsync(id) : overview.DeleteMealAsync(id),
            UiTextCatalog.Get("Nutrition_FoodLog_ItemDeleted"));
    }

    /// <summary>True when yesterday has food to copy. It is read for each loaded day and stays false until the answer arrives.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCopyYesterday))]
    private bool _yesterdayHasFood;

    // Days whose copy went through in this visit; a copied day never offers the copy again.
    private readonly HashSet<DateOnly> _copiedDays = [];

    /// <summary>Copy yesterday is offered only for an empty day whose yesterday has food, and not after it was copied.</summary>
    public bool CanCopyYesterday => ShowsDayCards && HasNoMeals && YesterdayHasFood && !_copiedDays.Contains(SelectedDate);

    /// <summary>Reads yesterday's totals so the copy action is offered only when there is something to copy.</summary>
    private async Task RefreshYesterdayFoodAsync(DateOnly date)
    {
        YesterdayHasFood = false;
        if (_overviewUseCase is null)
            return;
        try
        {
            var response = await _overviewUseCase.GetOverviewAsync(
                new NutritionOverviewRequest(date.AddDays(PreviousDayOffset), "Savoury"));
            if (date == SelectedDate)
                YesterdayHasFood = response.Consumed.Calories > 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Trace.WriteLine($"[FoodLog] Yesterday check failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Copies yesterday's entries into today.</summary>
    [RelayCommand(CanExecute = nameof(ShowsDayCards))]
    public async Task CopyYesterdayDiaryAsync()
    {
        // The write waits for a running load by itself.
        if (IsWriting) return;
        var targetDate = SelectedDate;
        var sourceDate = targetDate.AddDays(PreviousDayOffset);

        var count = 0;
        await CommitFoodAsync(targetDate, async () =>
        {
            count = await _dailyLogUseCase.CopyEntireDayAsync(sourceDate, targetDate);
            _copiedDays.Add(targetDate);
        }, () => count == 0
            ? UiTextCatalog.Get("Nutrition_FoodLog_NoFoodsToCopy")
            : UiTextCatalog.Format("Nutrition_FoodLog_CopiedFoodsFormat", count));
        OnPropertyChanged(nameof(CanCopyYesterday));
    }

    /// <summary>The volumes the water buttons offer.</summary>
    public ObservableCollection<int> WaterPresetVolumesMl { get; }

    /// <summary>Returns to the previous page.</summary>
    [RelayCommand]
    public async Task NavigateBackAsync()
    {
        if (_navigateBackAsync is not null)
            await _navigateBackAsync();
    }

    /// <summary>Loads one day under a lock and a version, so switching dates quickly cannot leave the older day's entries</summary>
    /// on screen.</summary>
    private async Task LoadLogForDateAsync(DateOnly date)
    {
        var version = Interlocked.Increment(ref _dateLoadVersion);
        await _dateLoadLock.WaitAsync();
        try
        {
            if (version != _dateLoadVersion)
                return;
            _ = RefreshYesterdayFoodAsync(date);
            IsLoading = true;
            IsLoadError = false;
            // Another day's figures never stand under the new date.
            IsDayPending = _shownDay != date;
            var scope = await DaySnapshotScopeAsync(date);
            if (IsDayPreview && scope?.AccountId != _previewAccountId) DropPreview();
            if (_daySnapshot is { } screen && scope is { } daySnapshotScope)
            {
                // Today's copy shows at once; the server answer refreshes it without a full-page indicator.
                var shown = await screen.HydrateAsync(daySnapshotScope);
                if (version != _dateLoadVersion || date != SelectedDate)
                    return;
                // Nutrition's day is newer than a saved copy that adds up to something else.
                if (shown is not null && IsDayPreview && !AgreesWithPreview(shown)) shown = null;
                if (shown is not null)
                {
                    ApplyLog(shown, date);
                    IsLoading = false;
                    await LoadHydrationAsync(date);
                }

                var latest = shown;
                var hydrationDue = false;
                var result = await screen.RefreshAsync(daySnapshotScope,
                    _ => _dailyLogUseCase.GetLogForDateAsync(date),
                    log =>
                    {
                        if (version != _dateLoadVersion || date != SelectedDate)
                            return;
                        ApplyLog(log, date);
                        latest = log;
                        hydrationDue = true;
                    });
                if (version != _dateLoadVersion || date != SelectedDate)
                    return;
                // A load shared with an earlier opening, or one dropped by a cache wipe, reports to no one here.
                if (screen.Current is { } current &&
                    !JsonValueEqualityComparer<DailyNutritionLogSnapshot>.Instance.Equals(current, latest))
                {
                    ApplyLog(current, date);
                    hydrationDue = true;
                }

                if (IsDayPending || IsDayPreview)
                    throw new InvalidOperationException($"The day is not known after its load ended as {result}.");
                if (hydrationDue)
                    await LoadHydrationAsync(date);
                return;
            }

            var log = await _dailyLogUseCase.GetLogForDateAsync(date);
            if (version != _dateLoadVersion || date != SelectedDate)
                return;
            ApplyLog(log, date);
            await LoadHydrationAsync(date);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Daily log load failed ({ex.GetType().Name}).");
            if (version == _dateLoadVersion)
            {
                IsLoadError = true;
                foreach (var section in MealSections)
                {
                    section.Items.Clear();
                    section.RefreshSummary();
                }

                TotalCalories = TotalProtein = TotalCarbs = TotalFat = 0;
                _shownDay = null;
                IsDayPreview = false;
            }
        }
        finally
        {
            if (version == _dateLoadVersion)
                IsLoading = false;
            _dateLoadLock.Release();
        }
    }

    /// <summary>Shows one day's log: its targets, water and notes, meals and totals.</summary>
    private void ApplyLog(DailyNutritionLogSnapshot log, DateOnly date)
    {
        _shownDay = date;
        IsDayPreview = false;
        _currentLogId = log.Id;
        TargetCalories = log.TargetCalories > 0 ? log.TargetCalories : 2000;
        TargetProtein = log.TargetProtein > 0 ? log.TargetProtein : 130;
        TargetCarbs = log.TargetCarbs > 0 ? log.TargetCarbs : 220;
        TargetFat = log.TargetFat > 0 ? log.TargetFat : 65;
        if (_hydrationDay is null)
            WaterIntakeMl = log.WaterIntakeMl;
        WaterSaveError = string.Empty;
        // A note she is writing for this day outlives the answer that arrives meanwhile.
        var hasDraft = _notesDate == date && !string.Equals(NotesText, _savedNotes, StringComparison.Ordinal);
        _savedNotes = log.Notes ?? string.Empty;
        if (hasDraft) OnPropertyChanged(nameof(CanSaveNotes));
        else NotesText = _savedNotes;

        BreakfastSection.Items.Clear();
        LunchSection.Items.Clear();
        DinnerSection.Items.Clear();
        SnackSection.Items.Clear();

        foreach (var item in log.Entries)
        {
            var section = GetSectionForMealType(item.MealType);
            var entry = NutritionPresentationMapper.FromLoggedFood(item);
            section.Items.Add(entry with
            {
                Picture = FoodTileArt.ForEntry(entry)
            });
        }

        foreach (var section in MealSections)
            section.RefreshSummary();

        TotalCalories = log.TotalCalories;
        TotalProtein = log.TotalProtein;
        TotalCarbs = log.TotalCarbs;
        TotalFat = log.TotalFat;
        IsDayPending = false;
        ShowMealRows();
    }

    /// <summary>The snapshot scope for a day, or null when no account or snapshot cache is configured.</summary>
    private async Task<ScreenScope?> DaySnapshotScopeAsync(DateOnly date)
    {
        if (_accountIdProvider is null) return null;
        var accountId = await _accountIdProvider(CancellationToken.None);
        return accountId is { } id ? new ScreenScope(id, date) : null;
    }

    /// <summary>The section a meal type belongs to.</summary>
    private MealSectionUiGroup GetSectionForMealType(MealType mealType)
    {
        return mealType switch
        {
            MealType.Breakfast => BreakfastSection,
            MealType.Lunch => LunchSection,
            MealType.Dinner => DinnerSection,
            _ => SnackSection
        };
    }

    private int _statusVersion;

    /// <summary>Names the save the status line reports, so every save draws its own check; empty for any other status.</summary>
    [ObservableProperty] private string _savedStatusNote = string.Empty;

    /// <summary>Shows a transient status line from the diary's own actions.</summary>
    private void ShowStatus(string message, bool isSaved = false)
    {
        var version = Interlocked.Increment(ref _statusVersion);
        StatusMessage = message;
        IsStatusVisible = true;
        CanUndoLoggedFood = false;
        SavedStatusNote = isSaved ? $"{version}" : string.Empty;
        _ = HideStatusAfterDelayAsync(version);
    }

    /// <summary>Clears the status line after its delay unless a newer status has superseded this timer.</summary>
    private async Task HideStatusAfterDelayAsync(int version)
    {
        try
        {
            await Task.Delay(6000);
            if (version != Volatile.Read(ref _statusVersion))
                return;

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (version == Volatile.Read(ref _statusVersion))
                    IsStatusVisible = false;
            });
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Status dismiss failed ({ex.GetType().Name}).");
        }
    }
}
