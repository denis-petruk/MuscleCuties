namespace MuscleCuties.Core.Models.Nutrition.Planning;

/// <summary>Nutrients a planned food carries. The first four are macros; the rest are the twelve tracked micronutrients.</summary>
public enum PlanNutrient
{
    Calories = 0,
    Protein = 1,
    Carbs = 2,
    Fats = 3,
    Fiber = 4,
    VitaminA = 5,
    VitaminC = 6,
    VitaminD = 7,
    VitaminB6 = 8,
    VitaminB12 = 9,
    Folate = 10,
    Calcium = 11,
    Iron = 12,
    Magnesium = 13,
    Zinc = 14,
    Potassium = 15
}

/// <summary>The twelve tracked micronutrients in their display order, with the default goal used when the user has none.</summary>
public static class PlanNutrientGoals
{
    /// <summary>Number of tracked micronutrients.</summary>
    public const int TrackedCount = 12;

    /// <summary>The tracked nutrients, in display order.</summary>
    public static readonly PlanNutrient[] Tracked =
    [
        PlanNutrient.Fiber, PlanNutrient.VitaminA, PlanNutrient.VitaminC, PlanNutrient.VitaminD,
        PlanNutrient.VitaminB6, PlanNutrient.VitaminB12, PlanNutrient.Folate, PlanNutrient.Calcium,
        PlanNutrient.Iron, PlanNutrient.Magnesium, PlanNutrient.Zinc, PlanNutrient.Potassium
    ];

    /// <summary>Default daily goals in <see cref="Tracked"/> order (grams, mcg or mg as the unit of each).</summary>
    public static readonly float[] Defaults = [25f, 700f, 75f, 15f, 1.3f, 2.4f, 400f, 1000f, 18f, 320f, 8f, 2600f];

    /// <summary>The goals in <see cref="Tracked"/> order: the user's own where set and positive, the default otherwise.</summary>
    /// <param name="calculatedFiber">The fibre target settings show while she has not typed her own.</param>
    public static float[] Resolve(ProfileNutritionGoals? saved, float? calculatedFiber = null)
    {
        var values = new float[TrackedCount];
        for (var i = 0; i < TrackedCount; i++)
        {
            var own = saved is null ? null : ValueFor(saved, Tracked[i]);
            var fallback = Tracked[i] == PlanNutrient.Fiber && calculatedFiber is > 0f ? calculatedFiber.Value : Defaults[i];
            values[i] = own is > 0f && float.IsFinite(own.Value) ? own.Value : fallback;
        }
        return values;
    }

    private static float? ValueFor(ProfileNutritionGoals goals, PlanNutrient nutrient) => nutrient switch
    {
        PlanNutrient.Fiber => goals.Fiber,
        PlanNutrient.VitaminA => goals.VitaminA,
        PlanNutrient.VitaminC => goals.VitaminC,
        PlanNutrient.VitaminD => goals.VitaminD,
        PlanNutrient.VitaminB6 => goals.VitaminB6,
        PlanNutrient.VitaminB12 => goals.VitaminB12,
        PlanNutrient.Folate => goals.Folate,
        PlanNutrient.Calcium => goals.Calcium,
        PlanNutrient.Iron => goals.Iron,
        PlanNutrient.Magnesium => goals.Magnesium,
        PlanNutrient.Zinc => goals.Zinc,
        PlanNutrient.Potassium => goals.Potassium,
        _ => null
    };
}
