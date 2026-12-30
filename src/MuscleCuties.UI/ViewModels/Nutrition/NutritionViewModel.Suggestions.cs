// Meal ideas for one meal.
// Second half of NutritionViewModel; see its declaration for the full contract.

using System.Globalization;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>Suggestion state for the nutrition page: the meal-idea sheet and the meal detail opened from it.</summary>
public partial class NutritionViewModel
{
    private static readonly string[] SuggestionIconPalette =
    [
        "BowlSalad24",
        "FoodEgg24",
        "FoodToast24",
        "FoodGrains24",
        "FoodChickenLeg24",
        "FoodCarrot24",
        "BowlChopsticks24",
        "FoodCake24",
        "FoodPizza24",
        "FoodFish24",
        "LeafThree24",
        "Food24"
    ];

    private readonly HashSet<string> _shownConceptNames = new();
    private bool _returnToMealEditorAfterSuggestion;
    [ObservableProperty] private ObservableCollection<DayMealPlanItem> _dayPlanMeals = new();
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasDayPlanUnknownNote))] private string _dayPlanUnknownNote = string.Empty;
    [ObservableProperty] private bool _isLoadingSuggestions;
    [ObservableProperty] private bool _isMealDetailVisible;
    [ObservableProperty] private bool _isMealTypePickerVisible;
    [ObservableProperty] private bool _isSuggestionModalVisible;
    [ObservableProperty] private string _mealSuggestionError = string.Empty;
    [ObservableProperty] private ObservableCollection<MealSuggestionItem> _mealSuggestions = new();
    [ObservableProperty] private MealSuggestionItem? _selectedMealDetail;
    private int _suggestionLoadVersion;
    private TimeSpan? _suggestionMealTime;
    [ObservableProperty] private MealType _suggestionMealType = MealType.Lunch;
    [ObservableProperty] private string _suggestionTargetText = string.Empty;

    /// <summary>True when suggestions are loaded.</summary>
    public bool HasMealSuggestions => MealSuggestions.Count > 0;
    /// <summary>True when loading suggestions failed.</summary>
    public bool HasMealSuggestionError => !string.IsNullOrWhiteSpace(MealSuggestionError);

    /// <summary>True when the search produced no suggestions.</summary>
    public bool HasNoMealSuggestions =>
        !IsLoadingSuggestions &&
        !HasMealSuggestionError &&
        MealSuggestions.Count == 0;

    /// <summary>True when ideas are on their way and there is nothing to show yet.</summary>
    public bool ShowIdeasPending => IsLoadingSuggestions && !HasMealSuggestions && !HasMealSuggestionError;
    /// <summary>True when suggestion results are shown.</summary>
    public bool ShowSuggestionResults => HasMealSuggestions;
    /// <summary>True when the suggestion is for breakfast.</summary>
    public bool IsBreakfastSuggestion => SuggestionMealType == MealType.Breakfast;
    /// <summary>The calorie allowance for the meal being suggested.</summary>
    public string SuggestionMealTypeCaloriesText => GetMealTypeCaloriesText(SuggestionMealType);

    /// <summary>The allowance beside the breakfast choice.</summary>
    public string BreakfastCaloriesHint => GetMealTypeCaloriesText(MealType.Breakfast);
    /// <summary>The allowance beside the lunch choice.</summary>
    public string LunchCaloriesHint => GetMealTypeCaloriesText(MealType.Lunch);
    /// <summary>The allowance beside the dinner choice.</summary>
    public string DinnerCaloriesHint => GetMealTypeCaloriesText(MealType.Dinner);
    /// <summary>The allowance beside the snack choice.</summary>
    public string SnackCaloriesHint => GetMealTypeCaloriesText(MealType.Snack);

    /// <summary>The macros line of the shown meal.</summary>
    public string DetailMacrosText => SelectedMealDetail?.MacrosText ?? string.Empty;
    /// <summary>The calories line of the shown meal.</summary>
    public string DetailCaloriesText => SelectedMealDetail?.CaloriesText ?? string.Empty;
    /// <summary>The directions of the shown meal.</summary>
    public string DetailDirectionsText => SelectedMealDetail?.DirectionsText ?? string.Empty;
    /// <summary>True when the shown meal lists spice blends.</summary>
    public bool DetailHasSpiceBlends => SelectedMealDetail?.HasSpiceBlends ?? false;

    /// <summary>What is left of the day's allowance, floored at zero so an overshoot reads as none left rather than a</summary>
    /// negative remainder.</summary>
    public float RemainingCalories => Math.Max(0, TargetCalories - ConsumedCalories);
    /// <summary>The remainder as a whole number in the daily-remaining wording.</summary>
    public string RemainingCaloriesText =>
        UiTextCatalog.Format("Nutrition_RemainingTodayFormat", (int)Math.Round(RemainingCalories));

    /// <summary>Consumed against target for the day, both rounded to whole calories.</summary>
    public string DailyProgressText =>
        UiTextCatalog.Format("Nutrition_DailyProgressFormat", (int)Math.Round(ConsumedCalories),
            (int)Math.Round(TargetCalories));

    public float MealCaloriesFillPercent
    {
        get
        {
            if (TargetCalories <= 0 || SelectedMealDetail is null)
                return 0;
            return Math.Clamp(SelectedMealDetail.Macros.Calories / TargetCalories, 0f, 1f);
        }
    }

    /// <summary>The day's progress as a 0–1 fraction for the ring; without a target there is nothing to fill.</summary>
    public float ConsumedCaloriesFillPercent =>
        TargetCalories <= 0 ? 0 : Math.Clamp(ConsumedCalories / TargetCalories, 0f, 1f);

    public string MealFillPercentText
    {
        get
        {
            if (TargetCalories <= 0 || SelectedMealDetail is null)
                return string.Empty;
            var pct = SelectedMealDetail.Macros.Calories / TargetCalories * 100f;
            return UiTextCatalog.Format("Nutrition_MealDetail_DailyTargetShareFormat", pct);
        }
    }

    /// <summary>Opens the meal editor, which is where a suggestion is accepted into.</summary>
    private void OpenSuggestMeal()
    {
        OpenMealEntry();
    }

    /// <summary>Loads ideas for a meal of the chosen type.</summary>
    private void SelectSuggestionMealType(MealType mealType)
    {
        SuggestionMealType = mealType;
        IsMealTypePickerVisible = false;
        NotifySuggestionProperties();
        _ = LoadSuggestionsAsync();
    }

    /// <summary>Reloads the ideas, first refreshing a stale breakfast target when the surface being shown depends on it.</summary>
    private void RefreshSuggestions()
    {
        if (_breakfastTargetsNeedRefresh && IsBreakfastSuggestion)
        {
            _ = RefreshBreakfastPreferenceAsync();
            return;
        }

        foreach (var item in MealSuggestions)
            _shownConceptNames.Add(DishKey(item));

        _ = LoadSuggestionsAsync(_shownConceptNames);
    }

    /// <summary>Closes the sheet, invalidating any idea still loading, and reopens the meal editor when the sheet was</summary>
    /// entered from it.</summary>
    private void CloseSuggestionModal()
    {
        var reopenMealEditor = _returnToMealEditorAfterSuggestion;
        _returnToMealEditorAfterSuggestion = false;
        _suggestionLoadVersion++;
        _suggestionMealTime = null;
        IsSuggestionModalVisible = false;
        IsMealDetailVisible = false;
        _shownConceptNames.Clear();
        NotifySuggestionProperties();

        if (reopenMealEditor)
            IsMealEditorVisible = true;
    }

    /// <summary>Shows one suggestion's detail and publishes the fields the detail view binds to.</summary>
    private void OpenMealDetail(MealSuggestionItem? item)
    {
        if (item is null)
            return;

        SelectedMealDetail = item;
        IsMealDetailVisible = true;
        NotifyDetailProperties();
    }

    /// <summary>Hides the detail, keeping the selection so reopening is instant.</summary>
    private void CloseMealDetail()
    {
        IsMealDetailVisible = false;
    }

    /// <summary>Shows the ideas last seen for this meal at once and refreshes them behind the scenes. Asking for other
    /// ideas skips the dishes already shown and keeps the current ones on screen until the answer arrives.</summary>
    private async Task LoadSuggestionsAsync(IReadOnlySet<string>? exclude = null)
    {
        if (_breakfastTargetsNeedRefresh && IsBreakfastSuggestion)
        {
            await RefreshBreakfastPreferenceAsync();
            return;
        }

        var loadVersion = ++_suggestionLoadVersion;
        var mealType = SuggestionMealType;
        var preference = BreakfastPreference;
        bool IsCurrent() => loadVersion == _suggestionLoadVersion && IsSuggestionModalVisible;
        MealSuggestionError = string.Empty;
        SuggestionTargetText = exclude is null
            ? SuggestionTargetLine(mealType)
            : UiTextCatalog.Get("Nutrition_Suggestions_FindingMealIdea");
        if (exclude is null)
            MealSuggestions = [];
        IsLoadingSuggestions = true;
        NotifySuggestionProperties();

        try
        {
            var screen = IdeasScreen(mealType, preference);
            var scope = screen is null ? null : await DayScopeAsync();
            if (!IsCurrent()) return;
            IReadOnlyList<MealSuggestionDto> ideas;
            if (exclude is null && screen is not null && scope is not null)
            {
                var copy = await HydrateIdeasAsync(screen, scope);
                if (!IsCurrent()) return;
                if (copy is not null) ShowIdeas(copy.Ideas);
                var result = await screen.RefreshAsync(scope, token => FetchIdeasAsync(mealType, preference, token));
                if (!IsCurrent()) return;
                if (screen.Current is not { } latest)
                    throw new InvalidOperationException($"Meal ideas ended as {result}.");
                if (ReferenceEquals(latest, copy)) return;
                ideas = latest.Ideas;
            }
            else
            {
                ideas = await _overviewUseCase.GetMealSuggestionsAsync(mealType.ToString(), preference.ToString(), exclude);
                if (!IsCurrent()) return;
            }

            // A dish that was already shown means that every dish was seen and the server started over.
            if (exclude is not null && ideas.Any(idea => exclude.Contains(DishKey(idea))))
                _shownConceptNames.Clear();
            ShowIdeas(ideas);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[NutritionViewModel] Meal suggestions failed ({ex.GetType().Name}).");
            if (loadVersion != _suggestionLoadVersion) return;
            // Ideas already on screen stay; the line above them says that the refresh failed.
            if (HasMealSuggestions)
                SuggestionTargetText = UiTextCatalog.Get("Nutrition_Suggestions_RefreshFailed");
            else
                MealSuggestionError = UiTextCatalog.Get("Nutrition_Suggestions_RefreshFailed");
        }
        finally
        {
            if (loadVersion == _suggestionLoadVersion)
            {
                IsLoadingSuggestions = false;
                NotifySuggestionProperties();
            }
        }
    }

    /// <summary>The line under the sheet's title: the meal and its calorie allowance.</summary>
    private string SuggestionTargetLine(MealType mealType) => UiTextCatalog.Format(
        mealType switch
        {
            MealType.Breakfast => "Nutrition_MealSuggestion_BreakfastValue",
            MealType.Lunch => "Nutrition_MealSuggestion_LunchValue",
            MealType.Dinner => "Nutrition_MealSuggestion_DinnerValue",
            _ => "Nutrition_MealSuggestion_SnackValue"
        },
        GetMealTypeCaloriesText(mealType));

    private async Task<MealIdeasSnapshot> FetchIdeasAsync(MealType mealType, BreakfastPreference preference, CancellationToken token)
    {
        var settings = _planSettings;
        return new(await _overviewUseCase.GetMealSuggestionsAsync(mealType.ToString(), preference.ToString(), null, token),
            settings ?? _planSettings);
    }

    /// <summary>Puts ideas on screen and remembers them, so another refresh offers different dishes.</summary>
    private void ShowIdeas(IReadOnlyList<MealSuggestionDto> ideas)
    {
        var items = ideas.Select(idea => MapSuggestionDtoToItem(NutritionPresentationMapper.FromSuggestion(idea))).ToList();
        AssignDistinctSuggestionIcons(items);
        foreach (var item in items)
            _shownConceptNames.Add(DishKey(item));
        MealSuggestions = new ObservableCollection<MealSuggestionItem>(items);
        SuggestionTargetText = SuggestionTargetLine(SuggestionMealType);
        IsLoadingSuggestions = false;
        NotifySuggestionProperties();
    }

    /// <summary>What the server excludes a dish by: its id, or its name from an older server.</summary>
    private static string DishKey(MealSuggestionItem item) =>
        string.IsNullOrEmpty(item.RecipeId) ? item.ConceptName : item.RecipeId;

    private static string DishKey(MealSuggestionDto item) =>
        string.IsNullOrEmpty(item.RecipeId) ? item.ConceptName : item.RecipeId;

    /// <summary>Gives each idea a different icon, cycling the palette only when there are more ideas than icons.</summary>
    private static void AssignDistinctSuggestionIcons(IReadOnlyList<MealSuggestionItem> suggestions)
    {
        var usedIcons = new HashSet<string>(StringComparer.Ordinal);
        var fallbackIndex = 0;

        foreach (var suggestion in suggestions)
        {
            if (usedIcons.Add(suggestion.IconGlyph))
                continue;

            while (fallbackIndex < SuggestionIconPalette.Length &&
                   usedIcons.Contains(SuggestionIconPalette[fallbackIndex]))
                fallbackIndex++;

            if (fallbackIndex >= SuggestionIconPalette.Length)
                break;

            suggestion.IconGlyph = SuggestionIconPalette[fallbackIndex++];
            usedIcons.Add(suggestion.IconGlyph);
        }
    }

    /// <summary>Adds a suggestion's components to the meal being edited, refusing one that has nothing to add.</summary>
    private void AcceptSuggestion(MealSuggestionItem? suggestion)
    {
        if (suggestion is null || suggestion.Components.Count == 0)
            return;

        ResetMealDraft();
        AcceptedDishName = suggestion.ConceptName;
        _acceptedSuggestionPhase = CurrentPhase;
        MealIngredients = new ObservableCollection<MealIngredientItem>(suggestion.Components
            .Select(component => new MealIngredientItem
            {
                FoodItemId = component.FoodItemId,
                Name = component.Name,
                Grams = component.Grams,
                Amount = component.Grams,
                ServingLabel = UiTextCatalog.Get("Nutrition_Unit_GramsShort"),
                Calories = component.Calories,
                Protein = component.Protein,
                Carbs = component.Carbs,
                Fats = component.Fats,
                MacrosForAmount = NutritionPresentationMapper.FromPer100Grams(
                    component.Calories, component.Protein, component.Carbs, component.Fats, component.Grams)
            })
            .Concat(suggestion.Sides.Select(side => new MealIngredientItem
            {
                FoodItemId = side.FoodItemId,
                Name = PlainName.Side(PlanFoodLookup.DisplayName(side.Name, side.NameRu)),
                Grams = side.Grams,
                Amount = side.Grams,
                ServingLabel = UiTextCatalog.Get("Nutrition_Unit_GramsShort"),
                // A side carries totals for its portion; a diary ingredient stores densities per 100 g.
                Calories = PlannedMealDiaryEdit.PerHundredGrams(side.Calories, side.Grams),
                Protein = PlannedMealDiaryEdit.PerHundredGrams(side.Protein, side.Grams),
                Carbs = PlannedMealDiaryEdit.PerHundredGrams(side.Carbs, side.Grams),
                Fats = PlannedMealDiaryEdit.PerHundredGrams(side.Fats, side.Grams),
                MacrosForAmount = NutritionPresentationMapper.FromPer100Grams(
                    PlannedMealDiaryEdit.PerHundredGrams(side.Calories, side.Grams), PlannedMealDiaryEdit.PerHundredGrams(side.Protein, side.Grams),
                    PlannedMealDiaryEdit.PerHundredGrams(side.Carbs, side.Grams), PlannedMealDiaryEdit.PerHundredGrams(side.Fats, side.Grams), side.Grams)
            })));

        SelectedMealType = SuggestionMealType;
        SelectedMealTime = _suggestionMealTime ?? DateTime.Now.TimeOfDay;
        IsMealChoiceLocked = _suggestionMealTime.HasValue;
        IsMealEditorVisible = true;
        IsFoodFinderExpanded = false;
        SelectedFoodResult = null;
        SearchQuery = string.Empty;
        FoodSearchResults = [];
        ResetFoodSearchPaging();
        AddFoodMessage = string.Empty;
        NotifyMealIngredientProperties();

        CloseSuggestionModal();
    }

    /// <summary>Returns from an idea to the meal-type choice it came from.</summary>
    private void BackToMealTypePicker()
    {
        CloseSuggestionModal();
        OpenMealEntry();
    }

    /// <summary>Accepts a planned meal into the editor, so the user can adjust it before logging.</summary>
    private void UsePlannedMeal(DayMealPlanItem? item)
    {
        if (item?.Suggestion is null || !item.CanLog)
            return;

        SuggestionMealType = item.MealType;
        AcceptSuggestion(item.Suggestion);
    }

    /// <summary>The meal the clock suggests: breakfast until mid-morning, lunch over midday, a snack in the afternoon and</summary>
    /// dinner in the evening, defaulting to breakfast outside those hours.</summary>
    private MealType GuessNextMealType()
    {
        var hour = _clock.GetLocalNow().Hour;
        return hour switch
        {
            >= 5 and < 11 => MealType.Breakfast,
            >= 11 and < 15 => MealType.Lunch,
            >= 15 and < 17 => MealType.Snack,
            >= 17 and < 22 => MealType.Dinner,
            _ => MealType.Breakfast
        };
    }

    /// <summary>The calorie allowance for one meal type, from the plan's distribution.</summary>
    private string GetMealTypeCaloriesText(MealType mealType)
    {
        var share = _mealDistribution;
        var targetFraction = mealType switch
        {
            MealType.Breakfast => share?.Breakfast ?? 0f,
            MealType.Lunch => share?.Lunch ?? 0f,
            MealType.Dinner => share?.Dinner ?? 0f,
            MealType.Snack => share?.Snack ?? 0f,
            _ => 0.25f
        };
        var calories = (int)(TargetCalories * targetFraction);
        return DisplayFormat.Calories(calories);
    }

    /// <summary>True when the app runs in Russian. The planner's Russian fields are used only then.</summary>
    private static bool IsRussianUi() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);

    /// <summary>The Russian text when the app is in Russian and the planner sent it; the English text otherwise.</summary>
    private static string PickText(bool russian, string? ru, string en) =>
        russian && !string.IsNullOrWhiteSpace(ru) ? ru : en;

    /// <summary>A suggested meal as a list item, in the app language, falling back to mixed/carb-base when a newer server
    /// sends a component kind this build does not know.</summary>
    private static MealSuggestionItem MapSuggestionDtoToItem(NutritionMealSuggestion dto)
    {
        var russian = IsRussianUi();
        var components = dto.Components.Select(c => new MealSuggestionComponentItem
        {
            FoodItemId = c.FoodItemId,
            Name = PlanFoodLookup.KitchenName(PickText(russian, c.NameRu, UiTextCatalog.TranslateRuntimeText(c.Name))),
            ComponentType = Enum.TryParse<ComponentType>(c.ComponentType, true, out var ct) ? ct : ComponentType.Mixed,
            Role = Enum.TryParse<ComponentRole>(c.Role, true, out var cr) ? cr : ComponentRole.CarbBase,
            Grams = c.Grams,
            IsLocked = c.IsLocked,
            Calories = c.Calories,
            Protein = c.Protein,
            Carbs = c.Carbs,
            Fats = c.Fats,
            CaloriesForAmount = NutritionPresentationMapper
                .FromPer100Grams(c.Calories, c.Protein, c.Carbs, c.Fats, c.Grams).Calories
        }).ToList();

        var spiceNames = russian && dto.SpiceBlendNamesRu is { Count: > 0 } spiceRu ? spiceRu : dto.SpiceBlendNames;
        return new MealSuggestionItem
        {
            RecipeId = dto.RecipeId,
            ConceptName = PickText(russian, dto.ConceptNameRu, dto.ConceptName),
            ConceptDescription = PickText(russian, dto.ConceptDescriptionRu, dto.ConceptDescription),
            ServerDirectionsText = PickText(russian, dto.DirectionsTextRu, dto.DirectionsText),
            Minutes = dto.Minutes,
            Micronutrients = dto.Micronutrients ?? [],
            Sides = dto.Sides ?? [],
            SpiceBlends = spiceNames.Select((name, i) => new SpiceBlendDetail(name, string.Empty, i == 0))
                .ToList(),
            Components = components,
            Macros = NutritionPresentationMapper.FromTotals(dto.Calories, dto.Protein, dto.Carbs, dto.Fats),
            Score = dto.Score,
            Style = Enum.TryParse<MealStyle>(dto.Style, true, out var s) ? s : MealStyle.Plated,
            IconGlyph = dto.IconGlyph
        };
    }

    /// <summary>Raises the suggestion properties.</summary>
    private void NotifySuggestionProperties()
    {
        OnPropertyChanged(nameof(HasMealSuggestions));
        OnPropertyChanged(nameof(HasMealSuggestionError));
        OnPropertyChanged(nameof(HasNoMealSuggestions));
        OnPropertyChanged(nameof(ShowSuggestionResults));
        OnPropertyChanged(nameof(ShowIdeasPending));
        OnPropertyChanged(nameof(SuggestionMealTypeCaloriesText));
        OnPropertyChanged(nameof(BreakfastCaloriesHint));
        OnPropertyChanged(nameof(LunchCaloriesHint));
        OnPropertyChanged(nameof(DinnerCaloriesHint));
        OnPropertyChanged(nameof(SnackCaloriesHint));
        OnPropertyChanged(nameof(IsBreakfastSuggestion));
        OnPropertyChanged(nameof(IsSavouryBreakfast));
        OnPropertyChanged(nameof(IsSweetBreakfast));
    }

    /// <summary>Raises the meal detail properties.</summary>
    private void NotifyDetailProperties()
    {
        OnPropertyChanged(nameof(DetailMacrosText));
        OnPropertyChanged(nameof(DetailCaloriesText));
        OnPropertyChanged(nameof(DetailDirectionsText));
        OnPropertyChanged(nameof(DetailHasSpiceBlends));
        OnPropertyChanged(nameof(RemainingCalories));
        OnPropertyChanged(nameof(RemainingCaloriesText));
        OnPropertyChanged(nameof(DailyProgressText));
        OnPropertyChanged(nameof(MealCaloriesFillPercent));
        OnPropertyChanged(nameof(ConsumedCaloriesFillPercent));
        OnPropertyChanged(nameof(MealFillPercentText));
    }
}
