using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Recipes.Contracts;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>What the add-food sheet offers before anything is typed. Saved for the account, so the sheet opens filled.</summary>
/// <param name="Entries">Everything logged on the latest diary days, newest first.</param>
/// <param name="Phase">The cycle phase, read only when an accepted suggestion needs it.</param>
/// <param name="Recipes">Her saved recipes.</param>
public sealed record FoodShelfSnapshot(
    IReadOnlyList<LoggedFoodItemDto> Entries,
    CyclePhase? Phase,
    IReadOnlyList<RecipeSummaryDto> Recipes);

/// <summary>The add-food sheet's shelves, its search as she types, and the amount editor of a picked food.</summary>
public partial class FoodLogViewModel
{
    private const int MaximumLoggedResults = 5;
    private const int MaximumCatalogResults = 12;
    private const int MaximumOnlineResults = 12;
    private const int MaximumRecentRows = 5;
    private const double MaximumPortionGrams = 10_000;

    private readonly CachedScreen<FoodShelfSnapshot>? _shelfSnapshot;
    private IReadOnlyList<QuickFoodItemSnapshot> _loggedFoods = [];
    private int _shelfVersion;

    private string? _linkedSeedCode;
    private string? _linkedFoodName;
    private PortionBase? _portionBase;
    private bool _isScalingPortion;

    /// <summary>The nutrition of the amount a food was picked with, from which every other amount is scaled.</summary>
    private sealed record PortionBase(double Amount, double Calories, double Protein, double Carbs, double Fat);

    /// <summary>True while a picked food shows one amount field and its live totals instead of every field.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPlainFoodFields), nameof(EditModalTitle))]
    private bool _isPortionEditor;

    /// <summary>The amount in grams as typed.</summary>
    [ObservableProperty] private string _portionGramsText = string.Empty;

    /// <summary>The plain form's nutrients as typed. Empty means not entered; calories are required to save, and an empty
    /// macro is sent as zero because the contract has no blank value for it.</summary>
    [ObservableProperty] private string _plainCaloriesText = string.Empty;
    [ObservableProperty] private string _plainProteinText = string.Empty;
    [ObservableProperty] private string _plainCarbsText = string.Empty;
    [ObservableProperty] private string _plainFatText = string.Empty;

    /// <summary>True when the typed amount is not a usable number of grams.</summary>
    [ObservableProperty] private bool _hasPortionError;

    /// <summary>True when the full set of food fields is shown.</summary>
    public bool ShowsPlainFoodFields => IsPlainFoodEditor && !IsPortionEditor;

    /// <summary>The amount's calories, updated with every digit.</summary>
    public string PortionCaloriesText => DisplayFormat.Calories(EditingCalories);
    /// <summary>The amount's protein.</summary>
    public string PortionProteinText => DisplayFormat.Grams(EditingProtein);
    /// <summary>The amount's carbohydrate.</summary>
    public string PortionCarbsText => DisplayFormat.Grams(EditingCarbs);
    /// <summary>The amount's fat.</summary>
    public string PortionFatText => DisplayFormat.Grams(EditingFat);
    /// <summary>The amount's macros on one line, as the dish sheet shows them.</summary>
    public string PortionMacrosText => DisplayFormat.Macros(EditingProtein, EditingCarbs, EditingFat);
    /// <summary>The four totals as one spoken line.</summary>
    public string PortionTotalsAccessibilityText => UiTextCatalog.Format("Nutrition_FoodSearch_TotalsA11yFormat",
        PortionCaloriesText, PortionProteinText, PortionCarbsText, PortionFatText);

    /// <summary>True when enough letters are typed to search.</summary>
    public bool HasFoodQuery => CatalogFoodSearch.Fold(FoodSearchQuery).Length >= CatalogFoodSearch.MinimumQueryLength;
    /// <summary>True when the line under the search has something to say.</summary>
    public bool HasFoodSearchStatus => FoodSearchStatus.Length > 0;
    /// <summary>The recent foods show only when there are some and nothing is being searched.</summary>
    public bool ShowsRecentIngredients => HasRecentIngredients && !HasFoodQuery && !HasSpokenFoods;
    /// <summary>The accepted suggestions show only when there are some and nothing is being searched.</summary>
    public bool ShowsRecentSuggestions => HasRecentSuggestions && !HasFoodQuery && !HasSpokenFoods;
    /// <summary>The recipes show only when there are some and nothing is being searched.</summary>
    public bool ShowsSavedRecipes => HasSavedRecipes && !HasFoodQuery && !HasSpokenFoods;

