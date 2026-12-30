using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>One ingredient in the meal being composed, with the macros for its chosen portion.</summary>
public class MealIngredientItem
{
    /// <summary>Catalog identity of the ingredient.</summary>
    public int FoodItemId { get; set; }
    /// <summary>The ingredient's stored name, which is sent back unchanged.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>What a cook calls the ingredient in the app language.</summary>
    public string DisplayName => PlanFoodLookup.KitchenName(Name);
    /// <summary>Weight of the ingredient, which is what the server stores.</summary>
    public float Grams { get; set; }
    /// <summary>Quantity in the displayed serving unit, when the person chose a portion instead of grams.</summary>
    public float Amount { get; set; }
    /// <summary>Unit the amount is expressed in.</summary>
    public string ServingLabel { get; set; } = "g";
    /// <summary>Calories per 100 g, used to price the portion.</summary>
    public float Calories { get; set; }
    /// <summary>Protein per 100 g.</summary>
    public float Protein { get; set; }
    /// <summary>Carbohydrate per 100 g.</summary>
    public float Carbs { get; set; }
    /// <summary>Fat per 100 g.</summary>
    public float Fats { get; set; }
    /// <summary>Provenance of the nutrition values, shown beside the ingredient.</summary>
    public string SourceSummary { get; set; } = string.Empty;
    /// <summary>A scanned package that is not one of her foods yet; it is kept when the meal is saved.</summary>
    public CreateCustomFoodRequest? Package { get; set; }

    /// <summary>The macros for the currently entered amount.</summary>
    public NutritionMacros MacrosForAmount { get; set; }

    /// <summary>The calories for the current amount.</summary>
    public float CaloriesForAmount => MacrosForAmount.Calories;
    /// <summary>The protein for the current amount.</summary>
    public float ProteinForAmount => MacrosForAmount.Protein;
    /// <summary>The carbs for the current amount.</summary>
    public float CarbsForAmount => MacrosForAmount.Carbs;
    /// <summary>The fats for the current amount.</summary>
    public float FatsForAmount => MacrosForAmount.Fats;

    /// <summary>The portion and its calories, "100 g · 143 kcal". The macros stand once, in the meal's total.</summary>
    public string AmountSummary => DisplayFormat.Joined(ServingAmountText, DisplayFormat.Calories(CaloriesForAmount));
    /// <summary>The row as one phrase for the screen reader.</summary>
    public string AccessibilityText => $"{DisplayName}, {AmountSummary}";

    private string ServingAmountText
    {
        get
        {
            var label = string.IsNullOrWhiteSpace(ServingLabel) ? "g" : ServingLabel;
            var amount = Amount > 0f ? Amount : Grams;
            var amountText = $"{amount.ToString("#,0.#", CultureInfo.CurrentCulture)}\u00A0{label}";

            // The unit arrives in the app language, so grams are "g" or "г"; they are not written twice.
            return label.Trim().ToLowerInvariant() is "g" or "г"
                ? amountText
                : $"{amountText} · {DisplayFormat.Grams(Grams)}";
        }
    }
}
