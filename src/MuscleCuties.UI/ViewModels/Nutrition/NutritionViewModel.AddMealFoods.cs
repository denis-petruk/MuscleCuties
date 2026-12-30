// What Add meal offers besides saved and recent foods: the planned dish, common foods and the food search.

using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>Add meal is never empty: the menu's next dish first, then foods from the catalog that is on the device.</summary>
public partial class NutritionViewModel
{
    private const int MaximumFoundFoods = 12;
    private const int MinimumSearchLength = 2;
    private const float ServerPortionGrams = 100f;
    private static readonly TimeSpan AddMealSearchDelay = TimeSpan.FromMilliseconds(300);

    private CancellationTokenSource? _addMealSearch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlannedNow))]
    private DayMenuRowItem? _plannedNow;
    [ObservableProperty] private ObservableCollection<QuickMealCardItem> _commonFoodCards = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFoundFoods))] private ObservableCollection<QuickMealCardItem> _foundFoodCards = [];
    [ObservableProperty] private string _addMealQuery = string.Empty;
    [ObservableProperty] private bool _hasNoFoundFoods;

    /// <summary>True when the menu still has a dish to log.</summary>
    public bool HasPlannedNow => PlannedNow is not null;
    /// <summary>True while the sheet shows search results instead of its own offers.</summary>
    public bool IsSearchingAddMeal => AddMealQuery.Trim().Length >= MinimumSearchLength;
    /// <summary>True while the sheet shows the planned dish, recent foods and common foods.</summary>
    public bool IsBrowsingAddMeal => !IsSearchingAddMeal;
    /// <summary>The foods Save meal logs, each with its amount. They stay while she searches for the next one.</summary>
    public ObservableCollection<PickedFoodItem> PickedFoods { get; } = [];
    /// <summary>True once a food is picked, so Save meal appears only when it can act.</summary>
    public bool HasPickedFood => PickedFoods.Count > 0;
    /// <summary>The save action with the total it adds.</summary>
    public string SavePickedText => UiTextCatalog.Format("Nutrition_AddMeal_SaveFormat",
        DisplayFormat.WholeNumber(PickedFoods.Sum(food => food.Calories)));

    /// <summary>True when the search has rows to show.</summary>
    public bool HasFoundFoods => FoundFoodCards.Count > 0;
    private IEnumerable<QuickMealCardItem> AllFoodCards => QuickMealCards.Concat(CommonFoodCards).Concat(FoundFoodCards);

    /// <summary>The planned dish for the time of day, else the next open one.</summary>
    private void RefreshPlannedNow()
    {
        var open = DayMenuRows.Where(row => row.CanLog).ToList();
        var now = GuessNextMealType();
        PlannedNow = open.FirstOrDefault(row => row.MealType == now) ?? open.FirstOrDefault();
    }

    /// <summary>Fills the sheet as it opens, before anything has to load.</summary>
    partial void OnIsMealEntryModalVisibleChanged(bool value)
    {
        if (_createAddFood is not null)
        {
            ShowAddFood(value);
            return;
        }

        if (!value)
        {
            _addMealSearch?.Cancel();
            return;
        }

        PickedFoods.Clear();
        AddMealQuery = string.Empty;
        RefreshPlannedNow();
        PrepareCommonFoods();
        MarkPickedCards();
    }

    /// <summary>Lists the common foods. Cards that are already right stay, because building them is what an opening waits for.</summary>
    private void PrepareCommonFoods()
    {
        var foods = PlanFoodLookup.CommonFoods().Select(item => ToFoodCard(item.Food, item.Grams)).ToList();
        if (!foods.Select(food => food.Name).SequenceEqual(CommonFoodCards.Select(food => food.Name)))
            CommonFoodCards = new ObservableCollection<QuickMealCardItem>(foods);
    }

    /// <summary>A catalog food with a portion of the given weight.</summary>
    private static QuickMealCardItem ToFoodCard(PlanFood food, float grams)
    {
        float Amount(PlanNutrient nutrient) => (food.Per100g[(int)nutrient] ?? 0f) * grams / 100f;
        return ToFoodCard(PlanFoodLookup.KitchenName(food), grams, Amount(PlanNutrient.Calories), Amount(PlanNutrient.Protein),
            Amount(PlanNutrient.Carbs), Amount(PlanNutrient.Fats), food.SeedCode);
    }

    /// <summary>A food card that shows its portion; the diary gets the name and the weight separately.</summary>
    private static QuickMealCardItem ToFoodCard(string name, float grams, float calories, float protein, float carbs, float fats,
        string? seedCode)
    {
        var portion = DisplayFormat.GramsWholeShort(grams);
        return new QuickMealCardItem
        {
            Name = name,
            FoodName = name,
            PortionAmount = grams,
            IsInGrams = true,
            Detail = $"{portion} · {UiTextCatalog.Format("Nutrition_MealCards_DetailFormat", DisplayFormat.WholeNumber(calories), DisplayFormat.WholeNumber(protein))}",
            AccessibilityText = UiTextCatalog.Format("Nutrition_MealCards_A11yFormat", $"{name}, {portion}", DisplayFormat.WholeNumber(calories)),
            Calories = calories,
            Protein = protein,
            Carbs = carbs,
            Fats = fats,
            CatalogFoodSeedCode = seedCode
        };
    }

    partial void OnAddMealQueryChanged(string value)
    {
        OnPropertyChanged(nameof(IsSearchingAddMeal));
        OnPropertyChanged(nameof(IsBrowsingAddMeal));
        _addMealSearch?.Cancel();
        HasNoFoundFoods = false;
        if (!IsSearchingAddMeal)
        {
            FoundFoodCards = [];
            MarkPickedCards();
            return;
        }

        ShowFoundFoods(SearchDevice(value.Trim()));
        var search = new CancellationTokenSource();
        _addMealSearch = search;
        _ = SearchServerAsync(value.Trim(), search);
    }

    private static List<QuickMealCardItem> SearchDevice(string query) => CatalogFoodSearch.Search(query, MaximumFoundFoods)
        .Select(food => ToFoodCard(food, HouseholdMeasure.PortionGrams(food.Slug))).ToList();

    /// <summary>Adds what the server's catalog finds under what the device already shows. Offline the device list stays.</summary>
    private async Task SearchServerAsync(string query, CancellationTokenSource search)
    {
        var accountRevision = _accountRevision;
        bool IsCurrent() => !search.IsCancellationRequested && accountRevision == _accountRevision;
        try
        {
            await Task.Delay(AddMealSearchDelay, search.Token);
            if (_dailyLogUseCase is not null && FoundFoodCards.Count < MaximumFoundFoods)
            {
                var foods = await _dailyLogUseCase.SearchLocalFoodsAsync(query, MaximumFoundFoods, search.Token);
                if (!IsCurrent()) return;
                var known = FoundFoodCards.Select(card => card.CatalogFoodSeedCode).OfType<string>().ToHashSet(StringComparer.Ordinal);
                var more = foods.Where(food => food.SeedCode is null || !known.Contains(food.SeedCode))
                    .Select(food => ToFoodCard(ServerFoodName(food.Name, food.SeedCode), ServerPortionGrams, (float)food.Calories,
                        (float)food.Protein, (float)food.Carbs, (float)food.Fats, food.SeedCode))
                    .ToList();
                if (more.Count > 0) ShowFoundFoods([.. FoundFoodCards, .. more.Take(MaximumFoundFoods - FoundFoodCards.Count)]);
            }
        }
        catch (OperationCanceledException) when (search.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Food search failed ({ex.GetType().Name}).");
        }
        finally
        {
            if (ReferenceEquals(_addMealSearch, search)) _addMealSearch = null;
            search.Dispose();
        }

        if (accountRevision == _accountRevision && AddMealQuery.Trim() == query)
            HasNoFoundFoods = FoundFoodCards.Count == 0;
    }

    private static string ServerFoodName(string name, string? seedCode) => CatalogFoodSearch.Find(seedCode) is { } known
        ? PlanFoodLookup.KitchenName(known) : UiTextCatalog.TranslateRuntimeText(name);

    private void ShowFoundFoods(List<QuickMealCardItem> cards)
    {
        FoundFoodCards = new ObservableCollection<QuickMealCardItem>(cards);
        MarkPickedCards();
    }

    /// <summary>Marks the picked foods on every list and refreshes the save action.</summary>
    private void MarkPickedCards()
    {
        var picked = PickedFoods.Select(food => food.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var card in AllFoodCards) card.IsSelected = picked.Contains(card.Key);
        NotifyPickedFood();
    }

    /// <summary>Refreshes the save action after the choice or an amount changes.</summary>
    private void NotifyPickedFood()
    {
        OnPropertyChanged(nameof(HasPickedFood));
        OnPropertyChanged(nameof(SavePickedText));
        SaveQuickMealCommand?.NotifyCanExecuteChanged();
    }

    /// <summary>Forgets the previous account's foods and search.</summary>
    private void ResetAddMealFoods()
    {
        _addMealSearch?.Cancel();
        PickedFoods.Clear();
        AddMealQuery = string.Empty;
        CommonFoodCards = [];
        FoundFoodCards = [];
        PlannedNow = null;
    }
}
