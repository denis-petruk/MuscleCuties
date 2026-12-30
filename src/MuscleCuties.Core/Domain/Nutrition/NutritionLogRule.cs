using MuscleCuties.Core.Models.Enums.Nutrition;

namespace MuscleCuties.Core.Domain.Nutrition;

/// <summary>Validation rules for nutrition log requests shared by app and server use cases.</summary>
public static class NutritionLogRule
{
    public static readonly DateOnly MinimumSupportedDate = new(1970, 1, 1);
    public static readonly DateOnly MaximumSupportedDate = new(2100, 1, 1);

    /// <summary>True when the date falls inside the range the log accepts.</summary>
    public static bool IsSupportedDate(DateOnly date) =>
        date >= MinimumSupportedDate && date <= MaximumSupportedDate;

    /// <summary>True when every ingredient weight is present and positive.</summary>
    public static bool HasValidIngredients(IReadOnlyList<float>? ingredientGrams) =>
        ingredientGrams is not null &&
        MealIngredientWeightRule.HasIngredients(ingredientGrams.Count) &&
        ingredientGrams.All(MealIngredientWeightRule.IsValidGrams);

    /// <summary>The stored spelling of a meal type written in any letter case, or nothing when it is unknown.</summary>
    public static string? CanonicalMealType(string? mealType) =>
        Enum.GetNames<MealType>().FirstOrDefault(name => string.Equals(name, mealType, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the meal type is known and its ingredients are usable.</summary>
    public static bool IsValidMeal(string? mealType, IReadOnlyList<float>? ingredientGrams) =>
        CanonicalMealType(mealType) is not null && HasValidIngredients(ingredientGrams);
}
