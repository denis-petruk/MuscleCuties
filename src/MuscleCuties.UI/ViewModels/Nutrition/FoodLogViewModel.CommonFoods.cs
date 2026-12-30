using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>What keeps the add-food sheet from ever being empty: common foods from the catalog on the phone.</summary>
public partial class FoodLogViewModel
{
    private FoodShelfSnapshot? _lastShelf;

    /// <summary>True while quick add and the recipe stand under "More".</summary>
    [ObservableProperty] private bool _showsMoreWays;

    /// <summary>Everyday foods with a usual portion, without those already listed as recent.</summary>
    public ObservableCollection<QuickFoodItemUiModel> CommonFoods { get; } = [];
    /// <summary>True when there are common foods to list.</summary>
    public bool HasCommonFoods => CommonFoods.Count > 0;
    /// <summary>The common foods show while nothing is being searched.</summary>
    public bool ShowsCommonFoods => HasCommonFoods && !HasFoodQuery && !HasSpokenFoods;

    /// <summary>Shows or hides quick add and the recipe.</summary>
    [RelayCommand]
    private void ToggleMoreWays() => ShowsMoreWays = !ShowsMoreWays;

    /// <summary>Fills the hidden sheet for a meal, so that opening it only has to show it. The saved copy is enough; the
    /// server is asked only when there is none. A failure is silent: the opening reads again.</summary>
    public async Task PrepareAddFoodAsync(MealType mealType)
    {
        if (IsEditModalVisible) return;
        var version = _shelfVersion;
        ShowCommonFoods();
        try
        {
            var shelf = _lastShelf ?? await ReadShelfAsync();
            if (shelf is null || version != _shelfVersion) return;
            FillShelf(shelf, mealType);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] The add-food sheet was not prepared ({ex.GetType().Name}).");
        }
    }

    private async Task<FoodShelfSnapshot?> ReadShelfAsync()
    {
        var accountId = _shelfSnapshot is null || _accountIdProvider is null ? null : await _accountIdProvider(CancellationToken.None);
        if (_shelfSnapshot is not { } screen || accountId is not { } id)
            return await FetchShelfAsync(CancellationToken.None);
        var scope = new ScreenScope(id);
        if (await screen.HydrateAsync(scope) is { } copy) return copy;
        await screen.RefreshAsync(scope, FetchShelfAsync, _ => { });
        return screen.Current;
    }

    /// <summary>Lists the common foods. Rows that are already right stay.</summary>
    private void ShowCommonFoods()
    {
        var recent = RecentIngredients.Select(row => row.Item.CatalogFoodSeedCode).OfType<string>().ToHashSet(StringComparer.Ordinal);
        ReplaceRows(CommonFoods, PlanFoodLookup.CommonFoods()
            .Where(item => !recent.Contains(item.Food.SeedCode))
            .Select(item => ToRow(ToSnapshot(item.Food, item.Grams), null)).ToList(), keepSelected: true);
        NotifyShelfVisibility();
    }

    private static QuickFoodItemSnapshot ToSnapshot(PlanFood food, float grams)
    {
        double Amount(PlanNutrient nutrient) => Math.Round((food.Per100g[(int)nutrient] ?? 0f) * grams / ReferenceGrams, 1);
        return new QuickFoodItemSnapshot(PlanFoodLookup.KitchenName(food), grams, DiaryFoodSearch.GramUnit, 1,
            Amount(PlanNutrient.Calories), Amount(PlanNutrient.Protein), Amount(PlanNutrient.Carbs), Amount(PlanNutrient.Fats),
            string.Empty, CatalogFoodSeedCode: food.SeedCode);
    }
}
