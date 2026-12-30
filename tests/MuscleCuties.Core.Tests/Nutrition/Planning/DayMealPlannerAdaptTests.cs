using System.Diagnostics;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Nutrition.Planning;
using Xunit;
using Xunit.Abstractions;

namespace MuscleCuties.Core.Tests.Nutrition.Planning;

/// <summary>The rest of the day makes up for food from outside the plan, over many days, diets and entries.</summary>
public sealed class DayMealPlannerAdaptTests(ITestOutputHelper output)
{
    private static readonly MealPlanCatalog Catalog = MealPlanCatalog.Embedded;
    private static readonly MealType[] Slots = [MealType.Breakfast, MealType.Lunch, MealType.Dinner, MealType.Snack];
    private static readonly Dictionary<MealType, PlanLockedMeal> None = [];

    [Theory]
    [InlineData("")]
    [InlineData("Vegetarian")]
    [InlineData("Vegan")]
    [InlineData("GlutenFree")]
    [InlineData("LactoseFree")]
    [InlineData("Vegan,GlutenFree")]
    public void TheDayStillMeetsItsTargetsAfterASmallExtra(string diet)
    {
        Assert.InRange(ShareOfDaysOnTarget(diet, small: true, plannedDinnerFirst: false), 0.95, 1);
        Assert.InRange(ShareOfDaysOnTarget(diet, small: true, plannedDinnerFirst: true), 0.95, 1);
    }

    // One food alone as a meal, up to 115% of the slot, sometimes leaves too little room for the rest.
    [Theory]
    [InlineData("")]
    [InlineData("Vegetarian")]
    [InlineData("Vegan")]
    [InlineData("GlutenFree")]
    [InlineData("LactoseFree")]
    [InlineData("Vegan,GlutenFree")]
    public void TheDayMostlyMeetsItsTargetsAfterAWholeMealFromOutside(string diet)
    {
        Assert.InRange(ShareOfDaysOnTarget(diet, small: false, plannedDinnerFirst: false), 0.8, 1);
        Assert.InRange(ShareOfDaysOnTarget(diet, small: false, plannedDinnerFirst: true), 0.7, 1);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(230, false, false)]
    [InlineData(260, false, true)]
    [InlineData(100, true, true)]
    public void HalfOfTheSlotMakesAWholeMeal(float eaten, bool isPlannedDish, bool expected) =>
        Assert.Equal(expected, PlanLoggedMeal.IsWholeMeal(isPlannedDish, eaten, 500f));

    [Fact]
    public void ADayWithoutFoodFromOutsideIsTheFirstPlanAndAnImpossibleOneIsHonest()
    {
        var request = Request("", 0, 2070f);
        var first = DayMealPlanner.Plan(Catalog, request);
        Assert.Same(first, DayMealPlanner.Adapt(Catalog, request, first, None, None, new Dictionary<MealType, PlanLoggedMeal>()));
        // Logging exactly what was planned changes nothing for the other meals.
        var planned = first.Meals.Single(meal => meal.MealType == MealType.Dinner);
        var after = DayMealPlanner.Adapt(Catalog, request, first, None, None, new Dictionary<MealType, PlanLoggedMeal>
            { [MealType.Dinner] = new(planned.Nutrients, planned.Unknown) });
        Assert.All(after.Meals, meal => Assert.Equal(Grams(first, meal.MealType), Grams(after, meal.MealType)));

        var feast = new PlanLoggedMeal([2600f, 60f, 300f, 130f, .. new float[12]], new bool[16]);
        var honest = DayMealPlanner.Adapt(Catalog, request, first, None, None, new Dictionary<MealType, PlanLoggedMeal> { [MealType.Lunch] = feast });
        Assert.Equal(3, honest.Meals.Count);
        Assert.Equal(honest.Meals.Sum(meal => meal.Nutrients[0]) + 2600f, honest.Totals[0], 1f);
        Assert.True(honest.Meals.Sum(meal => meal.Nutrients[0]) < first.Meals.Where(meal => meal.MealType != MealType.Lunch).Sum(meal => meal.Nutrients[0]));
    }

