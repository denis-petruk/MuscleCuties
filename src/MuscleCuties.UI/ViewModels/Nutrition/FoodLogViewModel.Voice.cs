using CommunityToolkit.Mvvm.ComponentModel;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>What a spoken phrase does on the add-food sheet: every food in it becomes a ticked row with its amount. The
/// phrase never writes to the diary; she adds the rows herself.</summary>
public partial class FoodLogViewModel
{
    /// <summary>What was heard, in quotes above the foods found in it; empty when no spoken food is listed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSpokenFoods))]
    private string _spokenFoodsNote = string.Empty;

    /// <summary>True while the foods of a phrase wait for Add; the sheet then shows nothing else.</summary>
    public bool HasSpokenFoods => SpokenFoodsNote.Length > 0;

    partial void OnSpokenFoodsNoteChanged(string value) => NotifyShelfVisibility();

    /// <summary>Cancel leaves the spoken foods.</summary>
    partial void OnIsQuickSelectionModeChanged(bool value)
    {
        // A closing sheet keeps its look until it is gone.
        if (value || !HasSpokenFoods || !IsEditModalVisible) return;
        SpokenFoodsNote = string.Empty;
        ShowInstantResults();
    }

    /// <summary>Puts words that name no known food into the search, where she can correct them.</summary>
    private void SearchSpokenWords(string words)
    {
        ClearQuickFoodSelection();
        IsQuickSelectionMode = false;
        FoodSearchQuery = words;
        if (!HasFoodSearchResults) SearchMoreFoodsCommand.Execute(null);
    }

    /// <summary>Shows the foods of a heard phrase. One food without an amount is a plain search.</summary>
    public void ShowSpokenFoods(string phrase)
    {
        if (IsWriting || !IsEditModalVisible || !IsFastLoggingVisible) return;
        var foods = SpokenFoodParser.Parse(phrase);
        if (foods.Count == 0 || foods is [{ Amount: null, HasVagueAmount: false }])
        {
            SearchSpokenWords(foods.Count == 0 ? phrase.Trim() : foods[0].Query);
            return;
        }

        var rows = new List<QuickFood>();
        var unmeasured = new List<string>();
        var missing = new List<string>();
        foreach (var food in foods)
        {
            if (FindSpokenFood(food.Query) is not { } match)
            {
                missing.Add(food.Query);
                continue;
            }

            var known = CatalogFoodSearch.Find(match.CatalogFoodSeedCode);
            var grams = food.Amount is { } amount ? HouseholdMeasure.GramsOf(known?.Slug, amount, food.Unit) : null;
            // An amount she did not say, or one nobody can weigh, starts at the usual portion and is named below the rows.
            if (grams is null) unmeasured.Add(match.Name);
            rows.Add(ToRow(InGrams(match, grams ?? HouseholdMeasure.PortionGrams(known?.Slug)), null));
        }

        if (rows.Count == 0)
        {
            SearchSpokenWords(phrase.Trim());
            return;
        }

        ClearQuickFoodSelection();
        // The words that found nothing, or the only food, stay in the field: the other matches are listed right below.
        FoodSearchQuery = missing.Count > 0 ? missing[0] : foods.Count == 1 ? foods[0].Query : string.Empty;
        for (var index = 0; index < rows.Count; index++)
            FoodSearchResults.Insert(index, new QuickFoodItemUiModel(rows[index], OnQuickFoodSelectionChanged) { IsSelected = true });
        IsQuickSelectionMode = true;
        ShowsMoreWays = false;
        SpokenFoodsNote = UiTextCatalog.Format("Nutrition_Voice_YouSaidFormat", phrase.Trim());
        UpdateMultiSelectionSummary();
        OnPropertyChanged(nameof(HasFoodSearchResults));
        OnPropertyChanged(nameof(CanSelectSeveralFoods));

        var notes = new List<string>();
        if (missing.Count > 0) notes.Add(UiTextCatalog.Format("Nutrition_Voice_NotFoundFormat", string.Join(", ", missing)));
        if (unmeasured.Count > 0) notes.Add(UiTextCatalog.Format("Nutrition_Voice_CheckAmountFormat", string.Join(", ", unmeasured)));
        FoodSearchStatus = string.Join(' ', notes);
    }

    /// <summary>Her own food of exactly this name, else the best catalog food, else her closest food.</summary>
    private QuickFoodItemSnapshot? FindSpokenFood(string query)
    {
        var found = Search(query);
        // "Toast" is in no food's name, but it is bread.
        return found.Logged.Concat(found.Catalog).Any() || PlanFoodLookup.ImpliedFood(query) is not { } implied
            ? Best(found)
            : Best(Search(implied));

        DiaryFoodSearchResults Search(string words) =>
            DiaryFoodSearch.Search(words, _loggedFoods, IsRussian, MaximumLoggedResults, MaximumCatalogResults);

        QuickFoodItemSnapshot? Best(DiaryFoodSearchResults results) =>
            results.Logged.FirstOrDefault(food => food.ServingUnit is "g" && CatalogFoodSearch.Fold(food.Name) == CatalogFoodSearch.Fold(query))
            ?? (results.Catalog.Count > 0 ? results.Catalog[0] : null)
            ?? results.Logged.FirstOrDefault(food => food.ServingUnit is "g");
    }

    /// <summary>The same food in another amount.</summary>
    private static QuickFoodItemSnapshot InGrams(QuickFoodItemSnapshot food, double grams)
    {
        var ratio = grams / Math.Max(1, food.ServingSize * Math.Max(1, food.ServingsCount));
        return food with
        {
            ServingSize = Math.Round(grams, 1),
            ServingsCount = 1,
            Calories = Math.Round(food.Calories * ratio, 1),
            Protein = Math.Round(food.Protein * ratio, 1),
            Carbs = Math.Round(food.Carbs * ratio, 1),
            Fat = Math.Round(food.Fat * ratio, 1)
        };
    }
}
