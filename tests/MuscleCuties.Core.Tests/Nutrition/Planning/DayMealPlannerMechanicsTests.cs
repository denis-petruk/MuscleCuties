using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Tests.Nutrition.Planning;

/// <summary>Planner rules checked on a synthetic catalog: determinism, the three-day rule, diet, ranges, plate, unknowns, locks.</summary>
public sealed class DayMealPlannerMechanicsTests
{
    private static readonly MealPlanCatalog Catalog = SyntheticMealPlanCatalog.Build();
    private static readonly MealType[] AllSlots = [MealType.Breakfast, MealType.Lunch, MealType.Dinner, MealType.Snack];

    private static DayPlanRequest Request(DateOnly date, ulong seed = 42UL, float calories = 2000f,
        DietaryTag[]? diet = null, BreakfastPreference style = BreakfastPreference.Savoury,
        IReadOnlyCollection<MealType>? slots = null) =>
        new(date, seed, calories, calories * 0.25f / 4f, calories * 0.45f / 4f, calories * 0.30f / 9f,
            PlanNutrientGoals.Defaults, new HashSet<DietaryTag>(diet ?? []), style, slots ?? AllSlots);

    [Fact]
    public void SameInputsGiveTheSamePlan()
    {
        var first = DayMealPlanner.Plan(Catalog, Request(new DateOnly(2027, 1, 5)));
        var second = DayMealPlanner.Plan(Catalog, Request(new DateOnly(2027, 1, 5)));

        Assert.Equal(Signature(first), Signature(second));
    }

    [Fact]
    public void NoDishRepeatsWithinThreeDays()
    {
        var start = new DateOnly(2027, 1, 1);
        var plans = Enumerable.Range(0, 120).Select(day => DayMealPlanner.Plan(Catalog, Request(start.AddDays(day)))).ToList();

        for (var day = 0; day < plans.Count; day++)
        {
            for (var gap = 1; gap <= 3 && day + gap < plans.Count; gap++)
            {
                var today = plans[day].Meals.Select(m => m.Recipe.Id).ToHashSet();
                var later = plans[day + gap].Meals.Select(m => m.Recipe.Id).ToHashSet();
                Assert.Empty(today.Intersect(later));
            }
        }
    }

    [Fact]
    public void DinnersVaryAcrossFourWeeks()
    {
        var start = new DateOnly(2027, 2, 1);
        var dinners = Enumerable.Range(0, 28)
            .Select(day => DayMealPlanner.Plan(Catalog, Request(start.AddDays(day))).Meals.Single(m => m.MealType == MealType.Dinner).Recipe.Id)
            .Distinct()
            .Count();

        Assert.True(dinners >= 12, $"Only {dinners} different dinners over 28 days.");
    }

    [Fact]
    public void VeganAndGlutenFreeDaysContainOnlyAllowedFoods()
    {
        var diet = new[] { DietaryTag.Vegan, DietaryTag.GlutenFree };
        for (var day = 0; day < 28; day++)
        {
            var plan = DayMealPlanner.Plan(Catalog, Request(new DateOnly(2027, 3, 1).AddDays(day), diet: diet));
            foreach (var meal in plan.Meals)
            foreach (var ingredient in meal.Ingredients)
            {
                var food = Catalog.FoodsBySlug[ingredient.Food];
                Assert.False(food.Diet.MeatOrFish, food.Slug);
                Assert.False(food.Diet.Animal, food.Slug);
                Assert.False(food.Diet.Gluten, food.Slug);
            }
        }
    }

    [Fact]
    public void LactoseFreeDayUsesNoLactoseFood()
    {
        var plan = DayMealPlanner.Plan(Catalog, Request(new DateOnly(2027, 3, 9), diet: [DietaryTag.LactoseFree]));
        Assert.DoesNotContain(plan.Meals.SelectMany(m => m.Ingredients), i => Catalog.FoodsBySlug[i.Food].Diet.Lactose);
    }

    [Fact]
    public void PortionsKeepEveryIngredientInItsRangeAndStepAndUnderThePlateLimit()
    {
        var plan = DayMealPlanner.Plan(Catalog, Request(new DateOnly(2027, 4, 2)));
        foreach (var meal in plan.Meals)
        {
            Assert.True(meal.TotalGrams <= DayMealPlanner.PlateLimitGrams + 0.01f, $"{meal.Recipe.Id} {meal.TotalGrams} g");
            foreach (var ingredient in meal.Ingredients)
            {
                var spec = meal.Recipe.Ingredients.Single(i => i.Food == ingredient.Food);
                Assert.InRange(ingredient.Grams, spec.Min - 0.01f, spec.Max + 0.01f);
                var steps = ingredient.Grams / spec.Step;
                Assert.True(Math.Abs(steps - MathF.Round(steps)) < 0.01f, $"{ingredient.Food} {ingredient.Grams} off step {spec.Step}");
            }
        }
    }