    private static bool IsRussian => LocalizationService.ActiveLanguage == LocalizationService.RussianLanguageCode;

    /// <summary>Keeps the visibility of the status line in step with its text.</summary>
    partial void OnFoodSearchStatusChanged(string value) => OnPropertyChanged(nameof(HasFoodSearchStatus));

    /// <summary>Shows the matches for the letters typed so far. The search runs on the phone, so nothing is awaited and an
    /// online answer for the older text is dropped.</summary>
    partial void OnFoodSearchQueryChanged(string value)
    {
        CancelFoodSearch();
        ShowInstantResults();
        _ = SearchOnWhenNothingMatchesAsync();
        OnPropertyChanged(nameof(HasFoodQuery));
        OnPropertyChanged(nameof(ShowsCommonFoods));
        OnPropertyChanged(nameof(ShowsRecentIngredients));
        OnPropertyChanged(nameof(ShowsRecentSuggestions));
        OnPropertyChanged(nameof(ShowsSavedRecipes));
    }

    /// <summary>How long typing must rest before a word the phone does not know is looked up on the server.</summary>
    internal static readonly TimeSpan SearchOnDelay = TimeSpan.FromMilliseconds(700);

    /// <summary>A word with no match on the phone is looked up on the server by itself, so nobody has to ask for it.</summary>
    private async Task SearchOnWhenNothingMatchesAsync()
    {
        if (!HasFoodQuery || HasFoodSearchResults) return;
        var query = FoodSearchQuery;
        await Task.Delay(SearchOnDelay);
        if (query == FoodSearchQuery && !HasFoodSearchResults && !IsSearchingFood && IsFastLoggingVisible)
            await SearchMoreFoodsAsync();
    }

    /// <summary>Lists her own foods, then the catalog.</summary>
    private void ShowInstantResults()
    {
        var rows = InstantRows();
        ReplaceRows(FoodSearchResults, rows, keepSelected: true);
        OnPropertyChanged(nameof(HasFoodSearchResults));
        OnPropertyChanged(nameof(CanSelectSeveralFoods));
        FoodSearchStatus = HasFoodQuery && rows.Count == 0
            ? UiTextCatalog.Format("Nutrition_FoodSearch_NoMatchFormat", FoodSearchQuery.Trim())
            : string.Empty;
    }

    private List<QuickFood> InstantRows()
    {
        if (!HasFoodQuery)
            return [];
        var found = DiaryFoodSearch.Search(FoodSearchQuery, _loggedFoods, IsRussian, MaximumLoggedResults, MaximumCatalogResults);
        return found.Logged.Select(food => ToRow(food, "Nutrition_FoodSearch_LoggedFormat"))
            .Concat(found.Catalog.Select(food => ToRow(food, null)))
            .ToList();
    }

