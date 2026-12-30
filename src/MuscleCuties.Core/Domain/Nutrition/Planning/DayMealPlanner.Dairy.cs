using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Domain.Nutrition.Planning;

// Milk for those who drink milk. See the first part for the full contract.
public static partial class DayMealPlanner
{
    /// <summary>
    /// Someone who eats dairy did not ask for soy milk. Each soy drink on the side becomes cow's milk or kefir when the day
    /// then still meets every target and ceiling; otherwise the drink stays.
    /// </summary>
    private static Day PreferDairy(MealPlanCatalog catalog, DayPlanRequest request, Day day, Targets targets)
    {
        if (request.Diet.Contains(DietaryTag.Vegan) || request.Diet.Contains(DietaryTag.LactoseFree))
            return day;
        var pools = new Pools(catalog, request);
        foreach (var (slot, id) in day.Sides.Where(side => !side.Fixed && IsSoyDrink(side.Side)).Select(side => (side.Slot, side.Side.Id)).ToList())
        {
            Day? best = null;
            foreach (var side in pools.Sides(slot).Where(side => IsDairyDrink(catalog, side) && day.Sides.All(own => own.Side.Id != side.Id)))
            {
                var candidate = day.Copy();
                var soy = candidate.Sides.Single(own => own.Slot == slot && own.Side.Id == id);
                candidate.SetSide(soy, 0.0);
                candidate.Sides.Remove(soy);
                candidate.Add(new Extra(catalog, slot, side));
                Size(candidate, targets);
                if (targets.IsMet(candidate) && targets.IsWithinCeilings(candidate) && (best is null || targets.Cost(candidate) < targets.Cost(best)))
                    best = candidate;
            }
            day = best ?? day;
        }
        return day;
    }

    private static bool IsSoyDrink(PlanSide side) => side.Group == "Drink" && side.Food.Contains("soy_milk", StringComparison.Ordinal);

    // Lactose-free milk is for those who asked for it.
    private static bool IsDairyDrink(MealPlanCatalog catalog, PlanSide side) => side.Group == "Drink" &&
        catalog.FoodsBySlug[side.Food].Diet is { Animal: true, Lactose: true };
}
