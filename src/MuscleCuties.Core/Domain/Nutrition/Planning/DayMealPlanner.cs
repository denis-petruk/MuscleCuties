using System.Text;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Domain.Nutrition.Planning;

/// <summary>
/// Plans one day of meals from the recipe catalog: pure, local and deterministic for a user, a date and targets.
/// It tries dish combinations in a seeded rotation, sizes the portions, adds ordinary sides for whatever nutrient is
/// still short, and stops at the first day that meets every target. When no day does, it returns the closest one with
/// its honest coverage.
/// </summary>
public static partial class DayMealPlanner
{
    /// <summary>A micronutrient is covered at 95% of its goal.</summary>
    public const float CoverageFloor = 0.95f;

    /// <summary>No plate weighs more than this. Sides are not on the plate.</summary>
    public const float PlateLimitGrams = 750f;

    /// <summary>Calories stay within 5% of the target.</summary>
    public const float CalorieTolerance = 0.05f;

    /// <summary>Carbs and fats stay within 10% of their targets.</summary>
    public const float MacroTolerance = 0.10f;

    /// <summary>Protein targets are a per-kilogram minimum, so only too little protein is a miss.</summary>
    public const float ProteinFloor = 0.90f;

    /// <summary>Above this share of its target protein only crowds out other food, so such days are avoided.</summary>
    public const float ProteinComfort = 1.30f;

    /// <summary>No day goes above this share of the protein target while another day meets the targets.</summary>
    public const float ProteinCeiling = 1.50f;

    /// <summary>Fiber above this is hard on the stomach, so the plan avoids it where it can.</summary>
    public const float FiberComfortGrams = 60f;

    /// <summary>A snack with its sides stays a snack: at most this share of the day's calories.</summary>
    public const float SnackCalorieShare = 0.30f;

    /// <summary>From here the day may carry one more side, and the snack may have two.</summary>
    private const float LargeDayCalories = 2600f;

    private const int Nutrients = 16;

    /// <summary>The running totals also hold what only has an upper limit, see <see cref="PlanUpperLimits"/>.</summary>
    private const int Tracked = Nutrients + PlanUpperLimits.ExtraCount;
    private const int MaximumLanes = 4;
    private static readonly Effort Usual = new(Combinations: 10, DeepTries: 4, ExtraSides: 0);
    private static readonly Effort Thorough = new(Combinations: 24, DeepTries: 8, ExtraSides: 1);
    private const int SidesTriedPerStep = 5;
    private const float MaximumDrinkGrams = 500f;
    private static readonly MealType[] SlotOrder = [MealType.Breakfast, MealType.Lunch, MealType.Dinner, MealType.Snack];

    /// <summary>Plans the requested slots of one day.</summary>
    public static DayPlanResult Plan(MealPlanCatalog catalog, DayPlanRequest request)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(request);
        var targets = new Targets(request, SlotTargets(request));
        var pools = new Pools(catalog, request);
        var locked = LockedDishes(catalog, request);
        var missing = new List<MealType>();
        var open = new List<(MealType Slot, List<PlanRecipe> Dishes)>();
        foreach (var slot in SlotOrder)
        {
            if (!request.Slots.Contains(slot) || locked.Any(dish => dish.Slot == slot))
                continue;
            var dishes = pools.Lane(slot, request.Date);
            if (dishes.Count == 0)
                missing.Add(slot);
            else
                open.Add((slot, dishes));
        }

        if (open.Count == 0)
        {
            var kept = new Day(locked);
            Size(kept, targets);
            return BuildResult(catalog, request, kept, targets, missing);
        }

