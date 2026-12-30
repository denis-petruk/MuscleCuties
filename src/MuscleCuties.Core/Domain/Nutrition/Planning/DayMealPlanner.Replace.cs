using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Domain.Nutrition.Planning;

// "Another dish": one open slot next to meals that stay as they are. See the other half for the full contract.
public static partial class DayMealPlanner
{
    // The dishes come in the order of what they still miss, so the later ones only cost time.
    private const int DishesCompletedPerStep = 12;

    /// <summary>
    /// Finds another dish for one slot while every other meal keeps its grams. Each allowed dish is sized once; then they are
    /// completed with sides, the closest first, until a day meets every target. Every step has a fixed amount of work, and
    /// the search then returns the closest day with its honest coverage, so an answer is quick even when no dish fits.
    /// </summary>
    /// <param name="catalog">The dishes, foods and sides.</param>
    /// <param name="request">The day; <see cref="DayPlanRequest.Locked"/> holds the other meals.</param>
    /// <param name="slot">The slot that gets another dish.</param>
    /// <param name="logged">What the diary holds: whole meals that take their slot, and small extras next to a planned dish.</param>
    public static DayPlanResult Replace(MealPlanCatalog catalog, DayPlanRequest request, MealType slot,
        IReadOnlyDictionary<MealType, PlanLoggedMeal>? logged = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(request);
        var eaten = logged ?? new Dictionary<MealType, PlanLoggedMeal>();
        var targets = new Targets(request, SlotTargets(request));
        var pools = new Pools(catalog, request);
        var locked = LockedDishes(catalog, request).Where(dish => dish.Slot != slot && !(eaten.TryGetValue(dish.Slot, out var meal) && meal.TakesSlot)).ToList();
        var available = pools.Available(slot);
        if (available.Count == 0)
            return PlanLoggedMeal.CountIn(BuildResult(catalog, request, new Day(locked), targets, [slot]), eaten);

        var habits = new WeeklyHabits(request);
        List<(MealType Slot, List<PlanSide> Sides)> sides = [(slot, pools.Sides(slot))];
        Day? best = null;

        // Completes the dishes in order and says whether the search may end. Every step has its own bounded work.
        bool Try(IEnumerable<SizedDish> dishes, Freedom freedom)
        {
            var spent = new Work();
            foreach (var item in dishes.Take(DishesCompletedPerStep))
            {
                if (spent.IsOver && best is not null)
                    break;
                var day = Complete(catalog, item.Day, targets, sides, freedom, habits, replacing: true, spent);
                if (best is null || targets.Rank(day) < targets.Rank(best))
                    best = day;
                if (targets.IsMet(day) && targets.IsComfortable(day))
                    return true;
            }
            return best is not null && targets.IsMet(best) && targets.IsWithinCeilings(best);
        }

        List<SizedDish> Sized(IEnumerable<PlanRecipe> recipes) => recipes
            .Select(recipe =>
            {
                var dish = new Dish(catalog, slot, recipe);
                var day = WithLogged(new Day([.. locked.Select(other => other.Copy()), dish]), eaten);
                Size(day, targets);
                return new SizedDish(day, targets.Cost(day), recipe, Repeats: SharedFamilies(locked, [dish]) > 0,
                    Unasked: IsUnaskedSubstitute(catalog, request, recipe));
            })
            .OrderBy(item => (SourceOf(item.Recipe) & ~habits.Source) != 0).ThenBy(item => item.Cost)
            .ThenBy(item => item.Recipe.Id, StringComparer.Ordinal).ToList();

        // The day's own dishes come first, because no nearby day serves them. Each next step opens only when none of the
        // dishes before it fits: dishes no nearby day serves, a main ingredient twice, a tofu dish for someone who eats
        // meat and fish, and at the very end a dish of a nearby day, three days away before two before one.
        var lane = pools.Lane(slot, request.Date);
        var own = Sized(lane);
        var fresh = own.Where(item => !item.Unasked && !item.Repeats).ToList();
        var usual = new Freedom(Usual, habits.Source, MeatSubstitutes: false, SameFamilyTwice: false);
        var free = new Freedom(Thorough, VitaminDSource.Any, MeatSubstitutes: true, SameFamilyTwice: false);
        if (!Try(fresh, usual) && !Try(fresh, free))
        {
            var last = free with { SameFamilyTwice = true };
            var others = available.Except(lane).ToList();
            var served = others.Count > 0 ? DaysUntilServed(catalog, request) : [];
            var unserved = Sized(others.Where(recipe => !served.ContainsKey(recipe.Id)));
            var met = Try(unserved.Where(item => !item.Unasked && !item.Repeats), free) ||
                Try(own.Concat(unserved).Where(item => !item.Unasked), last) ||
                Try(own.Concat(unserved).Where(item => item.Unasked), last) ||
                others.Where(recipe => served.ContainsKey(recipe.Id)).GroupBy(recipe => served[recipe.Id])
                    .OrderByDescending(group => group.Key).Any(group => Try(Sized(group), last));
            // The closest dishes on paper all fell short. Before giving up, every dish gets its own full search.
            if (!met)
            {
                var every = Sized(available);
                _ = new[] { usual, free, last }.Any(freedom => every.Any(item => Try([item], freedom)));
            }
        }
        return PlanLoggedMeal.CountIn(BuildResult(catalog, request, PreferDairy(catalog, request, best!, targets), targets, []), eaten);
    }

    /// <summary>The dishes of the three days before and after, with the distance to the closest day that serves them.</summary>
    private static Dictionary<string, int> DaysUntilServed(MealPlanCatalog catalog, DayPlanRequest request)
    {
        var served = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var distance in new[] { 1, -1, 2, -2, 3, -3 })
        {
            var nearby = Plan(catalog, request with
            {
                Date = request.Date.AddDays(distance), Slots = SlotOrder, Locked = null, ExcludedRecipeIds = null
            });
            foreach (var meal in nearby.Meals)
                served.TryAdd(meal.Recipe.Id, Math.Abs(distance));
        }
        return served;
    }

    private sealed record SizedDish(Day Day, double Cost, PlanRecipe Recipe, bool Repeats, bool Unasked);
}
