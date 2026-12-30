using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Domain.Nutrition.Planning;

// The day after she ate something: what is still open makes up for it. See the first part for the full contract.
public static partial class DayMealPlanner
{
    private const int SwapsCompletedPerRound = 12;

    /// <summary>
    /// Fits the open slots around what the diary holds. The first way that meets every target wins, from the smallest change
    /// to the largest: the plan as chosen, what is on screen, the same dishes in other portions, one or two other dishes.
    /// When none does, the closest day is returned with its honest coverage. The same diary always gives the same day, so
    /// taking an entry out brings the chosen plan back.
    /// </summary>
    /// <param name="catalog">The dishes, foods and sides.</param>
    /// <param name="request">The day; <see cref="DayPlanRequest.ExcludedRecipeIds"/> holds the refused dishes.</param>
    /// <param name="first">The day's first plan.</param>
    /// <param name="picked">Dishes she chose instead of the first ones.</param>
    /// <param name="shown">The open slots as they are on screen, if known.</param>
    /// <param name="logged">What the diary holds.</param>
    public static DayPlanResult Adapt(MealPlanCatalog catalog, DayPlanRequest request, DayPlanResult first,
        IReadOnlyDictionary<MealType, PlanLockedMeal> picked, IReadOnlyDictionary<MealType, PlanLockedMeal> shown,
        IReadOnlyDictionary<MealType, PlanLoggedMeal> logged)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(picked);
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(logged);
        if (picked.Count == 0 && logged.Count == 0)
            return first;

        var every = new Pools(catalog, request with { ExcludedRecipeIds = null });
        // A dish that no longer suits her diet is not kept, and neither is a dish with such a side.
        bool Suits(MealType slot, PlanLockedMeal meal) => every.Available(slot).Any(recipe => recipe.Id == meal.RecipeId) &&
            (meal.FixedSides ?? []).All(kept => every.Sides(slot).Any(side => side.Id == kept.Side.Id));
        var chosen = first.Meals.ToDictionary(meal => meal.MealType, meal =>
            picked.TryGetValue(meal.MealType, out var pick) && Suits(meal.MealType, pick) ? pick : PlanLockedMeal.From(meal));
        var open = SlotOrder.Where(slot => chosen.ContainsKey(slot) && !IsTaken(slot)).ToList();
        var missing = SlotOrder.Where(slot => !chosen.ContainsKey(slot) && !IsTaken(slot)).ToList();
        bool IsTaken(MealType slot) => logged.TryGetValue(slot, out var meal) && meal.TakesSlot;

        var targets = new Targets(request, SlotTargets(request));
        Day AsIs(IReadOnlyDictionary<MealType, PlanLockedMeal> meals) => WithLogged(new Day(open
            .Select(slot => new Dish(catalog, slot, catalog.RecipesById[meals[slot].RecipeId], meals[slot])).ToList()), logged);
        Day Loose(IReadOnlyDictionary<MealType, PlanLockedMeal> meals) => WithLogged(new Day(open
            .Select(slot => LooseDish(catalog, slot, meals[slot])).ToList()), logged);
        DayPlanResult Result(Day day) => PlanLoggedMeal.CountIn(BuildResult(catalog, request, day, targets, missing), logged);
        DayPlanResult Changed(Day day) => Result(PreferDairy(catalog, request, day, targets));
        bool IsGood(Day day) => targets.IsMet(day) && targets.IsWithinCeilings(day);

        var keep = AsIs(chosen);
        if (open.Count == 0)
            return Result(keep);
        // Only food that differs from the plan is a reason to change a day that already misses a target.
        var differs = logged.Any(meal => !meal.Value.TakesSlot || !chosen.TryGetValue(meal.Key, out var plan) ||
            Math.Abs(meal.Value.Nutrients[0] - CaloriesOf(catalog, plan)) > 0.03 * CaloriesOf(catalog, plan));
        if (IsGood(keep) || !differs && targets.IsMet(keep))
            return Result(keep);

        var hasShown = open.All(slot => shown.TryGetValue(slot, out var meal) && Suits(slot, meal));
        if (hasShown && AsIs(shown) is var screen && IsGood(screen))
            return Result(screen);

        var habits = new WeeklyHabits(request);
        var sides = open.Select(slot => (slot, every.Sides(slot))).ToList();
        var free = new Freedom(Thorough, VitaminDSource.Any, MeatSubstitutes: true, SameFamilyTwice: false);
        Day? best = null;
        bool Consider(Day day)
        {
            if (best is null || targets.Rank(day) < targets.Rank(best))
                best = day;
            return IsGood(day);
        }

