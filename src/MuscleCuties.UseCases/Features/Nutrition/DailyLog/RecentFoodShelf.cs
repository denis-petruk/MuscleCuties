using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Nutrition;

namespace MuscleCuties.UseCases.Features.Nutrition.DailyLog;

/// <summary>Picks what a food shelf offers from recent diary entries, newest first.</summary>
public static class RecentFoodShelf
{
    /// <summary>Most rows one shelf offers.</summary>
    public const int MaximumItems = 12;

    /// <summary>Foods logged for the meal, or for any meal when none is named, once per name.</summary>
    public static IReadOnlyList<QuickFoodItemSnapshot> Ingredients(IEnumerable<LoggedFoodItemDto> entries, MealType? mealType,
        int maximumItems = MaximumItems) =>
        entries.Where(entry => entry.AcceptedSuggestionName is null && (mealType is null || entry.MealType == mealType))
            .DistinctBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Take(maximumItems)
            .Select(ToQuickItem).ToArray();

    /// <summary>Suggestions accepted for the meal in the same cycle phase, once per suggestion.</summary>
    public static IReadOnlyList<QuickFoodItemSnapshot> AcceptedSuggestions(IEnumerable<LoggedFoodItemDto> entries,
        MealType mealType, CyclePhase phase) =>
        entries.Where(entry => entry.AcceptedSuggestionName is not null && entry.MealType == mealType &&
                               entry.AcceptedSuggestionPhase == phase)
            .DistinctBy(entry => entry.AcceptedSuggestionName, StringComparer.OrdinalIgnoreCase)
            .Take(MaximumItems)
            .Select(ToQuickItem).ToArray();

    /// <summary>A logged entry as a food that can be logged again.</summary>
    private static QuickFoodItemSnapshot ToQuickItem(LoggedFoodItemDto entry) => new(
        entry.Name, entry.ServingSize, entry.ServingUnit, entry.ServingsCount,
        entry.Calories, entry.Protein, entry.Carbs, entry.Fat, entry.Name, entry.Id,
        Ingredients: entry.Ingredients, CatalogFoodSeedCode: entry.CatalogFoodSeedCode);
}