    [Fact]
    public void ADishShePickedStaysAndAnUnsuitableOneDoesNot()
    {
        var request = Request("Vegan", 3, 2070f);
        var first = DayMealPlanner.Plan(Catalog, request);
        var swap = DayMealPlanner.Replace(Catalog, request with
        {
            Slots = [MealType.Dinner],
            Locked = first.Meals.Where(meal => meal.MealType != MealType.Dinner).ToDictionary(meal => meal.MealType, PlanLockedMeal.From),
            ExcludedRecipeIds = new Dictionary<MealType, IReadOnlySet<string>> { [MealType.Dinner] = new HashSet<string> { DishOf(first, MealType.Dinner) } }
        }, MealType.Dinner);
        var picked = new Dictionary<MealType, PlanLockedMeal> { [MealType.Dinner] = PlanLockedMeal.From(swap.Meals.Single(meal => meal.MealType == MealType.Dinner)) };

        var kept = DayMealPlanner.Adapt(Catalog, request, first, picked, None, new Dictionary<MealType, PlanLoggedMeal>());
        Assert.Equal(DishOf(swap, MealType.Dinner), DishOf(kept, MealType.Dinner));

        var meat = Catalog.Recipes.First(recipe => recipe.MealType == "Dinner" && recipe.Ingredients.Any(item => Catalog.FoodsBySlug[item.Food].Diet.MeatOrFish));
        var refused = DayMealPlanner.Adapt(Catalog, request, first, new Dictionary<MealType, PlanLockedMeal> { [MealType.Dinner] = new(meat.Id) },
            None, new Dictionary<MealType, PlanLoggedMeal>());
        Assert.Equal(DishOf(first, MealType.Dinner), DishOf(refused, MealType.Dinner));
    }

    [Theory]
    [InlineData("milk_whole")]
    [InlineData("yogurt")]
    [InlineData("feta")]
    public void AVeganPlanNeverKeepsADairySide(string food)
    {
        var request = Request("Vegan", 3, 2070f);
        var first = DayMealPlanner.Plan(Catalog, request);
        var sides = Catalog.Sides.Where(side => side.Food.Contains(food, StringComparison.Ordinal) && Catalog.FoodsBySlug[side.Food].Diet.Animal).ToList();
        Assert.NotEmpty(sides);
        // A small extra makes the planner look at the screen, too.
        var logged = new Dictionary<MealType, PlanLoggedMeal>
            { [MealType.Snack] = Entry(Catalog.Foods.First(item => item.Per100g[0] > 100f), 150f) with { TakesSlot = false } };
        foreach (var side in sides)
        foreach (var slot in Slots)
        {
            var withSide = new Dictionary<MealType, PlanLockedMeal>(first.Meals.ToDictionary(meal => meal.MealType, PlanLockedMeal.From));
            withSide[slot] = withSide[slot] with { FixedSides = [new PlanLockedSide(side, 100f)] };
            foreach (var eaten in new[] { new Dictionary<MealType, PlanLoggedMeal>(), logged })
            foreach (var day in new[]
                     {
                         DayMealPlanner.Adapt(Catalog, request, first, new Dictionary<MealType, PlanLockedMeal> { [slot] = withSide[slot] }, None, eaten),
                         DayMealPlanner.Adapt(Catalog, request, first, None, withSide, eaten)
                     })
                Assert.All(day.Meals.SelectMany(meal => meal.Sides), kept => Assert.False(Catalog.FoodsBySlug[kept.Side.Food].Diet.Animal));
        }
    }