    /// <summary>Looks for more foods on the server and adds them under the matches already on screen.</summary>
    [RelayCommand]
    private async Task SearchMoreFoodsAsync()
    {
        if (!HasFoodQuery || IsWriting) return;
        CancelFoodSearch();
        var query = FoodSearchQuery.Trim();
        var cancellation = new CancellationTokenSource();
        _foodSearchCancellation = cancellation;
        IsSearchingFood = true;
        FoodSearchStatus = UiTextCatalog.Get("Nutrition_FoodSearch_Searching");
        try
        {
            // Only a plain food name may be sent on to USDA; any other text is matched against our own catalog and her foods.
            var online = _dailyLogUseCase.ValidateOnlineFoodSearchQuery(query);
            var foods = online.IsAccepted
                ? await _dailyLogUseCase.SearchOnlineFoodsAsync(online.NormalizedQuery, MaximumOnlineResults, cancellation.Token)
                : await _dailyLogUseCase.SearchLocalFoodsAsync(query, MaximumOnlineResults, cancellation.Token);
            if (cancellation.IsCancellationRequested || query != FoodSearchQuery.Trim())
                return;

            var rows = InstantRows();
            var known = rows.Select(row => row.CatalogFoodSeedCode).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var names = rows.Select(row => CatalogFoodSearch.Fold(row.Name)).ToHashSet(StringComparer.Ordinal);
            var before = rows.Count;
            rows.AddRange(foods
                .Where(food => (food.SeedCode is null || known.Add(food.SeedCode)) && names.Add(CatalogFoodSearch.Fold(food.Name)))
                .Select(food => WithSource(ToRow(ToSnapshot(food), null), food.IsOpenFoodFacts)));
            ReplaceRows(FoodSearchResults, rows, keepSelected: true);
            OnPropertyChanged(nameof(HasFoodSearchResults));
            OnPropertyChanged(nameof(CanSelectSeveralFoods));
            FoodSearchStatus = rows.Count > before
                ? string.Empty
                : UiTextCatalog.Get("Nutrition_FoodSearch_NothingMore");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Online food search failed ({ex.GetType().Name}).");
            if (!cancellation.IsCancellationRequested)
                FoodSearchStatus = UiTextCatalog.Get("Nutrition_FoodSearch_Offline");
        }
        finally
        {
            if (_foodSearchCancellation == cancellation)
            {
                _foodSearchCancellation = null;
                IsSearchingFood = false;
            }

            cancellation.Dispose();
        }
    }

    /// <summary>A server food as a 100 g entry, named in the app's language when the catalog knows it.</summary>
    private static QuickFoodItemSnapshot ToSnapshot(FastLookupFoodItemDto food) => new(
        CatalogFoodSearch.Find(food.SeedCode) is { } known ? DiaryFoodSearch.KitchenName(known, IsRussian) : food.Name,
        DiaryFoodSearch.DefaultGrams, DiaryFoodSearch.GramUnit, 1, food.Calories, food.Protein, food.Carbs, food.Fats,
        string.Empty, CatalogFoodSeedCode: food.SeedCode, Category: food.Category);

    /// <summary>Names Open Food Facts beside the amount, as its licence asks wherever its values are shown.</summary>
    private static QuickFood WithSource(QuickFood row, bool isOpenFoodFacts) => isOpenFoodFacts
        ? row with
        {
            Detail = UiTextCatalog.Format("Nutrition_FoodSearch_AmountSourceFormat", row.Detail,
                UiTextCatalog.Get(FoodCatalogProvenanceRule.OpenFoodFactsSourceKey))
        }
        : row;

    /// <summary>A food row with its amount spelled out under the name.</summary>
    private static QuickFood ToRow(QuickFoodItemSnapshot food, string? detailFormatKey)
    {
        var unit = food.ServingUnit is "g" or "" ? UiTextCatalog.Get("Nutrition_Unit_GramsShort") : food.ServingUnit;
        var amount = $"{DisplayFormat.Decimal2(food.ServingSize * Math.Max(1, food.ServingsCount))} {unit}";
        return NutritionPresentationMapper.FromQuickSnapshot(food with
        {
            Detail = detailFormatKey is null ? amount : UiTextCatalog.Format(detailFormatKey, amount)
        });
    }

    /// <summary>Changes only the rows that differ, so the list does not blink between letters. A ticked row stays, at the
    /// top, until it is logged or cleared.</summary>
    private void ReplaceRows(ObservableCollection<QuickFoodItemUiModel> rows, IReadOnlyList<QuickFood> foods, bool keepSelected)
    {
        var kept = keepSelected ? rows.Where(row => row.IsSelected).ToList() : [];
        var keptKeys = kept.Select(row => Key(row.Item)).ToHashSet();
        var wanted = kept.Select(row => row.Item).Concat(foods.Where(food => !keptKeys.Contains(Key(food)))).ToList();
        var existing = rows.DistinctBy(row => Key(row.Item)).ToDictionary(row => Key(row.Item));
        for (var index = 0; index < wanted.Count; index++)
        {
            var key = Key(wanted[index]);
            if (index < rows.Count && Key(rows[index].Item) == key)
                continue;
            var row = existing.TryGetValue(key, out var known) && known.IsSelected
                ? known
                : new QuickFoodItemUiModel(wanted[index], OnQuickFoodSelectionChanged);
            if (index < rows.Count) rows[index] = row;
            else rows.Add(row);
        }

        while (rows.Count > wanted.Count)
            rows.RemoveAt(rows.Count - 1);
        UpdateMultiSelectionSummary();

        static (string, string, double, string?, Guid?) Key(QuickFood food) =>
            (food.Name, food.Detail, food.Calories, food.CatalogFoodSeedCode, food.SourceId);
    }

