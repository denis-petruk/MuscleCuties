// Fast logging and quick-add flows.
// Second half of FoodLogViewModel; see its declaration for the full contract.

using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Recipes.Contracts;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>Fast logging: the recent, suggested and saved shelves, multi-select of several foods at once, and the food</summary>
/// search behind them.</summary>
public partial class FoodLogViewModel
{
    private const double DefaultQuickAddServingSize = 1.0;
    private const double DefaultQuickAddServingsCount = 1.0;
    private const string DefaultQuickAddServingUnit = "serving";
    /// <summary>Name given to a quick add that has no name of its own.</summary>
    private static string DefaultQuickAddTitle => UiTextCatalog.Get("Nutrition_QuickAdd_DefaultName");

    private CancellationTokenSource? _foodSearchCancellation;
    // The cloud idempotency key depends on the complete body; keep unresolved writes
    // past shelf reloads and date/meal navigation in this diary, never queue a background retry.
    private readonly Dictionary<(DateOnly Date, MealType Meal), IReadOnlyList<LoggedFoodItemDto>> _pendingFoodBatches = [];
    private readonly AccountSessionGate _accountSessionGate;
    private readonly long _foodBatchSessionVersion;

    [ObservableProperty] private string _foodSearchQuery = string.Empty;

    [ObservableProperty] private string _foodSearchStatus = string.Empty;