    private double ShareOfDaysOnTarget(string diet, bool small, bool plannedDinnerFirst)
    {
        var random = new Random(20270301);
        var (met, changed, open, tried) = (0, 0, 0, 0);
        var times = new List<double>();
        foreach (var calories in new[] { 1700f, 2070f })
        for (var day = 0; day < 28; day++)
        {
            var request = Request(diet, day, calories);
            var first = DayMealPlanner.Plan(Catalog, request);
            var logged = new Dictionary<MealType, PlanLoggedMeal>();
            if (plannedDinnerFirst)
            {
                var dinner = first.Meals.Single(meal => meal.MealType == MealType.Dinner);
                logged[MealType.Dinner] = new PlanLoggedMeal(dinner.Nutrients, dinner.Unknown);
            }
            var before = DayMealPlanner.Adapt(Catalog, request, first, None, None, logged);
            var slot = Slots[random.Next(2)];
            var slotCalories = first.Meals.Single(meal => meal.MealType == slot).Nutrients[0];
            var share = small ? 0.1 + 0.35 * random.NextDouble() : 0.55 + 0.6 * random.NextDouble();
            var foods = Catalog.Foods.Where(food => food.Per100g[0] > 40f).ToList();
            var eaten = Entry(foods[random.Next(foods.Count)], (float)(share * slotCalories)) with { TakesSlot = !small };
            var diary = new Dictionary<MealType, PlanLoggedMeal>(logged) { [slot] = eaten };
            var shown = before.Meals.ToDictionary(meal => meal.MealType, PlanLockedMeal.From);

            var watch = Stopwatch.StartNew();
            var after = DayMealPlanner.Adapt(Catalog, request, first, None, shown, diary);
            times.Add(watch.Elapsed.TotalMilliseconds);

            Assert.Equal(!small, after.Meals.All(meal => meal.MealType != slot));
            Assert.Equal(after.Meals.Sum(meal => meal.Nutrients[0]) + diary.Values.Sum(meal => meal.Nutrients[0]), after.Totals[0], 1f);
            Assert.DoesNotContain(after.Meals, meal => plannedDinnerFirst && meal.MealType == MealType.Dinner);
            foreach (var meal in after.Meals)
                Assert.All(meal.Recipe.Ingredients.Zip(meal.Ingredients), pair => Assert.InRange(pair.Second.Grams, pair.First.Min - 0.1f, pair.First.Max + 0.1f));
            // The next load finds the same day, and taking the entry out brings the earlier one back.
            var screen = after.Meals.ToDictionary(meal => meal.MealType, PlanLockedMeal.From);
            var same = DayMealPlanner.Adapt(Catalog, request, first, None, shown, diary);
            Assert.All(after.Meals, meal => Assert.Equal(Grams(after, meal.MealType), Grams(same, meal.MealType)));
            var restored = DayMealPlanner.Adapt(Catalog, request, first, None, screen, logged);
            Assert.All(before.Meals, meal => Assert.Equal(Grams(before, meal.MealType), Grams(restored, meal.MealType)));

            tried++;
            met += Meets(after, request) ? 1 : 0;
            open += after.Meals.Count;
            changed += after.Meals.Count(meal => meal.Recipe.Id != DishOf(first, meal.MealType));
        }
        times.Sort();
        output.WriteLine($"[{diet}] {(small ? "small extra" : "whole meal")}{(plannedDinnerFirst ? " after the planned dinner" : "")}: " +
                         $"{met}/{tried} days meet every target, {changed}/{open} open dishes changed, " +
                         $"median {times[times.Count / 2]:0.0} ms, p95 {times[times.Count * 95 / 100]:0.0} ms, max {times[^1]:0.0} ms");
        return (double)met / tried;
    }

    private static bool Meets(DayPlanResult day, DayPlanRequest request) => day.MinimumCoverageRatio >= 0.949f &&
        Math.Abs(day.Totals[0] / request.Calories - 1f) <= 0.051f && day.Totals[1] >= 0.899f * request.Protein &&
        Math.Abs(day.Totals[2] / request.Carbs - 1f) <= 0.101f && Math.Abs(day.Totals[3] / request.Fats - 1f) <= 0.101f;

    private static PlanLoggedMeal Entry(PlanFood food, float calories)
    {
        var grams = calories / food.Per100g[0]!.Value * 100f;
        return new PlanLoggedMeal(food.Per100g.Select(value => (value ?? 0f) * grams / 100f).ToArray(), food.Per100g.Select(value => value is null).ToArray());
    }

    private static string DishOf(DayPlanResult plan, MealType slot) => plan.Meals.Single(meal => meal.MealType == slot).Recipe.Id;

    private static string Grams(DayPlanResult plan, MealType slot)
    {
        var meal = plan.Meals.Single(item => item.MealType == slot);
        return meal.Recipe.Id + ":" + string.Join(",", meal.Ingredients.Select(item => item.Grams)) + ":" +
               string.Join(",", meal.Sides.Select(side => $"{side.Side.Id}={side.Portion.Grams}"));
    }

    private static DayPlanRequest Request(string diet, int day, float calories)
    {
        Assert.True(DietaryTagParser.TryParse(diet, out var tags));
        return new DayPlanRequest(new DateOnly(2027, 3, 1).AddDays(day), 11UL, calories, calories * 0.21f / 4f, calories * 0.49f / 4f,
            calories * 0.30f / 9f, PlanNutrientGoals.Resolve(null), tags, BreakfastPreference.Savoury, Slots);
    }
}
