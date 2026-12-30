using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>One sentence for the whole-day sheet: which food has no value for which nutrient. The plan counts it as zero.</summary>
public static class DayPlanDataNote
{
    /// <summary>Names the foods of these dishes and the reported nutrients they lack.</summary>
    public static string Describe(IEnumerable<MealSuggestionDto> dishes, IReadOnlyList<string> unknown)
    {
        ArgumentNullException.ThrowIfNull(dishes);
        ArgumentNullException.ThrowIfNull(unknown);
        var tracked = unknown.Select(name => (Name: name, Nutrient: ToNutrient(name))).Where(item => item.Nutrient is not null).ToList();
        var foods = dishes
            .SelectMany(dish => dish.Components.Where(item => item.Grams > 0f).Select(item => PlanFoodLookup.Find(item.Name))
                .Concat((dish.Sides ?? []).Select(side => PlanFoodLookup.SideFood(side.SideId))))
            .OfType<PlanFood>()
            .DistinctBy(food => food.Slug)
            .Select(food => (Name: PlanFoodLookup.KitchenName(food),
                Missing: Join(tracked.Where(item => food.Per100g[(int)item.Nutrient!.Value] is null).Select(item => item.Name))))
            .Where(food => food.Missing.Length > 0)
            .ToList();
        return foods.Count switch
        {
            0 => UiTextCatalog.Format("Nutrition_DayPlan_NoDataUnnamedFormat", Join(unknown)),
            1 => UiTextCatalog.Format("Nutrition_DayPlan_NoDataFormat", foods[0].Name, foods[0].Missing),
            _ => UiTextCatalog.Format("Nutrition_DayPlan_NoDataManyFormat",
                string.Join("; ", foods.Select(food => $"{food.Name} ({food.Missing})")))
        };
    }

    private static string Join(IEnumerable<string> nutrients) =>
        string.Join(", ", nutrients.Select(UiTextCatalog.TranslateRuntimeText));

    /// <summary>"Vitamin B12" as the catalog's nutrient slot, or null for a name this build does not know.</summary>
    private static PlanNutrient? ToNutrient(string name) =>
        Enum.TryParse<PlanNutrient>(name.Replace(" ", string.Empty, StringComparison.Ordinal), true, out var nutrient) ? nutrient : null;
}