    /// <summary>The picked food's own drawing, shown beside its name in the amount editor.</summary>
    [ObservableProperty] private TileArt? _editingFoodPicture;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualEditorVisible), nameof(EditModalTitle))]
    private bool _isFastLoggingVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualEditorVisible), nameof(EditModalTitle))]
    private bool _isQuickAddCaloriesVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualEditorVisible), nameof(EditModalTitle))]
    private bool _isBarcodeScannerVisible;


    /// <summary>The quick add's nutrients as typed; empty until she enters them. Calories are required, the rest count as zero.</summary>
    [ObservableProperty] private string _quickCaloriesText = string.Empty;
    [ObservableProperty] private string _quickProteinText = string.Empty;
    [ObservableProperty] private string _quickCarbsText = string.Empty;
    [ObservableProperty] private string _quickFatText = string.Empty;
    [ObservableProperty] private string _quickCaloriesName = string.Empty;

    [ObservableProperty] private bool _isSearchingFood;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedQuickFoods), nameof(SelectedQuickFoodsSummaryText))]
    private int _selectedQuickFoodsCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedQuickFoodsSummaryText))]
    private double _selectedQuickFoodsCalories;

    /// <summary>The recently logged ingredients.</summary>
    public ObservableCollection<QuickFoodItemUiModel> RecentIngredients { get; } = [];
    /// <summary>The recently accepted suggestions.</summary>
    public ObservableCollection<QuickFoodItemUiModel> RecentSuggestions { get; } = [];
    /// <summary>The food search results.</summary>
    public ObservableCollection<QuickFoodItemUiModel> FoodSearchResults { get; } = [];
    /// <summary>The user's saved recipes.</summary>
    public ObservableCollection<RecipeSummaryItem> SavedRecipes { get; } = [];

    /// <summary>True when the manual food editor is shown.</summary>
    public bool IsManualEditorVisible => !IsFastLoggingVisible && !IsQuickAddCaloriesVisible &&
                                         !IsBarcodeScannerVisible && !IsRecipeBuilderVisible;
    /// <summary>True when there are recent ingredients.</summary>
    public bool HasRecentIngredients => RecentIngredients.Count > 0;
    /// <summary>True when there are recent suggestions.</summary>
    public bool HasRecentSuggestions => RecentSuggestions.Count > 0;
    /// <summary>True when the search returned foods.</summary>
    public bool HasFoodSearchResults => FoodSearchResults.Count > 0;
    /// <summary>True when the user has recipes.</summary>
    public bool HasSavedRecipes => SavedRecipes.Count > 0;
    /// <summary>True while the rows are chosen several at a time: they show checkboxes and a tap ticks them. At rest a row shows the food's drawing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuickSelectionToggleText))]
    private bool _isQuickSelectionMode;

    /// <summary>The quiet action that starts or ends selecting several foods.</summary>
    public string QuickSelectionToggleText => UiTextCatalog.Get(IsQuickSelectionMode
        ? "Common_Cancel" : "Nutrition_FoodSearch_SelectSeveral");

    /// <summary>The action shows only when there is a row to select.</summary>
    public bool CanSelectSeveralFoods => HasFoodSearchResults || HasRecentIngredients || HasRecentSuggestions || HasCommonFoods;

    private IEnumerable<QuickFoodItemUiModel> AllRows =>
        RecentIngredients.Concat(RecentSuggestions).Concat(FoodSearchResults).Concat(CommonFoods);

    /// <summary>Whether any shelf item is ticked for a multi-add.</summary>
    public bool HasSelectedQuickFoods => SelectedQuickFoodsCount > 0;

    /// <summary>How many items are ticked and what they add up to, so a multi-add can be checked before it is committed.</summary>
    public string SelectedQuickFoodsSummaryText =>
        UiTextCatalog.Format("Nutrition_FoodSearch_AddSelectedFormat", SelectedQuickFoodsCount, DisplayFormat.Calories(SelectedQuickFoodsCalories));

    /// <summary>Refreshes the selection total when a row is toggled.</summary>
    private void OnQuickFoodSelectionChanged(QuickFoodItemUiModel model)
    {
        UpdateMultiSelectionSummary();
    }

    /// <summary>Recomputes the multi-select summary and its visibility from the current ticks.</summary>
    private void UpdateMultiSelectionSummary()
    {
        var allSelected = AllRows.Where(x => x.IsSelected).ToList();

        SelectedQuickFoodsCount = allSelected.Count;
        SelectedQuickFoodsCalories = allSelected.Sum(x => x.Calories);
    }

    [RelayCommand]
    /// <summary>Toggles a row's selection.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "RelayCommand for ViewModel binding.")]
    public void ToggleQuickFoodSelection(QuickFoodItemUiModel? item)
    {
        if (item is null) return;
        item.IsSelected = !item.IsSelected;
    }

    /// <summary>Starts selecting several foods, or ends it and drops the ticks, so the multi-add bar never outlives the mode.</summary>
    [RelayCommand]
    private void ToggleQuickSelectionMode()
    {
        if (IsWriting) return;
        if (IsQuickSelectionMode) ClearQuickFoodSelection();
        IsQuickSelectionMode = !IsQuickSelectionMode;
    }

    /// <summary>Clears every selected row.</summary>
    [RelayCommand]
    public void ClearQuickFoodSelection()
    {
        foreach (var item in AllRows) item.IsSelected = false;
        UpdateMultiSelectionSummary();
    }

    /// <summary>Logs the selected foods in one batch.</summary>
    [RelayCommand]
    public async Task BatchLogSelectedFoodsAsync()
    {
        if (IsWriting || !IsEditModalVisible || !IsFastLoggingVisible || !CanWriteFoodBatch()) return;
        var selected = AllRows.Where(x => x.IsSelected).ToList();

        if (selected.Count == 0) return;

        var date = SelectedDate;
        var category = EditingMealType;
        var batchKey = (date, category);
        var selection = selected.Select(item => new LoggedFoodItemDto(
            Guid.Empty,
            Guid.Empty,
            category,
            item.Name,
            item.ServingSize,
            string.IsNullOrWhiteSpace(item.ServingUnit) ? "g" : item.ServingUnit,
            item.ServingsCount > 0 ? item.ServingsCount : 1.0,
            Math.Max(0, item.Calories),
            Math.Max(0, item.Protein),
            Math.Max(0, item.Carbs),
            Math.Max(0, item.Fat),
            default,
            item.Ingredients.Select(i => new LoggedIngredientDto(i.FoodItemId, i.Name, i.Grams)).ToList().AsReadOnly(),
            CatalogFoodSeedCode: item.Item.CatalogFoodSeedCode
        )).ToList();

        if (LogThroughPageAsync is not null)
        {
            await LogRowsThroughPageAsync(date, selection);
            return;
        }

        var isRetry = _pendingFoodBatches.TryGetValue(batchKey, out var pending);
        if (isRetry && !MatchesPendingFoodBatch(pending!, selection))
        {
            ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_BatchResolvePreviousSelection"));
            return;
        }

        // Bind the first exact payload once. A re-selection can change shelf order, but the
        // previous order, entry IDs and UTC timestamp must survive a manual replay.
        if (pending is null)
        {
            var timestamp = date.ToDateTime(TimeOnly.FromDateTime(DateTime.Now)).ToUniversalTime();
            pending = selection.Select(item => item with
            {
                Id = Guid.NewGuid(),
                DailyLogId = _currentLogId,
                LoggedAtTimestamp = timestamp
            }).ToList().AsReadOnly();
            _pendingFoodBatches.Add(batchKey, pending);
        }

        var count = pending.Count;
        var outcome = await CommitFoodAsync(date,
            () => _foodBatchSessionVersion == _accountSessionGate.Version
                ? _dailyLogUseCase.BatchSaveFoodItemsAsync(date, pending)
                : Task.FromException(new OperationCanceledException()),
            count == 1
                ? UiTextCatalog.Format("Nutrition_FoodLog_LoggedFoodFormat", pending[0].Name)
                : UiTextCatalog.Format("Nutrition_FoodLog_LoggedItemsFormat", count),
            "Nutrition_FoodLog_BatchUnconfirmed");

        if (!CanWriteFoodBatch()) return;
        if (outcome == FoodWriteOutcome.Confirmed)
        {
            _pendingFoodBatches.Remove(batchKey);
            ClearQuickFoodSelection();
        }
        else if (!isRetry && outcome is FoodWriteOutcome.NotStarted or FoodWriteOutcome.Rejected)
        {
            _pendingFoodBatches.Remove(batchKey);
        }
    }

    private bool CanWriteFoodBatch()
    {
        if (_foodBatchSessionVersion == _accountSessionGate.Version) return true;
        _pendingFoodBatches.Clear();
        ShowStatus(UiTextCatalog.Get("Ui_Common_Error_SessionExpired"));
        return false;
    }

    private static bool MatchesPendingFoodBatch(IReadOnlyList<LoggedFoodItemDto> pending,
        List<LoggedFoodItemDto> selection)
    {
        if (pending.Count != selection.Count) return false;
        var unmatched = selection.ToList();
        foreach (var item in pending)
        {
            var index = unmatched.FindIndex(candidate => candidate == (item with
            {
                Id = Guid.Empty,
                DailyLogId = Guid.Empty,
                LoggedAtTimestamp = default,
                Ingredients = candidate.Ingredients
            }) && item.Ingredients.SequenceEqual(candidate.Ingredients));
            if (index < 0) return false;
            unmatched.RemoveAt(index);
        }
        return true;
    }

    /// <summary>Logs one food straight away.</summary>
    [RelayCommand]
    public async Task QuickLogFoodAsync(object? param)
    {
        var item = param switch
        {
            QuickFoodItemUiModel ui => ui.Item,
            QuickFood dto => dto,
            _ => null
        };
        if (item is null || IsWriting || !IsEditModalVisible || !IsFastLoggingVisible) return;
        var date = SelectedDate;
        var category = EditingMealType;
        var draft = new FoodLogEntry(Guid.NewGuid(), _currentLogId, category, item.Name,
                item.ServingSize, item.ServingUnit, item.ServingsCount, item.Calories, item.Protein, item.Carbs,
                item.Fat,
                date.ToDateTime(TimeOnly.FromDateTime(DateTime.Now)))
        { Ingredients = item.Ingredients, CatalogFoodSeedCode = item.CatalogFoodSeedCode };
        await LogRowAsync(AddedFood(draft) with
            {
                SaveAsync = () => _dailyLogUseCase.ReLogFoodAsync(date, category,
                    NutritionPresentationMapper.ToQuickSnapshot(item), NutritionPresentationMapper.ToLoggedFood(draft))
            },
            UiTextCatalog.Format("Nutrition_FoodLog_LoggedFoodFormat", item.Name));
    }

    /// <summary>Marks the food as selected.</summary>
    [RelayCommand]
    private void SelectQuickFood(object? param)
    {
        var item = param switch
        {
            QuickFoodItemUiModel ui => ui.Item,
            QuickFood dto => dto,
            _ => null
        };
        if (IsQuickSelectionMode && param is QuickFoodItemUiModel selectable && !IsWriting)
        {
            ToggleQuickFoodSelection(selectable);
            return;
        }
        if (item is null || IsWriting)
            return;
        StopPortionScaling();
        _quickDraft = item;
        SetIngredients(item.Ingredients);
        EditingItemName = item.Name;
        EditingServingSize = item.ServingSize;
        EditingServingUnit = string.IsNullOrWhiteSpace(item.ServingUnit) ? "g" : item.ServingUnit;
        EditingServingsCount = item.ServingsCount;
        LoadPlainNutrition(Math.Max(0, item.Calories), Math.Max(0, item.Protein), Math.Max(0, item.Carbs), Math.Max(0, item.Fat));
        LinkCatalogFood(item.CatalogFoodSeedCode, item.Name);
        StartPortionScaling(showPortionEditor: true);
        EditingFoodPicture = FoodTileArt.ForProduct(item.CatalogFoodSeedCode, item.Name, item.Category);
        IsFastLoggingVisible = false;
        IsQuickAddCaloriesVisible = false;
        IsBarcodeScannerVisible = false;
        CancelFoodSearch();
    }

    /// <summary>Returns from the amount of a picked food to the search results she was browsing; nothing is logged.</summary>
    [RelayCommand]
    private void BackToFoodResults()
    {
        if (IsWriting) return;
        StopPortionScaling();
        IsFastLoggingVisible = true;
    }

    /// <summary>Opens the manual editor.</summary>
    [RelayCommand]
    private void UseManualFood()
    {
        if (IsWriting) return;
        StopPortionScaling();
        LinkCatalogFood(null, null);
        _quickDraft = null;
        SetIngredients([]);
        // The words she searched for are the likeliest name of the food that was not found.
        if (EditingItemName.Length == 0 && HasFoodQuery) EditingItemName = FoodSearchQuery.Trim();
        IsFastLoggingVisible = false;
        IsQuickAddCaloriesVisible = false;
        IsBarcodeScannerVisible = false;
        CancelFoodSearch();
    }

    /// <summary>Opens the quick calorie entry.</summary>
    [RelayCommand]
    public void OpenQuickAddCalories()
    {
        if (IsWriting) return;
        QuickCaloriesText = string.Empty;
        QuickProteinText = string.Empty;
        QuickCarbsText = string.Empty;
        QuickFatText = string.Empty;
        QuickCaloriesName = string.Empty;
        IsFastLoggingVisible = false;
        IsBarcodeScannerVisible = false;
        IsQuickAddCaloriesVisible = true;
        CancelFoodSearch();
    }

    /// <summary>Closes the quick calorie entry.</summary>
    [RelayCommand]
    public void CancelQuickAddCalories()
    {
        if (IsWriting) return;
        IsQuickAddCaloriesVisible = false;
        IsBarcodeScannerVisible = false;
        IsFastLoggingVisible = true;
    }

    /// <summary>Logs the quick calorie entry.</summary>
    [RelayCommand]
    public async Task SaveQuickCaloriesAsync()
    {
        if (IsWriting || !IsEditModalVisible || !IsQuickAddCaloriesVisible) return;

        var date = SelectedDate;
        var category = EditingMealType;
        var name = string.IsNullOrWhiteSpace(QuickCaloriesName) ? DefaultQuickAddTitle : QuickCaloriesName.Trim();
        if (!TryReadNutrient(QuickCaloriesText, out var calories))
        {
            ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_EnterCalories"));
            return;
        }
        var protein = ReadMacro(QuickProteinText);
        var carbs = ReadMacro(QuickCarbsText);
        var fat = ReadMacro(QuickFatText);

        var draft = new LoggedFoodEntry(
            Guid.NewGuid(),
            _currentLogId,
            category,
            name,
            DefaultQuickAddServingSize,
            DefaultQuickAddServingUnit,
            DefaultQuickAddServingsCount,
            calories,
            protein,
            carbs,
            fat,
            date.ToDateTime(TimeOnly.FromDateTime(DateTime.Now)),
            []
        );

        await CommitFoodAsync(date,
            () => _dailyLogUseCase.SaveFoodItemAsync(date, NutritionPresentationMapper.ToLoggedFood(draft)),
            UiTextCatalog.Format("Nutrition_FoodLog_LoggedFoodCaloriesFormat", name, DisplayFormat.Calories(calories)),
            added: new FoodsFromSheet(name, calories, date, [draft.Id]));

        IsQuickAddCaloriesVisible = false;
        IsBarcodeScannerVisible = false;
    }

    private const float DefaultRecipeServingGrams = 100f;
    private const float DefaultRecipeServingsCount = 1f;
    private const string GramsUnit = "g";

    /// <summary>Logs one recipe as a meal.</summary>
    [RelayCommand]
    public async Task LogRecipeAsync(RecipeSummaryItem? recipe)
    {
        if (recipe is null || IsWriting) return;
        var date = SelectedDate;
        var mealType = EditingMealType;

        var servingGrams = recipe.PerServingGrams > 0f ? recipe.PerServingGrams : DefaultRecipeServingGrams;
        var servingsCount = DefaultRecipeServingsCount;
        var calories = recipe.PerServingCalories;
        var protein = recipe.PerServingProtein;
        var carbs = recipe.PerServingCarbs;
        var fats = recipe.PerServingFats;

        var loggedItem = new LoggedFoodEntry(
            Id: Guid.NewGuid(),
            DailyLogId: _currentLogId,
            MealType: mealType,
            Name: recipe.Name,
            ServingSize: servingGrams,
            ServingUnit: GramsUnit,
            ServingsCount: servingsCount,
            Calories: calories,
            Protein: protein,
            Carbs: carbs,
            Fat: fats,
            LoggedAtTimestamp: date.ToDateTime(TimeOnly.FromDateTime(DateTime.Now)),
            Ingredients: []
        );

        await LogRowAsync(new FoodsFromSheet(recipe.Name, calories, date, [loggedItem.Id])
            {
                SaveAsync = () => _dailyLogUseCase.SaveFoodItemAsync(date, NutritionPresentationMapper.ToLoggedFood(loggedItem))
            },
            UiTextCatalog.Format("Nutrition_FoodLog_LoggedRecipeFormat", DisplayFormat.Decimal2(servingsCount),
                recipe.Name, DisplayFormat.Calories(calories)));
    }

    /// <summary>Saves the edited meal as a template.</summary>
    [RelayCommand]
    public async Task SaveMealAsTemplateAsync(object? param)
    {
        if (IsWriting || _saveMealTemplateUseCase is null) return;
        var mealType = param switch
        {
            MealType m => m,
            string s when Enum.TryParse<MealType>(s, out var parsed) => parsed,
            _ => EditingMealType
        };

        var section = GetSectionForMealType(mealType);
        if (section.Items.Count == 0)
        {
            ShowStatus(UiTextCatalog.Format("Nutrition_FoodLog_NoItemsForTemplateFormat", section.Title));
            return;
        }

        var templateItems = section.Items.Select(item => new MealTemplateItem(
            Id: Guid.NewGuid(),
            Name: item.Name,
            ServingSize: (float)item.ServingSize,
            ServingUnit: item.ServingUnit,
            ServingsCount: (float)item.ServingsCount,
            Calories: (float)item.Calories,
            Protein: (float)item.Protein,
            Carbs: (float)item.Carbs,
            Fats: (float)item.Fat
        )).ToList();

        var templateName = UiTextCatalog.Format(
            "Nutrition_Template_NameFormat",
            UiTextCatalog.Get($"Nutrition_MealType_{mealType}"),
            DateTime.Today);
        var request = NutritionPresentationMapper.CreateSaveMealTemplateRequest(templateName, (int)mealType, templateItems);
        IsWriting = true;
        try
        {
            await _saveMealTemplateUseCase.ExecuteAsync(request);
            ShowStatus(UiTextCatalog.Format("Nutrition_Template_SavedFormat", templateName));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Saving meal template failed ({ex.GetType().Name}).");
            ShowStatus(UiTextCatalog.Get("Nutrition_Template_SaveFailed"));
        }
        finally
        {
            IsWriting = false;
        }
    }

    /// <summary>Saves the entry's notes.</summary>
    [RelayCommand]
    public async Task SaveNotesAsync()
    {
        if (IsWriting || IsLoading || !CanSaveNotes) return;
        IsWriting = true;
        try
        {
            var saved = string.IsNullOrWhiteSpace(NotesText) ? null : NotesText.Trim();
            await _dailyLogUseCase.UpdateNotesAsync(SelectedDate, saved);
            _savedNotes = saved ?? string.Empty;
            NotesText = _savedNotes;
            ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_NotesSaved"), isSaved: true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Saving notes failed ({ex.GetType().Name}).");
            ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_NotesSaveFailed"));
        }
        finally
        {
            IsWriting = false;
        }
    }

    /// <summary>Opens the recipe for editing.</summary>
    [RelayCommand]
    public async Task EditRecipeAsync(RecipeSummaryItem? recipe)
    {
        if (recipe is null || IsWriting || _getRecipesAndTemplatesUseCase is null) return;
        try
        {
            var detailsDto = await _getRecipesAndTemplatesUseCase.GetRecipeAsync(recipe.Id);
            var details = detailsDto is null ? null : NutritionPresentationMapper.FromRecipeDetails(detailsDto);
            if (details is null)
            {
                ShowStatus(UiTextCatalog.Get("Nutrition_Recipe_Unavailable"));
                return;
            }

            LoadSavedRecipeIntoEditor(details);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Loading recipe failed ({ex.GetType().Name}).");
            ShowStatus(UiTextCatalog.Get("Nutrition_Recipe_Unavailable"));
        }
    }

    /// <summary>Deletes the recipe after confirmation.</summary>
    [RelayCommand]
    public async Task DeleteRecipeAsync(RecipeSummaryItem? recipe)
    {
        if (recipe is null || IsWriting || _getRecipesAndTemplatesUseCase is null) return;

        var confirmed = await ConfirmAsync(
            UiTextCatalog.Get("Nutrition_Recipe_DeleteTitle"),
            UiTextCatalog.Format("Nutrition_Recipe_DeleteMessage", recipe.Name),
            UiTextCatalog.Get("Common_Delete"),
            UiTextCatalog.Get("Common_Cancel"));
        if (!confirmed) return;

        IsWriting = true;
        try
        {
            await _getRecipesAndTemplatesUseCase.DeleteRecipeAsync(recipe.Id);
            var stale = SavedRecipes.FirstOrDefault(saved => saved.Id == recipe.Id);
            if (stale is not null)
                SavedRecipes.Remove(stale);
            NotifyShelfVisibility();
            ShowStatus(UiTextCatalog.Get("Nutrition_Recipe_Deleted"));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Deleting recipe failed ({ex.GetType().Name}).");
            ShowStatus(UiTextCatalog.Get("Nutrition_Recipe_DeleteFailed"));
        }
        finally
        {
            IsWriting = false;
        }
    }

    /// <summary>Asks the user to confirm the action.</summary>
    private static Task<bool> ConfirmAsync(string title, string message, string accept, string cancel) =>
        Shell.Current is { } shell
            ? shell.DisplayAlertAsync(title, message, accept, cancel)
            : Task.FromResult(true);

    /// <summary>Re-publishes whether each shelf has anything to show after a load.</summary>
    private void NotifyShelfVisibility()
    {
        OnPropertyChanged(nameof(CanSelectSeveralFoods));
        OnPropertyChanged(nameof(HasRecentIngredients));
        OnPropertyChanged(nameof(HasRecentSuggestions));
        OnPropertyChanged(nameof(HasSavedRecipes));
        OnPropertyChanged(nameof(ShowsCommonFoods));
        OnPropertyChanged(nameof(ShowsRecentIngredients));
        OnPropertyChanged(nameof(ShowsRecentSuggestions));
        OnPropertyChanged(nameof(ShowsSavedRecipes));
    }

    /// <summary>Abandons a search in flight so its results cannot land after the finder moved on.</summary>
    private void CancelFoodSearch()
    {
        _foodSearchCancellation?.Cancel();
        _foodSearchCancellation = null;
        IsSearchingFood = false;
    }
}