    /// <summary>Fills the shelves: the saved copy at once, then the server's answer when it differs. Neither blocks the
    /// sheet or shows a spinner, and one read serves the recent foods, the suggestions and the search.</summary>
    private async Task LoadFastLoggingShelvesAsync()
    {
        var version = ++_shelfVersion;
        FoodSearchQuery = string.Empty;
        FoodSearchStatus = string.Empty;
        ClearQuickFoodSelection();
        ShowInstantResults();
        // What this sheet showed last stands from its first frame; the answer below changes only the rows that differ.
        if (_lastShelf is { } last)
        {
            FillShelf(last, EditingMealType);
        }
        else
        {
            RecentIngredients.Clear();
            RecentSuggestions.Clear();
            SavedRecipes.Clear();
            ShowCommonFoods();
        }

        try
        {
            var accountId = _shelfSnapshot is null || _accountIdProvider is null
                ? null
                : await _accountIdProvider(CancellationToken.None);
            if (version != _shelfVersion) return;
            if (_shelfSnapshot is not { } screen || accountId is not { } id)
            {
                ShowShelf(await FetchShelfAsync(CancellationToken.None), version);
                return;
            }

            var scope = new ScreenScope(id);
            if (await screen.HydrateAsync(scope) is { } copy)
                ShowShelf(copy, version);
            var result = await screen.RefreshAsync(scope, FetchShelfAsync, fresh => ShowShelf(fresh, _shelfVersion));
            // An earlier opening may have started the shared read; its answer still belongs on this sheet.
            if (screen.Current is { } latest)
                ShowShelf(latest, version);
            else if (result is ScreenRefreshResult.Failed or ScreenRefreshResult.Offline)
                ReportShelfUnavailable(version);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Trace.WriteLine($"[FoodLog] Fast-logging shelves unavailable ({ex.GetType().Name}).");
            ReportShelfUnavailable(version);
        }
    }

    /// <summary>Says that recent foods are missing, unless she already searches the catalog on the phone.</summary>
    private void ReportShelfUnavailable(int version)
    {
        if (version == _shelfVersion && !HasFoodQuery && !HasSpokenFoods)
            FoodSearchStatus = UiTextCatalog.Get("Food_Log_RecentUnavailable");
    }