    [Fact]
    public void UnknownNutrientCountsAsZeroAndIsReportedAsUnknown()
    {
        var unknownDish = SyntheticMealPlanCatalog.Dish("Dinner", null, "unknown_micro_food", "brown_rice", "spinach");
        var catalog = MealPlanCatalog.Create(Catalog.Foods, [unknownDish]);
        var plan = DayMealPlanner.Plan(catalog, Request(new DateOnly(2027, 5, 1), slots: [MealType.Dinner]));

        var iron = plan.Coverage.Single(c => c.Nutrient == PlanNutrient.Iron);
        Assert.True(iron.Unknown);
        var fiber = plan.Coverage.Single(c => c.Nutrient == PlanNutrient.Fiber);
        Assert.False(fiber.Unknown);
    }

    [Fact]
    public void LowCaloriePlanReturnsItsHonestCoverage()
    {
        var plan = DayMealPlanner.Plan(Catalog, Request(new DateOnly(2027, 6, 3), calories: 1200f));

        Assert.NotEmpty(plan.Meals);
        Assert.Equal(PlanNutrientGoals.TrackedCount, plan.Coverage.Count);
        Assert.All(plan.Coverage, c => Assert.True(float.IsFinite(c.Ratio) && c.Ratio >= 0f));
        Assert.Equal(plan.Coverage.Min(c => c.Ratio), plan.MinimumCoverageRatio, 4);
        var kcal = plan.Totals[(int)PlanNutrient.Calories];
        Assert.InRange(kcal, 1200f * 0.9f, 1200f * 1.1f);
    }

    [Fact]
    public void RankSlotReturnsDistinctDishesForTheSlot()
    {
        var dishes = DayMealPlanner.RankSlot(Catalog, Request(new DateOnly(2027, 7, 4), calories: 700f), MealType.Dinner, 3);

        Assert.Equal(3, dishes.Count);
        Assert.Equal(3, dishes.Select(d => d.Recipe.Id).Distinct().Count());
        Assert.All(dishes, d => Assert.Equal(MealType.Dinner, d.MealType));
    }

    [Fact]
    public void LockedMealKeepsItsGramsAndItsDish()
    {
        var first = DayMealPlanner.Plan(Catalog, Request(new DateOnly(2027, 8, 6)));
        var dinner = first.Meals.Single(m => m.MealType == MealType.Dinner);
        var fixedGrams = dinner.Ingredients.ToDictionary(i => i.Food, i => i.Grams, StringComparer.Ordinal);
        var request = Request(new DateOnly(2027, 8, 6)) with
        {
            Locked = new Dictionary<MealType, PlanLockedMeal> { [MealType.Dinner] = new(dinner.Recipe.Id, fixedGrams) }
        };

        var replanned = DayMealPlanner.Plan(Catalog, request);

        var kept = replanned.Meals.Single(m => m.MealType == MealType.Dinner);
        Assert.Equal(dinner.Recipe.Id, kept.Recipe.Id);
        foreach (var ingredient in kept.Ingredients)
            Assert.Equal(fixedGrams[ingredient.Food], ingredient.Grams, 1);
    }

    [Fact]
    public void ExcludedDishIsNotChosenAgainAndStaysInItsLane()
    {
        var date = new DateOnly(2027, 9, 7);
        var first = DayMealPlanner.Plan(Catalog, Request(date));
        var dinnerId = first.Meals.Single(m => m.MealType == MealType.Dinner).Recipe.Id;
        var request = Request(date) with
        {
            ExcludedRecipeIds = new Dictionary<MealType, IReadOnlySet<string>>
            {
                [MealType.Dinner] = new HashSet<string>([dinnerId], StringComparer.Ordinal)
            }
        };

        var refreshed = DayMealPlanner.Plan(Catalog, request);

        Assert.NotEqual(dinnerId, refreshed.Meals.Single(m => m.MealType == MealType.Dinner).Recipe.Id);
    }

    [Fact]
    public void MissingSlotIsReportedWhenNoDishFitsTheDiet()
    {
        var plan = DayMealPlanner.Plan(Catalog, Request(new DateOnly(2027, 10, 8), diet: [DietaryTag.Vegan],
            style: BreakfastPreference.Savoury));

        Assert.Contains(MealType.Breakfast, plan.MissingSlots);
        Assert.DoesNotContain(plan.Meals, m => m.MealType == MealType.Breakfast);
    }

    [Theory]
    [InlineData("", true, 0)]
    [InlineData("None", true, 0)]
    [InlineData("Vegan,GlutenFree", true, 2)]
    [InlineData("Vegetarian, Pescatarian", false, 0)]
    [InlineData("Vegan,Paleo", false, 0)]
    public void DietaryTagsAreParsedOrRefused(string stored, bool readable, int count)
    {
        var ok = DietaryTagParser.TryParse(stored, out var tags);

        Assert.Equal(readable, ok);
        if (readable)
            Assert.Equal(count, tags.Count);
    }

    private static string Signature(DayPlanResult plan) =>
        string.Join("|", plan.Meals.Select(m => $"{m.MealType}:{m.Recipe.Id}:{string.Join(",", m.Ingredients.Select(i => i.Grams.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)))}"));
}
