using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Nutrition.Planning;
using Xunit;
using Xunit.Abstractions;

namespace MuscleCuties.Core.Tests.Nutrition.Planning;

/// <summary>Another dish for one slot: the rest of the day stays, eaten food counts as eaten, and the choice is stable.</summary>
public sealed class DayMealPlannerReplaceTests(ITestOutputHelper output)
{
    private static readonly MealPlanCatalog Catalog = MealPlanCatalog.Embedded;
    private static readonly MealType[] Slots = [MealType.Breakfast, MealType.Lunch, MealType.Dinner, MealType.Snack];

    [Theory]
    [InlineData(null)]
    [InlineData(DietaryTag.Vegan)]
    public void TheOtherMealsStayAndTheTotalsAreTheDayOnScreen(DietaryTag? diet)
    {
        for (var day = 0; day < 10; day++)
        {
            var request = Request(day, diet);
            var plan = DayMealPlanner.Plan(Catalog, request);
            var swap = Swap(request, plan, MealType.Dinner);

            var again = DayMealPlanner.Replace(Catalog, swap, MealType.Dinner);

            var dinner = again.Meals.Single(meal => meal.MealType == MealType.Dinner);
            Assert.NotEqual(plan.Meals.Single(meal => meal.MealType == MealType.Dinner).Recipe.Id, dinner.Recipe.Id);
            Assert.All(dinner.Recipe.Ingredients.Zip(dinner.Ingredients), pair =>
                Assert.InRange(pair.Second.Grams, pair.First.Min - 0.1f, pair.First.Max + 0.1f));
            foreach (var kept in plan.Meals.Where(meal => meal.MealType != MealType.Dinner))
                Assert.Equal(kept.Nutrients[0], again.Meals.Single(meal => meal.MealType == kept.MealType).Nutrients[0], 0.5f);
            Assert.Equal(again.Meals.Sum(meal => meal.Nutrients[0]), again.Totals[0], 0.5f);
            Assert.Equal(dinner.Recipe.Id, DayMealPlanner.Replace(Catalog, swap, MealType.Dinner)
                .Meals.Single(meal => meal.MealType == MealType.Dinner).Recipe.Id);
        }
    }

    [Fact]
    public void FoodEatenInsteadOfThePlannedLunchIsCountedAndTheDinnerMakesUpForIt()
    {
        var request = Request(0, null);
        var plan = DayMealPlanner.Plan(Catalog, request);
        var swap = Swap(request, plan, MealType.Dinner);
        PlanLoggedMeal Eaten(float calories) => new([calories, 20f, calories / 8f, 10f, .. new float[12]], new bool[16]);

        DayPlanResult With(float calories) => DayMealPlanner.Replace(Catalog, swap, MealType.Dinner,
            new Dictionary<MealType, PlanLoggedMeal> { [MealType.Lunch] = Eaten(calories) });
        var light = With(200f);
        var heavy = With(1000f);

        Assert.DoesNotContain(light.Meals, meal => meal.MealType == MealType.Lunch);
        Assert.Equal(light.Meals.Sum(meal => meal.Nutrients[0]) + 200f, light.Totals[0], 0.5f);
        Assert.Equal(heavy.Meals.Sum(meal => meal.Nutrients[0]) + 1000f, heavy.Totals[0], 0.5f);
        Assert.True(Dinner(light) > Dinner(heavy), $"{Dinner(light)} after a light lunch, {Dinner(heavy)} after a heavy one");
        Assert.Equal(light.Coverage.Min(item => item.Amount / item.Goal), light.MinimumCoverageRatio, 0.001f);
    }

    [Fact]
    public void SomeoneWhoDrinksMilkRarelyGetsSoyMilk()
    {
        var (soy, dairy) = (0, 0);
        for (var day = 0; day < 56; day++)
        {
            var request = Request(day, null);
            var plan = DayMealPlanner.Plan(Catalog, request);
            var swap = DayMealPlanner.Replace(Catalog, Swap(request, plan, MealType.Breakfast), MealType.Breakfast);
            foreach (var side in plan.Meals.Concat(swap.Meals.Where(meal => meal.MealType == MealType.Breakfast)).SelectMany(meal => meal.Sides))
            {
                soy += side.Side.Id == "side-soy-milk" ? 1 : 0;
                dairy += side.Side.Id is "side-milk-whole" or "side-milk-1pct" or "side-kefir" ? 1 : 0;
            }
            Assert.True(plan.MeetsCoverageFloor);
        }
        output.WriteLine($"soy milk {soy}, cow's milk or kefir {dairy}");
        Assert.True(soy * 10 <= dairy, $"soy milk {soy}, cow's milk or kefir {dairy}");
    }

    /// <summary>These two people's closest lunches on paper all miss a nutrient, and a dish further down meets every goal.</summary>
    [Theory]
    [InlineData(1634)]
    [InlineData(3970)]
    public void ADishThatMeetsEveryGoalIsFoundEvenWhenTheClosestOnesFallShort(int person)
    {
        const float calories = 2000f;
        var request = Request(0, null) with
        {
            Date = new DateOnly(2026, 12, 24), UserSeed = (ulong)person * 7919UL + 3, Calories = calories,
            Protein = calories * .25f / 4, Carbs = calories * .45f / 4, Fats = calories * .3f / 9
        };

        var swap = DayMealPlanner.Replace(Catalog, Swap(request, DayMealPlanner.Plan(Catalog, request), MealType.Lunch), MealType.Lunch);

        Assert.True(swap.MeetsCoverageFloor, $"{swap.MinimumCoverageRatio}");
        Assert.InRange(swap.Totals[0], request.Calories * 0.949f, request.Calories * 1.051f);
        Assert.True(swap.Totals[1] >= request.Protein * 0.899f);
        Assert.InRange(swap.Totals[2], request.Carbs * 0.899f, request.Carbs * 1.101f);
        Assert.InRange(swap.Totals[3], request.Fats * 0.899f, request.Fats * 1.101f);
    }

    private static float Dinner(DayPlanResult plan) => plan.Meals.Single(meal => meal.MealType == MealType.Dinner).Nutrients[0];

    private static DayPlanRequest Request(int day, DietaryTag? diet) => new(new DateOnly(2027, 3, 1).AddDays(day), 11UL,
        1900f, 100f, 220f, 65f, PlanNutrientGoals.Resolve(null), diet is { } tag ? new HashSet<DietaryTag> { tag } : new HashSet<DietaryTag>(),
        BreakfastPreference.Savoury, Slots);

    private static DayPlanRequest Swap(DayPlanRequest request, DayPlanResult plan, MealType slot) => request with
    {
        Slots = [slot],
        Locked = plan.Meals.Where(meal => meal.MealType != slot).ToDictionary(meal => meal.MealType, PlanLockedMeal.From),
        ExcludedRecipeIds = new Dictionary<MealType, IReadOnlySet<string>>
            { [slot] = new HashSet<string> { plan.Meals.Single(meal => meal.MealType == slot).Recipe.Id } }
    };
}