        var sides = open.Select(item => (item.Slot, Sides: pools.Sides(item.Slot))).ToList();
        var habits = new WeeklyHabits(request);
        Day? best = null;
        var widened = false;
        var spent = new Work();
        // Every step gives the search more freedom, and the first day that is met and comfortable ends it.
        foreach (var step in new[]
                 {
                     new Freedom(Usual, habits.Source, MeatSubstitutes: false, SameFamilyTwice: false),
                     new Freedom(Thorough, habits.Source | VitaminDSource.OilyFish | VitaminDSource.FortifiedTofu, MeatSubstitutes: false, SameFamilyTwice: false),
                     new Freedom(Thorough, VitaminDSource.Any, MeatSubstitutes: true, SameFamilyTwice: false),
                     new Freedom(Thorough, VitaminDSource.Any, MeatSubstitutes: true, SameFamilyTwice: true)
                 })
        {
            // Replacing one meal leaves little freedom, so it may also use dishes that no nearby day serves.
            if (locked.Count > 0 && best is not null && !widened)
            {
                widened = true;
                open = open.Select(item => (item.Slot, pools.LaneAndUnserved(item.Slot, request.Date, item.Dishes, NearbyDishes(catalog, request)))).ToList();
            }
            var found = Search(catalog, request, targets, locked, open, sides, step, habits, spent);
            if (best is null || targets.Rank(found) < targets.Rank(best))
                best = found;
            if (targets.IsMet(best) && targets.IsWithinCeilings(best))
                break;
        }
        best = PreferDairy(catalog, request, best!, targets);
        if (locked.Count == 0)
            best = MakeDistinct(best!, targets, request.Date);
        return BuildResult(catalog, request, best!, targets, missing);
    }

    /// <summary>What the three days before and after serve, so a replacement never repeats them.</summary>
    private static HashSet<string> NearbyDishes(MealPlanCatalog catalog, DayPlanRequest request)
    {
        var served = new HashSet<string>(StringComparer.Ordinal);
        for (var distance = -3; distance <= 3; distance++)
        {
            if (distance == 0)
                continue;
            var nearby = Plan(catalog, request with
            {
                Date = request.Date.AddDays(distance), Slots = SlotOrder, Locked = null, ExcludedRecipeIds = null
            });
            served.UnionWith(nearby.Meals.Select(meal => meal.Recipe.Id));
        }
        return served;
    }

    /// <summary>The best dishes for one slot when it is the only slot left, sized to the targets given.</summary>
    public static IReadOnlyList<PlannedMeal> RankSlot(MealPlanCatalog catalog, DayPlanRequest request, MealType slot, int count)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(request);
        var slotCalories = new double[SlotOrder.Length];
        slotCalories[Array.IndexOf(SlotOrder, slot)] = request.Calories;
        var targets = new Targets(request, slotCalories);
        return new Pools(catalog, request).Available(slot)
            .Select(recipe =>
            {
                var day = new Day([new Dish(catalog, slot, recipe)]);
                Size(day, targets);
                return (Recipe: recipe, Day: day, Cost: targets.Cost(day));
            })
            .OrderBy(item => IsUnaskedSubstitute(catalog, request, item.Recipe))
            .ThenBy(item => item.Cost)
            .ThenBy(item => item.Recipe.Id, StringComparer.Ordinal)
            .Take(Math.Max(0, count))
            .Select(item => BuildMeal(catalog, item.Day, item.Day.Dishes[0]))
            .ToList();
    }

    /// <summary>
    /// Works through the lane's dinners in rotation order. For each it ranks every combination of dishes by a quick
    /// estimate, sizes the best ones, completes the most promising with sides, and returns the first good day.
    /// </summary>
    private static Day Search(MealPlanCatalog catalog, DayPlanRequest request, Targets targets, List<Dish> locked,
        List<(MealType Slot, List<PlanRecipe> Dishes)> open, List<(MealType Slot, List<PlanSide> Sides)> sides,
        Freedom freedom, WeeklyHabits habits, Work spent)
    {
        var choices = open.Select(item =>
        {
            var plain = item.Dishes.Where(recipe => (SourceOf(recipe) & ~freedom.Sources) == 0 &&
                                                    (freedom.MeatSubstitutes || !IsUnaskedSubstitute(catalog, request, recipe))).ToList();
            return (plain.Count > 0 ? plain : item.Dishes).Select(recipe => new Dish(catalog, item.Slot, recipe)).ToList();
        }).ToList();
        // Dinner is the dish people notice, so it leads the rotation; without a dinner the first open slot leads.
        var lead = Math.Max(0, open.FindIndex(item => item.Slot == MealType.Dinner));
        Day? best = null;
        var bestRank = double.MaxValue;
        var closest = new List<(double Rank, Day Day)>();
        var turn = VisitColour(request.Date);
        // Someone who eats meat and fish did not ask for a tofu dinner, so those wait until the others have been tried.
        foreach (var leader in choices[lead].OrderBy(dish => habits.EatsMeatOrFish && dish.IsMeatSubstitute))
        {
            if (spent.IsOver && closest.Count > 0)
                break;
            var combinations = Combinations(choices, lead, leader)
                .Select(item => (item.Dishes, Cost: targets.Estimate(locked, item.Dishes) + 0.004 * item.Position +
                                                    (habits.EatsMeatOrFish ? 0.2 * item.Dishes.Count(dish => dish.IsMeatSubstitute) : 0.0) +
                                                    (locked.Count == 0 && CombinationColour(item.Dishes) != turn ? 0.03 : 0.0) +
                                                    (freedom.SameFamilyTwice ? 0.05 * SharedFamilies(locked, item.Dishes) : 0.0)))
                .Where(item => freedom.SameFamilyTwice || SharedFamilies(locked, item.Dishes) == 0)
                .OrderBy(item => item.Cost)
                .Take(freedom.Effort.Combinations)
                .Select(item =>
                {
                    var day = new Day(locked.Concat(item.Dishes).Select(dish => dish.Copy()).ToList());
                    Size(day, targets);
                    spent.Add(1);
                    return (Day: day, Cost: targets.Cost(day), InTurn: CombinationColour(item.Dishes) == turn);
                })
                .OrderByDescending(item => item.InTurn)
                .ThenBy(item => item.Cost)
                .Take(freedom.Effort.DeepTries)
                .ToList();
            foreach (var (day, _, _) in combinations)
            {
                var completed = Complete(catalog, day, targets, sides, freedom, habits, locked.Count > 0, spent);
                if (targets.IsMet(completed) && targets.IsComfortable(completed))
                    return completed;
                var rank = targets.Rank(completed);
                closest.Add((rank, completed));
                if (rank < bestRank)
                {
                    best = completed;
                    bestRank = rank;
                }
            }
        }

        if (best is null)
        {
            // Every combination repeats a main ingredient; the next step allows that.
            var first = new Day(locked.Concat(choices.Select(dishes => dishes[0])).Select(dish => dish.Copy()).ToList());
            Size(first, targets);
            return first;
        }
        // No day meets everything: keep the dinner rotation among days that are about as close as the closest one.
        return targets.IsMet(best) ? best : closest.First(item => item.Rank <= bestRank * 1.25 + 0.5).Day;
    }

    /// <summary>Every choice of one dish per slot with this leader. Position counts how far down their rotation the others are.</summary>
    private static IEnumerable<(List<Dish> Dishes, int Position)> Combinations(List<List<Dish>> choices, int lead, Dish leader)
    {
        IEnumerable<(List<Dish> Dishes, int Position)> partial = [([], 0)];
        for (var i = 0; i < choices.Count; i++)
        {
            var slot = i;
            partial = slot == lead
                ? partial.Select(item => (item.Dishes.Append(leader).ToList(), item.Position))
                : partial.SelectMany(item => choices[slot].Select((dish, at) => (item.Dishes.Append(dish).ToList(), item.Position + at)));
        }
        return partial;
    }

    /// <summary>How many main ingredient families (lentils, tofu, chicken) appear in more than one dish.</summary>
    private static int SharedFamilies(List<Dish> locked, List<Dish> dishes)
    {
        var shared = 0;
        for (var i = 0; i < dishes.Count; i++)
        {
            foreach (var family in dishes[i].Families)
            {
                for (var j = 0; j < i; j++)
                    if (dishes[j].Families.Contains(family))
                        shared++;
                foreach (var dish in locked)
                    if (dish.Families.Contains(family))
                        shared++;
            }
        }
        return shared;
    }

    private static bool PrefersMeatOrFish(DayPlanRequest request) =>
        !request.Diet.Contains(DietaryTag.Vegan) && !request.Diet.Contains(DietaryTag.Vegetarian);

    /// <summary>A tofu, tempeh, seitan or lupin dish for someone who eats meat and fish: she did not ask for it.</summary>
    private static bool IsUnaskedSubstitute(MealPlanCatalog catalog, DayPlanRequest request, PlanRecipe recipe) =>
        PrefersMeatOrFish(request) && !recipe.Ingredients.Any(ingredient => catalog.FoodsBySlug[ingredient.Food].Diet.MeatOrFish) &&
        FoodFamilies.Main(recipe).Overlaps(FoodFamilies.MeatSubstitutes);

    private static VitaminDSource SourceOf(PlanRecipe recipe) =>
        recipe.Ingredients.Aggregate(VitaminDSource.None, (sources, ingredient) => sources | FoodFamilies.VitaminDSourceOf(ingredient.Food));

    /// <summary>Adds one side at a time, each time the one that helps the day most, until the day is met or full.</summary>
    private static Day Complete(MealPlanCatalog catalog, Day day, Targets targets, List<(MealType Slot, List<PlanSide> Sides)> options,
        Freedom freedom, WeeklyHabits habits, bool replacing, Work spent)
    {
        var limit = (targets.Calories >= LargeDayCalories ? 4 : 3) + freedom.Effort.ExtraSides;
        if (replacing)
            limit = Math.Max(limit, day.Sides.Count + 2);
        while (!targets.IsMet(day) && day.Sides.Count < limit)
        {
            var ranked = new List<(double Cost, MealType Slot, PlanSide Side)>();
            foreach (var (slot, sides) in options)
            foreach (var side in sides)
            {
                if (!Fits(catalog, day, slot, side, targets.Calories, freedom, habits, replacing))
                    continue;
                var extra = new Extra(catalog, slot, side);
                ranked.Add((targets.NutrientCostWith(day, extra, replacing ? 1.0 : 0.1), slot, side));
            }

            Day? next = null;
            var nextCost = targets.Cost(day) - 0.05;
            foreach (var (_, slot, side) in ranked.OrderBy(item => item.Cost).ThenBy(item => item.Side.Id, StringComparer.Ordinal)
                         .ThenBy(item => item.Slot).Take(replacing ? 2 * SidesTriedPerStep : SidesTriedPerStep))
            {
                var candidate = day.Copy();
                candidate.Add(new Extra(catalog, slot, side));
                Size(candidate, targets);
                spent.Add(1);
                var cost = targets.Cost(candidate);
                if (cost < nextCost)
                {
                    next = candidate;
                    nextCost = cost;
                }
            }
            if (next is null)
                break;
            day = next;
        }
        return day;
    }

    /// <summary>Whether a side makes sense next to what is already on the day.</summary>
    private static bool Fits(MealPlanCatalog catalog, Day day, MealType slot, PlanSide side, double calories, Freedom freedom,
        WeeklyHabits habits, bool replacing)
    {
        var drink = side.Group == "Drink";
        var inSlot = day.Sides.Where(extra => extra.Slot == slot).ToList();
        var allowed = replacing || slot == MealType.Breakfast && (drink || inSlot.Any(extra => extra.Side.Group == "Drink")) ||
                      slot == MealType.Snack && calories >= LargeDayCalories ? 2 : 1;
        if (inSlot.Count >= allowed || inSlot.Any(extra => extra.Side.Group == side.Group || extra.Side.Food == side.Food) ||
            day.Sides.Any(extra => extra.Side.Id == side.Id))
            return false;
        if (drink && day.Sides.Where(extra => extra.Side.Group == "Drink").Sum(extra => extra.Side.Max) + side.Max > MaximumDrinkGrams + 100f)
            return false;
        if (FoodFamilies.IsShake(side.Food) && (!habits.IsShakeDay || day.Sides.Any(extra => FoodFamilies.IsShake(extra.Side.Food))))
            return false;
        var source = FoodFamilies.VitaminDSourceOf(side.Food);
        if ((source & ~freedom.Sources) != 0 ||
            source == VitaminDSource.UvMushrooms && day.Dishes.Any(dish => (SourceOf(dish.Recipe) & source) != 0))
            return false;
        var family = FoodFamilies.Of(side.Food);
        if (family is not null && !freedom.SameFamilyTwice &&
            (day.Dishes.Any(dish => dish.Families.Contains(family)) || day.Sides.Any(extra => FoodFamilies.Of(extra.Side.Food) == family)))
            return false;
        return day.Dishes.All(dish => dish.Slot != slot || GoesWith(catalog, dish, side));
    }

    /// <summary>Sweet with sweet, savoury with savoury, and no milk, second meat or fried mushrooms next to fish.</summary>
    private static bool GoesWith(MealPlanCatalog catalog, Dish dish, PlanSide side)
    {
        if (side.Pairs == "Sweet" && !dish.Recipe.IsSweet || side.Pairs == "Savoury" && dish.Recipe.IsSweet ||
            dish.Recipe.Ingredients.Any(ingredient => ingredient.Food == side.Food))
            return false;
        var diet = catalog.FoodsBySlug[side.Food].Diet;
        if (diet.MeatOrFish)
            return !dish.HasMeatOrFish;
        return !dish.HasFish || side.Group is not ("Drink" or "Dairy") && !FoodFamilies.IsUvMushroom(side.Food);
    }

    /// <summary>How many combinations a search sizes per dinner, how many it completes with sides, and how many extra sides it may use.</summary>
    private sealed record Effort(int Combinations, int DeepTries, int ExtraSides);

    /// <summary>What one search step may do.</summary>
    private sealed record Freedom(Effort Effort, VitaminDSource Sources, bool MeatSubstitutes, bool SameFamilyTwice);

    /// <summary>Counts sized days, so a day that cannot be met ends after a fixed amount of work and stays deterministic.</summary>
    private sealed class Work
    {
        private const int Limit = 1600;
        private int _sized;

        public bool IsOver => _sized >= Limit;
        public void Add(int days) => _sized += days;
    }

    /// <summary>
    /// Weekly habits without stored history. Two fixed days of every seven allow a protein shake. Each day of a fortnight
    /// has its own strong source of vitamin D, so that mushrooms, fish and fortified tofu take turns; another source is
    /// used only when the day cannot be met with its own.
    /// </summary>
    private sealed class WeeklyHabits
    {
        public WeeklyHabits(DayPlanRequest request)
        {
            int DayOf(string cycle, ulong length) =>
                (int)((SeededOrder.Fnv1a64($"{request.UserSeed}|{cycle}") % length + (ulong)request.Date.DayNumber) % length);
            EatsMeatOrFish = PrefersMeatOrFish(request);
            IsShakeDay = DayOf("week", 7UL) is 0 or 3;
            Source = DayOf("fortnight", 14UL) switch
            {
                1 or 4 or 6 or 9 or 12 => VitaminDSource.UvMushrooms,
                2 or 10 when EatsMeatOrFish => VitaminDSource.None,
                _ => EatsMeatOrFish ? VitaminDSource.OilyFish : VitaminDSource.FortifiedTofu
            };
        }

        public bool EatsMeatOrFish { get; }
        public bool IsShakeDay { get; }
        public VitaminDSource Source { get; }
    }

    private const ulong Colours = 4;

    private static ulong VisitColour(DateOnly date) => (ulong)(date.DayNumber / MaximumLanes) % Colours;

    /// <summary>The same four dishes are preferred on one visit out of four, so they rarely meet again soon.</summary>
    private static ulong CombinationColour(List<Dish> dishes)
    {
        var sum = 0UL;
        foreach (var dish in dishes)
            sum += dish.Code >> 8;
        return sum % Colours;
    }

    /// <summary>
    /// A lane comes back every four days, so an identical day could too. Each of four visits in a row accepts only days
    /// of its own colour, and a day's colour depends on every gram in it: the same day cannot return within sixteen days.
    /// </summary>
    private static Day MakeDistinct(Day day, Targets targets, DateOnly date)
    {
        var wanted = VisitColour(date);
        if (day.Colour(Colours) == wanted)
            return day;
        var met = targets.IsMet(day);
        var ceilings = targets.IsWithinCeilings(day);
        Day? best = null;
        var bestCost = double.MaxValue;
        for (var i = 0; i < day.Dishes.Count; i++)
        for (var k = 0; k < day.Dishes[i].Grams.Length; k++)
            foreach (var steps in new[] { 1, -1, 2, -2, 3, -3 })
            {
                var candidate = day.Copy();
                var dish = candidate.Dishes[i];
                candidate.SetIngredient(dish, k, dish.Grams[k] + steps * dish.Recipe.Ingredients[k].Step);
                if (!dish.IsAcceptable() || candidate.Colour(Colours) != wanted || met && !targets.IsMet(candidate) ||
                    ceilings && !targets.IsWithinCeilings(candidate))
                    continue;
                var cost = targets.Cost(candidate);
                if (cost < bestCost)
                {
                    best = candidate;
                    bestCost = cost;
                }
            }
        return best ?? WithTwoChanges(day, targets, wanted, met, ceilings) ?? day;
    }

    private static Day? WithTwoChanges(Day day, Targets targets, ulong wanted, bool met, bool ceilings)
    {
        var changes = day.Dishes.SelectMany((dish, i) => Enumerable.Range(0, dish.Grams.Length).SelectMany(k => new[] { (i, k, By: 1), (i, k, By: -1) })).ToList();
        for (var a = 0; a < changes.Count; a++)
        for (var b = a + 1; b < changes.Count; b++)
        {
            var candidate = day.Copy();
            foreach (var (i, k, by) in new[] { changes[a], changes[b] })
            {
                var dish = candidate.Dishes[i];
                candidate.SetIngredient(dish, k, dish.Grams[k] + by * dish.Recipe.Ingredients[k].Step);
            }
            if (candidate.Dishes.All(dish => dish.IsAcceptable()) && candidate.Colour(Colours) == wanted &&
                (!met || targets.IsMet(candidate)) && (!ceilings || targets.IsWithinCeilings(candidate)))
                return candidate;
        }
        return null;
    }

    /// <summary>
    /// Sizes the open dishes and sides by exact coordinate descent on a convex cost over the real gram steps. Whole
    /// portions move together first, then single ingredients inside the dish's proportions.
    /// </summary>
    private static void Size(Day day, Targets targets)
    {
        var cost = targets.Cost(day);
        for (var pass = 0; pass < 20; pass++)
        {
            var before = cost;
            foreach (var dish in day.Dishes)
            {
                if (dish.Fixed)
                    continue;
                foreach (var factor in PortionMoves)
                    cost = TryPortion(day, dish, factor, targets, cost);
                for (var i = 0; i < dish.Grams.Length; i++)
                    foreach (var steps in StepMoves)
                        cost = TryIngredient(day, dish, i, steps * dish.Recipe.Ingredients[i].Step, targets, cost);
            }
            foreach (var extra in day.Sides)
            {
                if (extra.Fixed)
                    continue;
                foreach (var steps in StepMoves)
                {
                    var grams = extra.Grams + steps * extra.Side.Step;
                    if (grams < extra.Side.Min - 0.01 || grams > extra.Side.Max + 0.01)
                        continue;
                    var previous = extra.Grams;
                    day.SetSide(extra, grams);
                    var changed = targets.Cost(day);
                    if (changed < cost - 1e-9)
                        cost = changed;
                    else
                        day.SetSide(extra, previous);
                }
            }
            if (before - cost < 0.001)
                break;
        }
    }

    private static readonly double[] PortionMoves = [1.25, 0.8, 1.1, 0.9, 1.04, 0.96];
    private static readonly int[] StepMoves = [4, -4, 2, -2, 1, -1];

    private static double TryPortion(Day day, Dish dish, double factor, Targets targets, double cost)
    {
        var previous = (double[])dish.Grams.Clone();
        for (var i = 0; i < previous.Length; i++)
            day.SetIngredient(dish, i, dish.Snap(i, previous[i] * factor));
        if (dish.IsAcceptable())
        {
            var changed = targets.Cost(day);
            if (changed < cost - 1e-9)
                return changed;
        }
        for (var i = 0; i < previous.Length; i++)
            day.SetIngredient(dish, i, previous[i]);
        return cost;
    }

    private static double TryIngredient(Day day, Dish dish, int index, double change, Targets targets, double cost)
    {
        var previous = dish.Grams[index];
        var ingredient = dish.Recipe.Ingredients[index];
        if (previous + change < ingredient.Min - 0.01 || previous + change > ingredient.Max + 0.01)
            return cost;
        day.SetIngredient(dish, index, previous + change);
        if (dish.IsAcceptable())
        {
            var changed = targets.Cost(day);
            if (changed < cost - 1e-9)
                return changed;
        }
        day.SetIngredient(dish, index, previous);
        return cost;
    }

    private static List<Dish> LockedDishes(MealPlanCatalog catalog, DayPlanRequest request)
    {
        var locked = new List<Dish>();
        if (request.Locked is null)
            return locked;
        foreach (var slot in SlotOrder)
        {
            if (!request.Locked.TryGetValue(slot, out var meal))
                continue;
            if (!catalog.RecipesById.TryGetValue(meal.RecipeId, out var recipe))
                throw new ArgumentException($"Locked recipe '{meal.RecipeId}' is not in the catalog.", nameof(request));
            locked.Add(new Dish(catalog, slot, recipe, meal));
        }
        return locked;
    }

    private static double[] SlotTargets(DayPlanRequest request)
    {
        var shares = MealDistributionRule.GetShares(request.Style);
        return
        [
            request.Calories * shares.Breakfast, request.Calories * shares.Lunch,
            request.Calories * shares.Dinner, request.Calories * shares.Snack
        ];
    }

    private static DayPlanResult BuildResult(MealPlanCatalog catalog, DayPlanRequest request, Day day, Targets targets,
        IReadOnlyList<MealType> missing)
    {
        var totals = new float[Nutrients];
        var unknown = new bool[Nutrients];
        var meals = new List<PlannedMeal>(day.Dishes.Count);
        foreach (var dish in day.Dishes.OrderBy(dish => Array.IndexOf(SlotOrder, dish.Slot)))
        {
            var meal = BuildMeal(catalog, day, dish);
            meals.Add(meal);
            for (var n = 0; n < Nutrients; n++)
            {
                totals[n] += meal.Nutrients[n];
                unknown[n] |= meal.Unknown[n];
            }
        }

        var coverage = new List<NutrientCoverage>(PlanNutrientGoals.TrackedCount);
        for (var i = 0; i < PlanNutrientGoals.TrackedCount; i++)
        {
            var nutrient = PlanNutrientGoals.Tracked[i];
            var goal = targets.Goals[i];
            var amount = totals[(int)nutrient];
            coverage.Add(new NutrientCoverage(nutrient, amount, goal, goal > 0f ? amount / goal : 1f, unknown[(int)nutrient]));
        }
        return new DayPlanResult(request.Date, meals, missing, totals, coverage, coverage.Min(item => item.Ratio),
            (float)targets.Cost(day))
        {
            OverLimits = PlanUpperLimits.All.Where(limit => day.Totals[limit.Index] > limit.Amount)
                .Select(limit => new PlanLimitExcess(limit.Nutrient, (float)day.Totals[limit.Index], limit.Amount, limit.IsSoft)).ToList()
        };
    }

    private static PlannedMeal BuildMeal(MealPlanCatalog catalog, Day day, Dish dish)
    {
        var nutrients = new float[Nutrients];
        var unknown = new bool[Nutrients];
        PlannedIngredient Portion(string slug, string role, double grams)
        {
            var food = catalog.FoodsBySlug[slug];
            var amount = MathF.Round((float)grams * 10f) / 10f;
            var values = new float[Nutrients];
            var flags = new bool[Nutrients];
            for (var n = 0; n < Nutrients; n++)
            {
                values[n] = (food.Per100g[n] ?? 0f) * amount / 100f;
                flags[n] = food.Per100g[n] is null;
                nutrients[n] += values[n];
                unknown[n] |= flags[n] && amount > 0f;
            }
            return new PlannedIngredient(slug, role, amount, values, flags);
        }

        var ingredients = dish.Recipe.Ingredients.Select((ingredient, i) => Portion(ingredient.Food, ingredient.Role, dish.Grams[i])).ToList();
        var sides = day.Sides.Where(extra => extra.Slot == dish.Slot)
            .Select(extra => new PlannedSide(extra.Side, Portion(extra.Side.Food, "Side", extra.Grams)))
            .ToList();
        return new PlannedMeal(dish.Slot, dish.Recipe, ingredients, nutrients, unknown) { Sides = sides };
    }

    /// <summary>The day being built, with its running totals so that one change costs a few additions.</summary>
    private sealed class Day
    {
        public List<Dish> Dishes { get; }
        public List<Extra> Sides { get; } = [];
        public double[] Totals { get; } = new double[Tracked];

        /// <summary>Calories per slot in <see cref="SlotOrder"/> order, sides included.</summary>
        public double[] SlotCalories { get; } = new double[SlotOrder.Length];

        /// <summary>How far the open dishes are from their usual portions, summed over ingredients.</summary>
        public double Unusual { get; private set; }

        public Day(List<Dish> dishes)
        {
            Dishes = dishes;
            foreach (var dish in dishes)
            {
                for (var i = 0; i < dish.Grams.Length; i++)
                {
                    AddTotals(dish.At, dish.PerGram[i], dish.Grams[i]);
                    Unusual += dish.Unusual(i, dish.Grams[i]);
                }
                foreach (var side in dish.LockedSides)
                    Add(side.Copy());
            }
        }

        private Day(Day other)
        {
            Dishes = other.Dishes.Select(dish => dish.Copy()).ToList();
            Sides = other.Sides.Select(side => side.Copy()).ToList();
            Array.Copy(other.Totals, Totals, Tracked);
            Unusual = other.Unusual;
            Array.Copy(other.SlotCalories, SlotCalories, SlotCalories.Length);
        }

        /// <summary>One of <paramref name="colours"/> classes, decided by every food and gram of the day.</summary>
        public ulong Colour(ulong colours)
        {
            var sum = 0UL;
            foreach (var dish in Dishes)
                for (var i = 0; i < dish.Grams.Length; i++)
                    sum += Mixed(dish.Codes[i], dish.Grams[i]);
            foreach (var side in Sides)
                sum += Mixed(side.Code, side.Grams);
            return sum % colours;

            static ulong Mixed(ulong code, double grams)
            {
                var state = code + (ulong)Math.Round(grams * 10.0);
                return SeededOrder.Next(ref state) >> 8;
            }
        }

        public Day Copy() => new(this);

        public void Add(Extra extra)
        {
            Sides.Add(extra);
            AddTotals(extra.At, extra.PerGram, extra.Grams);
        }

        public void SetIngredient(Dish dish, int index, double grams)
        {
            AddTotals(dish.At, dish.PerGram[index], grams - dish.Grams[index]);
            dish.Weight += grams - dish.Grams[index];
            Unusual += dish.Unusual(index, grams) - dish.Unusual(index, dish.Grams[index]);
            dish.Grams[index] = grams;
        }

        public void SetSide(Extra extra, double grams)
        {
            AddTotals(extra.At, extra.PerGram, grams - extra.Grams);
            extra.Grams = grams;
        }

        private void AddTotals(int slot, double[] perGram, double grams)
        {
            SlotCalories[slot] += perGram[0] * grams;
            for (var n = 0; n < Tracked; n++)
                Totals[n] += perGram[n] * grams;
        }
    }

    private sealed class Dish
    {
        public MealType Slot { get; }
        public int At { get; }
        public PlanRecipe Recipe { get; }
        public bool Fixed { get; }
        public double[] Grams { get; }
        public double[] Typical { get; }
        public double[][] PerGram { get; }
        public double Weight { get; set; }
        public List<Extra> LockedSides { get; } = [];

        /// <summary>The main ingredients that may appear only once a day.</summary>
        public IReadOnlySet<string> Families { get; }
        public bool HasMeatOrFish { get; }
        public bool HasFish { get; }
        public bool IsMeatSubstitute { get; }
        public ulong Code { get; }
        public ulong[] Codes { get; }

        /// <summary>Nutrients at the smallest, usual and largest portion.</summary>
        public double[][] Range { get; }

        public Dish(MealPlanCatalog catalog, MealType slot, PlanRecipe recipe, PlanLockedMeal? locked = null)
        {
            Slot = slot;
            At = Array.IndexOf(SlotOrder, slot);
            Recipe = recipe;
            Fixed = locked?.FixedGrams is not null;
            PerGram = recipe.Ingredients.Select(ingredient => DayMealPlanner.PerGram(catalog.FoodsBySlug[ingredient.Food])).ToArray();
            Grams = recipe.Ingredients.Select(ingredient =>
                locked?.FixedGrams is { } grams && grams.TryGetValue(ingredient.Food, out var value) ? value : (double)ingredient.Typical).ToArray();
            Weight = Grams.Sum();
            if (!Fixed && Weight > PlateLimitGrams)
                for (var i = 0; i < Grams.Length; i++)
                    Grams[i] = Math.Max(recipe.Ingredients[i].Min, Snap(i, Grams[i] * 0.95 * PlateLimitGrams / Weight));
            Weight = Grams.Sum();
            Typical = recipe.Ingredients.Select(ingredient => (double)ingredient.Typical).ToArray();
            Families = FoodFamilies.Main(recipe);
            HasMeatOrFish = recipe.Ingredients.Any(ingredient => catalog.FoodsBySlug[ingredient.Food].Diet.MeatOrFish);
            HasFish = recipe.Ingredients.Any(ingredient => FoodFamilies.IsFish(ingredient.Food));
            IsMeatSubstitute = !HasMeatOrFish && Families.Overlaps(FoodFamilies.MeatSubstitutes);
            Code = SeededOrder.Fnv1a64(recipe.Id);
            Codes = recipe.Ingredients.Select(ingredient => SeededOrder.Fnv1a64($"{slot}|{recipe.Id}|{ingredient.Food}")).ToArray();
            Range = Fixed
                ? [Sum(i => Grams[i]), Sum(i => Grams[i]), Sum(i => Grams[i])]
                : [Sum(i => recipe.Ingredients[i].Min), Sum(i => recipe.Ingredients[i].Typical), Sum(i => recipe.Ingredients[i].Max)];
            foreach (var side in locked?.FixedSides ?? [])
                LockedSides.Add(new Extra(catalog, slot, side.Side, side.Grams));
        }

        private Dish(Dish other)
        {
            Slot = other.Slot;
            At = other.At;
            Recipe = other.Recipe;
            Fixed = other.Fixed;
            PerGram = other.PerGram;
            Weight = other.Weight;
            Grams = (double[])other.Grams.Clone();
            LockedSides = other.LockedSides;
            Typical = other.Typical;
            Families = other.Families;
            HasMeatOrFish = other.HasMeatOrFish;
            HasFish = other.HasFish;
            IsMeatSubstitute = other.IsMeatSubstitute;
            Code = other.Code;
            Codes = other.Codes;
            Range = other.Range;
        }

        public Dish Copy() => new(this);

        public double Unusual(int index, double grams) =>
            Fixed ? 0.0 : (grams / Typical[index] - 1.0) * (grams / Typical[index] - 1.0);

        private double[] Sum(Func<int, double> grams)
        {
            var values = new double[Tracked];
            for (var i = 0; i < PerGram.Length; i++)
                for (var n = 0; n < Tracked; n++)
                    values[n] += PerGram[i][n] * grams(i);
            return values;
        }

        /// <summary>The nearest amount on the ingredient's own step inside its range.</summary>
        public double Snap(int index, double grams)
        {
            var ingredient = Recipe.Ingredients[index];
            var steps = Math.Round((grams - ingredient.Typical) / ingredient.Step);
            var fewest = Math.Ceiling((ingredient.Min - ingredient.Typical) / ingredient.Step - 0.001);
            var most = Math.Floor((ingredient.Max - ingredient.Typical) / ingredient.Step + 0.001);
            return ingredient.Typical + Math.Clamp(steps, fewest, most) * ingredient.Step;
        }

        /// <summary>Whether this is still the same good dish: every ingredient inside its range and the plate not too full.</summary>
        public bool IsAcceptable()
        {
            if (Weight > PlateLimitGrams + 0.01)
                return false;
            for (var i = 0; i < Grams.Length; i++)
                if (Grams[i] < Recipe.Ingredients[i].Min - 0.01 || Grams[i] > Recipe.Ingredients[i].Max + 0.01)
                    return false;
            return true;
        }
    }

    private sealed class Extra(MealPlanCatalog? catalog, MealType slot, PlanSide side, double? grams = null, double[]? perGram = null)
    {
        public MealType Slot { get; } = slot;
        public int At { get; } = Array.IndexOf(SlotOrder, slot);
        public PlanSide Side { get; } = side;
        public bool Fixed { get; } = grams is not null && perGram is null;
        public double[] PerGram { get; } = perGram ?? DayMealPlanner.PerGram(catalog!.FoodsBySlug[side.Food]);
        public double Grams { get; set; } = grams ?? Math.Round((side.Min + side.Max) / 2.0 / side.Step) * side.Step;

        public ulong Code { get; } = SeededOrder.Fnv1a64($"{slot}|{side.Id}");

        public Extra Copy() => Fixed ? this : new Extra(null, Slot, Side, Grams, PerGram);
    }

    private static double[] PerGram(PlanFood food)
    {
        var values = new double[Tracked];
        for (var n = 0; n < Nutrients; n++)
            values[n] = (food.Per100g[n] ?? 0f) / 100.0;
        for (var n = Nutrients; n < Tracked; n++)
            values[n] = (food.Limits100g[n - Nutrients] ?? 0f) / 100.0;
        // An animal food without its own retinol figure counts all its vitamin A as preformed.
        if (food.Diet.Animal && food.Limits100g[^1] is null)
            values[Tracked - 1] = values[(int)PlanNutrient.VitaminA];
        return values;
    }

    /// <summary>The day's targets and the convex cost of missing them.</summary>
    private sealed class Targets
    {
        // The search aims slightly inside each band, so rounding to grams never pushes a met day out of it.
        private const double Margin = 0.005;
        private readonly double _protein;
        private readonly double _carbs;
        private readonly double _fats;
        private readonly double[] _slotCalories;

        public Targets(DayPlanRequest request, double[] slotCalories)
        {
            if (request.NutrientGoals.Count != PlanNutrientGoals.TrackedCount)
                throw new ArgumentException("Twelve nutrient goals are required.", nameof(request));
            Goals = request.NutrientGoals.Select(goal => goal > 0f && float.IsFinite(goal) ? goal : 0f).ToArray();
            Calories = request.Calories;
            _protein = request.Protein;
            _carbs = request.Carbs;
            _fats = request.Fats;
            _slotCalories = slotCalories;
        }

        private static readonly int[] TrackedAt = PlanNutrientGoals.Tracked.Select(nutrient => (int)nutrient).ToArray();
        public float[] Goals { get; }
        public double Calories { get; }

        public bool IsMet(Day day) => Misses(day.Totals, 0.0) <= 0.0;

        public double Cost(Day day)
        {
            var cost = 1000.0 * Misses(day.Totals, Margin) + 0.02 * day.Unusual;
            foreach (var dish in day.Dishes)
                if (_slotCalories[dish.At] > 0.0)
                    cost += 0.5 * Square(Math.Max(0.0, Math.Abs(day.SlotCalories[dish.At] / _slotCalories[dish.At] - 1.0) - 0.30));
            return cost + 0.05 * day.Sides.Count + 10.0 * Discomfort(day);
        }

        /// <summary>Protein, fiber and the snack stay in the range that is pleasant to eat.</summary>
        public bool IsComfortable(Day day) => Discomfort(day) <= 0.00001;

        /// <summary>Protein, fiber and the snack are not far above that range, and no upper limit is passed.</summary>
        public bool IsWithinCeilings(Day day) =>
            (_protein <= 0.0 || day.Totals[1] <= _protein * ProteinCeiling) &&
            day.Totals[(int)PlanNutrient.Fiber] <= FiberComfortGrams * 1.25 &&
            SnackShare(day) <= SnackCalorieShare + 0.02 &&
            Array.TrueForAll(Limits, limit => limit.IsSoft || day.Totals[limit.Index] <= limit.Amount);

        /// <summary>Orders finished days: first those that meet every target, then the comfortable ones, then the closest ones.</summary>
        public double Rank(Day day) => IsMet(day)
            ? Math.Min(0.9, 5.0 * Discomfort(day)) + (IsWithinCeilings(day) ? 0.0 : 1.0)
            : 2.0 + Cost(day);

        private double Discomfort(Day day) =>
            (_protein <= 0.0 ? 0.0 : Square(Math.Max(0.0, day.Totals[1] / _protein - (ProteinComfort - 0.005)))) +
            Square(Math.Max(0.0, day.Totals[(int)PlanNutrient.Fiber] / FiberComfortGrams - 0.995)) +
            Square(Math.Max(0.0, SnackShare(day) - (SnackCalorieShare - 0.005))) + Excess(day.Totals);

        /// <summary>How far the totals are above the adult upper limits; the soft ones count for less.</summary>
        private static double Excess(double[] totals)
        {
            var sum = 0.0;
            foreach (var limit in Limits)
                sum += (limit.IsSoft ? 0.1 : 1.0) * Square(Math.Max(0.0, totals[limit.Index] / limit.Amount - 0.99));
            return sum;
        }

        private static readonly PlanUpperLimit[] Limits = [.. PlanUpperLimits.All];

        private static readonly int SnackAt = Array.IndexOf(SlotOrder, MealType.Snack);

        private static double SnackShare(Day day) => day.Dishes.Count < 3 || day.Totals[0] <= 0.0
            ? 0.0
            : day.SlotCalories[SnackAt] / day.Totals[0];

        /// <summary>What a combination would miss if its portions simply grew or shrank together to the calorie target.</summary>
        public double Estimate(List<Dish> locked, List<Dish> dishes)
        {
            Span<double> low = stackalloc double[Tracked];
            Span<double> usual = stackalloc double[Tracked];
            Span<double> high = stackalloc double[Tracked];
            foreach (var dish in locked)
                Add(dish, low, usual, high);
            foreach (var dish in dishes)
                Add(dish, low, usual, high);
            foreach (var dish in locked)
                foreach (var side in dish.LockedSides)
                    for (var n = 0; n < Tracked; n++)
                    {
                        low[n] += side.PerGram[n] * side.Grams;
                        usual[n] += side.PerGram[n] * side.Grams;
                        high[n] += side.PerGram[n] * side.Grams;
                    }
            // Sides usually bring the last calories, so the dishes aim a little below the target.
            var wanted = Calories * 0.93;
            var end = wanted < usual[0] ? low : high;
            var share = Math.Abs(end[0] - usual[0]) < 1.0 ? 0.0 : Math.Clamp((wanted - usual[0]) / (end[0] - usual[0]), 0.0, 1.0);
            var totals = new double[Tracked];
            for (var n = 0; n < Tracked; n++)
                totals[n] = usual[n] + share * (end[n] - usual[n]);
            return Misses(totals, 0.0, 0.5) + 0.5 * Excess(totals) + 0.5 * Square(Math.Max(0.0, totals[4] / FiberComfortGrams - 1.0)) +
                   (_protein <= 0.0 ? 0.0 : 0.5 * Square(Math.Max(0.0, totals[1] / _protein - ProteinComfort)));

            static void Add(Dish dish, Span<double> low, Span<double> usual, Span<double> high)
            {
                for (var n = 0; n < Tracked; n++)
                {
                    low[n] += dish.Range[0][n];
                    usual[n] += dish.Range[1][n];
                    high[n] += dish.Range[2][n];
                }
            }
        }

        /// <summary>What the micronutrients and protein would still lack with this side, before anything is resized.</summary>
        public double NutrientCostWith(Day day, Extra extra, double energyWeight)
        {
            var best = double.MaxValue;
            foreach (var grams in new[] { extra.Side.Min, extra.Side.Max })
            {
                var totals = new double[Tracked];
                for (var n = 0; n < Tracked; n++)
                    totals[n] = day.Totals[n] + extra.PerGram[n] * grams;
                // While other dishes can still be resized to rebalance calories, carbs and fats, those count for little.
                best = Math.Min(best, Misses(totals, Margin, energyWeight) + Excess(totals));
            }
            return best;
        }

        private double Misses(double[] totals, double margin, double energyWeight = 1.0)
        {
            var sum = energyWeight * (20.0 * Band(totals[0], Calories, CalorieTolerance - margin) +
                                      3.0 * Band(totals[2], _carbs, MacroTolerance - margin) +
                                      3.0 * Band(totals[3], _fats, MacroTolerance - margin)) +
                      3.0 * Floor(totals[1], _protein, ProteinFloor + margin);
            for (var i = 0; i < Goals.Length; i++)
                sum += Floor(totals[TrackedAt[i]], Goals[i], CoverageFloor + margin);
            return sum;
        }

        private static double Band(double actual, double target, double tolerance) => target <= 0.0
            ? 0.0
            : Square(Math.Max(0.0, Math.Abs(actual / target - 1.0) - tolerance));

        private static double Floor(double actual, double target, double floor) =>
            target <= 0.0 ? 0.0 : Square(Math.Max(0.0, floor - actual / target));

        private static double Square(double value) => value * value;
    }

    private sealed class Pools(MealPlanCatalog catalog, DayPlanRequest request)
    {
        /// <summary>Every dish of the slot that fits the diet and is not excluded.</summary>
        public List<PlanRecipe> Available(MealType slot) =>
            Usable(slot).Where(recipe => !IsExcluded(slot, recipe)).ToList();

        /// <summary>
        /// The dishes this date may choose from. The pool is split into lanes and each date owns one, so a dish cannot
        /// come back within three days, with no history to store. Inside the lane the order rotates from visit to visit.
        /// </summary>
        public List<PlanRecipe> Lane(MealType slot, DateOnly date)
        {
            var usable = Usable(slot);
            if (usable.Count == 0)
                return [];
            var ordered = SeededOrder.Shuffle(usable, $"{request.UserSeed}|{slot}|{request.Style}", recipe => recipe.Id);
            var lane = date.DayNumber % MaximumLanes;
            var members = LaneMembers(ordered, lane);
            if (members.Count == 0)
                members = ordered;
            var rotation = date.DayNumber / MaximumLanes % members.Count;
            var rotated = members.Skip(rotation).Concat(members.Take(rotation)).Where(recipe => !IsExcluded(slot, recipe)).ToList();
            // Someone who asks for another dish sees every other dish of the lane before the lane opens up.
            return rotated.Count > 0 || !HasExclusions(slot) ? rotated : Available(slot);
        }

        /// <summary>
        /// Deals the dishes so that every lane gets its share of dishes with meat or fish and of dishes rich in protein;
        /// a lane without either could not meet a high protein target. Which of four similar dishes goes where is random.
        /// </summary>
        private List<PlanRecipe> LaneMembers(List<PlanRecipe> shuffled, int lane) => shuffled
            .Select((recipe, index) => (Recipe: recipe, Index: index))
            .OrderBy(item => IsUnaskedSubstitute(catalog, request, item.Recipe))
            .ThenByDescending(item => ProteinShare(item.Recipe))
            .ThenBy(item => item.Index)
            .Chunk(MaximumLanes)
            .SelectMany(similar => similar.OrderBy(item => item.Index).Where((_, at) => at == lane))
            .OrderBy(item => item.Index)
            .Select(item => item.Recipe)
            .ToList();

        private double ProteinShare(PlanRecipe recipe)
        {
            double protein = 0.0, calories = 0.0;
            foreach (var ingredient in recipe.Ingredients)
            {
                var perGram = PerGram(catalog.FoodsBySlug[ingredient.Food]);
                calories += perGram[0] * ingredient.Typical;
                protein += perGram[1] * ingredient.Typical;
            }
            return calories <= 0.0 ? 0.0 : protein / calories;
        }

        /// <summary>The lane first, then every other dish that no nearby day serves.</summary>
        public List<PlanRecipe> LaneAndUnserved(MealType slot, DateOnly date, List<PlanRecipe> lane, HashSet<string> served) =>
            lane.Concat(SeededOrder.Shuffle(Available(slot), $"{request.UserSeed}|{date.DayNumber}|{slot}", recipe => recipe.Id)
                .Where(recipe => !served.Contains(recipe.Id) && !lane.Contains(recipe))).ToList();

        public List<PlanSide> Sides(MealType slot) => catalog.Sides
            .Where(side => side.Slots.Contains(slot.ToString(), StringComparer.OrdinalIgnoreCase) && IsFoodUsable(side.Food))
            .ToList();

        private bool HasExclusions(MealType slot) =>
            request.ExcludedRecipeIds is not null && request.ExcludedRecipeIds.TryGetValue(slot, out var set) && set.Count > 0;

        private bool IsExcluded(MealType slot, PlanRecipe recipe) =>
            request.ExcludedRecipeIds is not null && request.ExcludedRecipeIds.TryGetValue(slot, out var set) && set.Contains(recipe.Id);

        private List<PlanRecipe> Usable(MealType slot) => catalog.Recipes.Where(recipe =>
            string.Equals(recipe.MealType, slot.ToString(), StringComparison.OrdinalIgnoreCase) &&
            (slot != MealType.Breakfast ||
             string.Equals(recipe.BreakfastStyle, request.Style.ToString(), StringComparison.OrdinalIgnoreCase)) &&
            recipe.Ingredients.All(ingredient => IsFoodUsable(ingredient.Food))).ToList();

        private bool IsFoodUsable(string slug) =>
            catalog.FoodsBySlug.TryGetValue(slug, out var food) &&
            (request.AvailableFoods is null || request.AvailableFoods.Contains(slug)) && Allowed(food.Diet);

        private bool Allowed(PlanFoodDiet diet)
        {
            foreach (var tag in request.Diet)
            {
                switch (tag)
                {
                    case DietaryTag.Vegetarian when diet.MeatOrFish:
                    case DietaryTag.Vegan when diet.MeatOrFish || diet.Animal:
                    case DietaryTag.GlutenFree when diet.Gluten:
                    case DietaryTag.LactoseFree when diet.Lactose:
                        return false;
                }
            }
            return true;
        }
    }

    /// <summary>Deterministic numbers from a text key, the same on every platform.</summary>
    private sealed class SeededRandom(string key)
    {
        private ulong _state = SeededOrder.Fnv1a64(key);

        public int Below(int limit) => (int)(SeededOrder.Next(ref _state) % (ulong)limit);
    }

    /// <summary>Stable seeded shuffle: the same seed and key always give the same order on every platform.</summary>
    private static class SeededOrder
    {
        public static List<T> Shuffle<T>(IReadOnlyList<T> items, string key, Func<T, string> identity)
        {
            var list = items.OrderBy(identity, StringComparer.Ordinal).ToList();
            var state = Fnv1a64(key);
            for (var i = list.Count - 1; i > 0; i--)
            {
                var j = (int)(Next(ref state) % (ulong)(i + 1));
                (list[i], list[j]) = (list[j], list[i]);
            }
            return list;
        }

        public static ulong Next(ref ulong state)
        {
            state += 0x9E3779B97F4A7C15UL;
            var z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public static ulong Fnv1a64(string text)
        {
            var hash = 0xCBF29CE484222325UL;
            foreach (var b in Encoding.UTF8.GetBytes(text))
            {
                hash ^= b;
                hash *= 0x100000001B3UL;
            }
            return hash;
        }
    }
}
