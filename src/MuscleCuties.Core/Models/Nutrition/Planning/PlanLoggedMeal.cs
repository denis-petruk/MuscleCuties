using MuscleCuties.Core.Models.Enums.Nutrition;

namespace MuscleCuties.Core.Models.Nutrition.Planning;

/// <summary>What the diary really holds for one slot: nutrient totals in <see cref="PlanNutrient"/> order, and which of them
/// the food data does not fully know.</summary>
public sealed record PlanLoggedMeal(float[] Nutrients, bool[] Unknown)
{
    /// <summary>Whether this food is the slot's meal. A small extra leaves the planned dish in the slot and counts next to it.</summary>
    public bool TakesSlot { get; init; } = true;

    /// <summary>The planned dish itself takes its slot, and so does other food with at least half of the slot's planned calories.</summary>
    public static bool IsWholeMeal(bool isPlannedDish, float eatenCalories, float slotCalories) =>
        isPlannedDish || eatenCalories >= 0.5f * slotCalories;

    /// <summary>The plan with the diary counted in: a slot that was eaten loses its planned dish, a small extra adds to it.</summary>
    public static DayPlanResult CountIn(DayPlanResult plan, IReadOnlyDictionary<MealType, PlanLoggedMeal> logged)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(logged);
        if (logged.Count == 0)
            return plan;
        bool IsTaken(MealType slot) => logged.TryGetValue(slot, out var meal) && meal.TakesSlot;
        var meals = plan.Meals.Where(meal => !IsTaken(meal.MealType)).ToList();
        var totals = new float[plan.Totals.Length];
        var unknown = new bool[plan.Totals.Length];
        foreach (var (nutrients, flags) in meals.Select(meal => (meal.Nutrients, meal.Unknown))
                     .Concat(logged.Values.Select(meal => (meal.Nutrients, meal.Unknown))))
            for (var n = 0; n < totals.Length; n++)
            {
                totals[n] += nutrients[n];
                unknown[n] |= flags[n];
            }
        var coverage = plan.Coverage.Select(item =>
        {
            var amount = totals[(int)item.Nutrient];
            return item with
            {
                Amount = amount, Ratio = item.Goal > 0f ? amount / item.Goal : 1f, Unknown = unknown[(int)item.Nutrient]
            };
        }).ToList();
        return plan with
        {
            Meals = meals,
            MissingSlots = plan.MissingSlots.Where(slot => !IsTaken(slot)).ToList(),
            Totals = totals,
            Coverage = coverage,
            MinimumCoverageRatio = coverage.Min(item => item.Ratio)
        };
    }
}