    private async Task<FoodShelfSnapshot> FetchShelfAsync(CancellationToken cancellationToken)
    {
        var entriesTask = _dailyLogUseCase.GetRecentFoodsAsync(DateOnly.FromDateTime(DateTime.Today), cancellationToken);
        var recipesTask = FetchRecipesAsync(cancellationToken);
        await Task.WhenAll(entriesTask, recipesTask);
        var entries = await entriesTask;
        CyclePhase? phase = null;
        if (entries.Any(entry => entry.AcceptedSuggestionName is not null))
        {
            try
            {
                phase = await _dailyLogUseCase.GetPhaseForDateAsync(DateOnly.FromDateTime(DateTime.Today), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Trace.WriteLine($"[FoodLog] Phase for suggestions unavailable ({ex.GetType().Name}).");
            }
        }

        return new FoodShelfSnapshot(entries, phase, await recipesTask);
    }

    private async Task<IReadOnlyList<RecipeSummaryDto>> FetchRecipesAsync(CancellationToken cancellationToken) =>
        _getRecipesAndTemplatesUseCase is null
            ? []
            : (await _getRecipesAndTemplatesUseCase.ExecuteAsync(cancellationToken: cancellationToken)).Recipes;

    /// <summary>Puts one shelf on the open sheet.</summary>
    private void ShowShelf(FoodShelfSnapshot shelf, int version)
    {
        if (version != _shelfVersion) return;
        RememberShelf(shelf);
        if (!IsEditModalVisible || !IsFastLoggingVisible) return;

        FillShelf(shelf, EditingMealType);
        // Letters typed while the shelf was loading now also match her own foods. An online search in flight finishes itself,
        // and the notes about spoken foods stay.
        if (HasFoodQuery && !IsSearchingFood && !HasSpokenFoods)
            ShowInstantResults();
    }

    private void RememberShelf(FoodShelfSnapshot shelf)
    {
        _lastShelf = shelf;
        _loggedFoods = RecentFoodShelf.Ingredients(shelf.Entries, null, int.MaxValue);
    }

    /// <summary>Lists one shelf for a meal: her recent foods, the suggestions, her recipes, then the common foods.</summary>
    private void FillShelf(FoodShelfSnapshot shelf, MealType mealType)
    {
        RememberShelf(shelf);
        ReplaceRows(RecentIngredients, Rows(RecentFoodShelf.Ingredients(shelf.Entries, mealType, MaximumRecentRows)), true);
        ReplaceRows(RecentSuggestions, shelf.Phase is { } phase
            ? Rows(RecentFoodShelf.AcceptedSuggestions(shelf.Entries, mealType, phase))
            : [], true);
        var recipes = shelf.Recipes.Select(NutritionPresentationMapper.FromRecipeSummary).ToList();
        if (!recipes.Select(recipe => (recipe.Id, recipe.Name)).SequenceEqual(SavedRecipes.Select(recipe => (recipe.Id, recipe.Name))))
        {
            SavedRecipes.Clear();
            foreach (var recipe in recipes)
                SavedRecipes.Add(recipe);
        }

        ShowCommonFoods();

        static List<QuickFood> Rows(IReadOnlyList<QuickFoodItemSnapshot> foods) => foods.Select(food => ToRow(food, null)).ToList();
    }

    /// <summary>The catalog link to save: none once the food was renamed, because it is then another food.</summary>
    private string? LinkedCatalogFoodSeedCode =>
        string.Equals(EditingItemName.Trim(), _linkedFoodName?.Trim(), StringComparison.OrdinalIgnoreCase) ? _linkedSeedCode : null;

    /// <summary>Remembers which catalog food the editor holds, or that it holds none.</summary>
    private void LinkCatalogFood(string? seedCode, string? name)
    {
        ClearScannedFood();
        _linkedSeedCode = seedCode;
        _linkedFoodName = name;
    }

    /// <summary>Takes the editor's present values as the amount every other amount is scaled from.</summary>
    private void StartPortionScaling(bool showPortionEditor)
    {
        var amount = EditingServingSize * EditingServingsCount;
        if (IsGroupedEditor || !double.IsFinite(amount) || amount <= 0) return;
        _portionBase = new PortionBase(amount, EditingCalories, EditingProtein, EditingCarbs, EditingFat);
        if (!showPortionEditor || EditingServingUnit != DiaryFoodSearch.GramUnit) return;

        // Two servings of 75 g read as one amount of 150 g.
        _isScalingPortion = true;
        EditingServingSize = amount;
        EditingServingsCount = 1;
        _isScalingPortion = false;
        PortionGramsText = DisplayFormat.Decimal2(amount);
        HasPortionError = false;
        IsPortionEditor = true;
    }

    private void StopPortionScaling()
    {
        _portionBase = null;
        IsPortionEditor = false;
        HasPortionError = false;
        PortionGramsText = string.Empty;
        EditingFoodPicture = null;
    }

    /// <summary>Opens every field of the picked food, for a name or values she wants to change herself.</summary>
    [RelayCommand]
    private void EditFoodDetails()
    {
        if (_package is { Label: not null })
        {
            // A package is corrected on its label, so a changed value and a changed amount never mix.
            _eatenGramsText = HasPortionError ? null : PortionGramsText;
            ShowLabelForm();
            return;
        }

        if (!ValidatePortion()) return;
        LoadPlainNutrition(EditingCalories, EditingProtein, EditingCarbs, EditingFat);
        IsPortionEditor = false;
    }

    /// <summary>Recalculates the totals for the typed amount; an unfinished number keeps the last totals and blocks saving.</summary>
    partial void OnPortionGramsTextChanged(string value)
    {
        if (!IsPortionEditor) return;
        HasPortionError = !TryReadGrams(value, out var grams);
        if (!HasPortionError) EditingServingSize = grams;
    }

    /// <summary>Reads a typed nutrient: a comma or a point, never negative. Empty or unreadable text is not a value.</summary>
    private static bool TryReadNutrient(string? text, out double value)
    {
        var normalized = (text ?? string.Empty).Trim().Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value) && value >= 0;
    }