        // The same dishes: other portions, then one more side, then one side less.
        foreach (var meals in hasShown ? new[] { shown, chosen } : [chosen])
        {
            var spent = new Work();
            var day = Loose(meals);
            Size(day, targets);
            if (Consider(day) || Consider(Complete(catalog, day, targets, sides, free, habits, replacing: true, spent)))
                return Changed(best!);
            foreach (var slot in open)
            foreach (var side in meals[slot].FixedSides ?? [])
            {
                var without = Loose(meals.ToDictionary(meal => meal.Key, meal => meal.Key == slot
                    ? meal.Value with { FixedSides = meal.Value.FixedSides!.Where(other => other != side).ToList() } : meal.Value));
                Size(without, targets);
                if (Consider(without) || Consider(Complete(catalog, without, targets, sides, free, habits, replacing: true, spent)))
                    return Changed(best!);
            }
        }
        if (!differs)
            return targets.IsMet(best!) ? Changed(best!) : Result(keep);

        // Another dish, one slot at a time, starting from the closest day.
        var pools = new Pools(catalog, request);
        var served = DaysUntilServed(catalog, request);
        var resized = best!;
        foreach (var freedom in new[] { free, free, free with { SameFamilyTwice = true } })
        {
            var spent = new Work();
            var from = best!;
            var candidates = open.SelectMany(slot =>
                {
                    var others = from.Dishes.Where(dish => dish.Slot != slot).Select(dish => LooseDish(catalog, dish.Slot, StateOf(from, dish))).ToList();
                    return pools.Available(slot)
                        .Where(recipe => from.Dishes.All(dish => dish.Recipe.Id != recipe.Id) && !served.ContainsKey(recipe.Id) &&
                                         (freedom.SameFamilyTwice || !IsUnaskedSubstitute(catalog, request, recipe)))
                        .Select(recipe => new Dish(catalog, slot, recipe))
                        .Where(dish => freedom.SameFamilyTwice || SharedFamilies(others, [dish]) == 0)
                        .Select(dish =>
                        {
                            var day = WithLogged(new Day([.. others.Select(other => other.Copy()), dish]), logged);
                            Size(day, targets);
                            return (Day: day, Cost: targets.Cost(day), dish.Recipe.Id);
                        });
                })
                .OrderBy(item => item.Cost).ThenBy(item => item.Id, StringComparer.Ordinal).Take(SwapsCompletedPerRound).ToList();
            foreach (var item in candidates)
            {
                if (spent.IsOver)
                    break;
                if (Consider(Complete(catalog, item.Day, targets, sides, freedom, habits, replacing: true, spent)))
                    return Changed(best!);
            }
        }
        // A day that misses anyway keeps the dishes she has seen, unless another dish brings it much closer.
        var closer = targets.IsMet(best!) ? !targets.IsMet(resized) : targets.Cost(best!) < 0.7 * targets.Cost(resized);
        return Changed(closer ? best! : resized);
    }

    private static double CaloriesOf(MealPlanCatalog catalog, PlanLockedMeal meal) =>
        catalog.RecipesById[meal.RecipeId].Ingredients.Sum(ingredient => (double)(catalog.FoodsBySlug[ingredient.Food].Per100g[0] ?? 0f) / 100.0 *
            (meal.FixedGrams?.GetValueOrDefault(ingredient.Food, ingredient.Typical) ?? ingredient.Typical)) +
        (meal.FixedSides ?? []).Sum(side => (double)(catalog.FoodsBySlug[side.Side.Food].Per100g[0] ?? 0f) / 100.0 * side.Grams);

    /// <summary>A dish and its sides that start from the grams given and may still be resized.</summary>
    private static Dish LooseDish(MealPlanCatalog catalog, MealType slot, PlanLockedMeal meal)
    {
        var dish = new Dish(catalog, slot, catalog.RecipesById[meal.RecipeId]);
        for (var i = 0; i < dish.Grams.Length; i++)
            if (meal.FixedGrams?.TryGetValue(dish.Recipe.Ingredients[i].Food, out var grams) == true)
                dish.Grams[i] = Math.Clamp(grams, dish.Recipe.Ingredients[i].Min, dish.Recipe.Ingredients[i].Max);
        dish.Weight = dish.Grams.Sum();
        foreach (var side in meal.FixedSides ?? [])
            dish.LockedSides.Add(new Extra(catalog, slot, side.Side, Math.Clamp(side.Grams, side.Side.Min, side.Side.Max),
                PerGram(catalog.FoodsBySlug[side.Side.Food])));
        return dish;
    }

    private static PlanLockedMeal StateOf(Day day, Dish dish) => new(dish.Recipe.Id,
        dish.Recipe.Ingredients.Select((ingredient, i) => (ingredient.Food, Grams: (float)dish.Grams[i]))
            .GroupBy(item => item.Food).ToDictionary(group => group.Key, group => group.First().Grams, StringComparer.Ordinal),
        day.Sides.Where(side => side.Slot == dish.Slot).Select(side => new PlanLockedSide(side.Side, (float)side.Grams)).ToList());

    /// <summary>Counts the diary in the day that is being built.</summary>
    private static Day WithLogged(Day day, IReadOnlyDictionary<MealType, PlanLoggedMeal> logged)
    {
        foreach (var (slot, meal) in logged)
        {
            day.SlotCalories[Array.IndexOf(SlotOrder, slot)] += meal.Nutrients[0];
            for (var n = 0; n < Nutrients; n++)
                day.Totals[n] += meal.Nutrients[n];
        }
        return day;
    }
}