    /// <summary>The value of a macro field: an empty or unreadable field counts as zero.</summary>
    private static double ReadMacro(string? text) => TryReadNutrient(text, out var value) ? value : 0;

    /// <summary>Shows the nutrients in the plain form's fields; the typed text then drives the totals.</summary>
    private void LoadPlainNutrition(double calories, double protein, double carbs, double fat)
    {
        PlainCaloriesText = DisplayFormat.Decimal2(calories);
        PlainProteinText = DisplayFormat.Decimal2(protein);
        PlainCarbsText = DisplayFormat.Decimal2(carbs);
        PlainFatText = DisplayFormat.Decimal2(fat);
        // A text that did not change raises nothing, so the totals are always set here too.
        EditingCalories = calories;
        EditingProtein = protein;
        EditingCarbs = carbs;
        EditingFat = fat;
    }

    /// <summary>Leaves every nutrient field empty, with the totals at zero.</summary>
    private void ClearPlainNutrition()
    {
        PlainCaloriesText = string.Empty;
        PlainProteinText = string.Empty;
        PlainCarbsText = string.Empty;
        PlainFatText = string.Empty;
        EditingCalories = 0;
        EditingProtein = 0;
        EditingCarbs = 0;
        EditingFat = 0;
    }

    partial void OnPlainCaloriesTextChanged(string value) => EditingCalories = ReadMacro(value);
    partial void OnPlainProteinTextChanged(string value) => EditingProtein = ReadMacro(value);
    partial void OnPlainCarbsTextChanged(string value) => EditingCarbs = ReadMacro(value);
    partial void OnPlainFatTextChanged(string value) => EditingFat = ReadMacro(value);

    private static bool TryReadGrams(string? text, out double grams)
    {
        var normalized = (text ?? string.Empty).Trim().Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out grams) &&
               grams is > 0 and <= MaximumPortionGrams;
    }

    private bool ValidatePortion()
    {
        if (!IsPortionEditor || !HasPortionError) return true;
        ShowStatus(UiTextCatalog.Get("Nutrition_FoodLog_AmountError"));
        return false;
    }

    /// <summary>Scales the totals when the amount changes.</summary>
    private void ScalePortion()
    {
        var amount = EditingServingSize * EditingServingsCount;
        if (_isScalingPortion || _portionBase is not { } start || !double.IsFinite(amount) || amount <= 0) return;
        var ratio = amount / start.Amount;
        _isScalingPortion = true;
        // The fields of the full form show what is saved.
        LoadPlainNutrition(Math.Round(start.Calories * ratio, 1), Math.Round(start.Protein * ratio, 1),
            Math.Round(start.Carbs * ratio, 1), Math.Round(start.Fat * ratio, 1));
        _isScalingPortion = false;
    }

    /// <summary>A value she typed herself is kept, so later amounts no longer overwrite it.</summary>
    private void OnTotalsChanged()
    {
        if (!_isScalingPortion && !IsPortionEditor) _portionBase = null;
        OnPropertyChanged(nameof(PortionCaloriesText));
        OnPropertyChanged(nameof(PortionMacrosText));
        OnPropertyChanged(nameof(PortionProteinText));
        OnPropertyChanged(nameof(PortionCarbsText));
        OnPropertyChanged(nameof(PortionFatText));
        OnPropertyChanged(nameof(PortionTotalsAccessibilityText));
    }

    partial void OnEditingServingSizeChanged(double value) => ScalePortion();
    partial void OnEditingServingsCountChanged(double value) => ScalePortion();
    partial void OnEditingCaloriesChanged(double value) => OnTotalsChanged();
    partial void OnEditingProteinChanged(double value) => OnTotalsChanged();
    partial void OnEditingCarbsChanged(double value) => OnTotalsChanged();
    partial void OnEditingFatChanged(double value) => OnTotalsChanged();
}
