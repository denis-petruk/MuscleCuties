using System.Diagnostics;
using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Nutrition.Planning;
using Xunit.Abstractions;

namespace MuscleCuties.Core.Tests.Nutrition.Planning;

/// <summary>
/// Plans days over the shipped catalog for the targets real accounts get from <see cref="ServerNutritionTargetRule"/>:
/// every goal and pace, four body weights, three activity levels and two cycle phases, for six diets and both breakfast
/// styles. The account has confirmed that she is not pregnant: only then does a fat-loss goal get its calorie deficit.
/// A day passes when calories are within 5%, carbs and fats within 10%, protein reaches 90% of its minimum and every
/// one of the twelve micronutrients reaches 95% of its goal.
/// Set MUSCLECUTIES_PLANNER_GRID_DAYS to run more dates per profile.
/// </summary>
public sealed class DayMealPlannerGridTests(ITestOutputHelper output)
{
    private static readonly int DaysPerProfile =
        int.TryParse(Environment.GetEnvironmentVariable("MUSCLECUTIES_PLANNER_GRID_DAYS"), out var days) ? days : 3;

    private static readonly ReproductiveContext NotPregnant = new(PregnancyStatus.No, ContraceptionStatus.No);

    private static readonly MealType[] AllSlots = [MealType.Breakfast, MealType.Lunch, MealType.Dinner, MealType.Snack];

    public static TheoryData<string, double> Diets => new()
    {
        { "", 0.99 }, { "Vegetarian", 0.99 }, { "GlutenFree", 0.99 }, { "LactoseFree", 0.99 },
        { "Vegan", 0.95 }, { "Vegan,GlutenFree", 0.95 }
    };

    [Theory]
    [MemberData(nameof(Diets))]
    public void RealTargetsAreMetOnAlmostEveryDay(string diet, double requiredShare)
    {
        Assert.True(DietaryTagParser.TryParse(diet, out var tags));
        var catalog = MealPlanCatalog.Embedded;
        var days = 0;
        var met = 0;
        var lowDays = 0;
        var lowMet = 0;
        var lowWorst = 1.0;
        var lowCalories = 0.0;
        var sides = 0;
        var times = new List<double>();
        var misses = new Dictionary<string, int>();
        var worst = new Dictionary<string, double>();
        var byLevel = new SortedDictionary<int, (int Met, int All)>();
        var byGoal = new SortedDictionary<UserGoal, (int Met, int All)>();
        var examples = new List<string>();
        var limits = new SortedDictionary<PlanLimitedNutrient, int>();
        var overLimit = 0;
        foreach (var (name, goal, target) in Profiles())
        {
            for (var day = 0; day < DaysPerProfile; day++)
            {
                var style = (day + name.Length) % 2 == 0 ? BreakfastPreference.Savoury : BreakfastPreference.Sweet;
                var request = Request(new DateOnly(2027, 1, 1).AddDays(day * 5 + days % 7), (ulong)(days * 7919 + 13), target, tags, style);
                var watch = Stopwatch.StartNew();
                var plan = DayMealPlanner.Plan(catalog, request);
                times.Add(watch.Elapsed.TotalMilliseconds);
                days++;
                AssertServable(catalog, plan, tags);
                AssertComfortable(plan, target);
                AssertLimitsAreReported(catalog, plan);
                foreach (var over in plan.OverLimits)
                    limits[over.Nutrient] = limits.GetValueOrDefault(over.Nutrient) + 1;
                overLimit += plan.OverLimits.Any(over => !over.IsSoft) ? 1 : 0;
                sides += plan.Meals.Sum(meal => meal.Sides.Count);
                var problems = Problems(plan, target);
                if (target.Calories < 1600f)
                {
                    lowDays++;
                    lowMet += problems.Count == 0 ? 1 : 0;
                    lowWorst = Math.Min(lowWorst, plan.MinimumCoverageRatio);
                    lowCalories = Math.Max(lowCalories, Math.Abs(plan.Totals[0] / target.Calories - 1.0));
                    continue;
                }

                var level = (int)(target.Calories / 400f) * 400;
                var (levelMet, levelAll) = byLevel.GetValueOrDefault(level);
                byLevel[level] = (levelMet + (problems.Count == 0 ? 1 : 0), levelAll + 1);
                var (goalMet, goalAll) = byGoal.GetValueOrDefault(goal);
                byGoal[goal] = (goalMet + (problems.Count == 0 ? 1 : 0), goalAll + 1);
                if (problems.Count == 0)
                {
                    met++;
                    continue;
                }
                foreach (var (what, miss) in problems)
                {
                    misses[what] = misses.GetValueOrDefault(what) + 1;
                    worst[what] = Math.Max(worst.GetValueOrDefault(what), miss);
                }
                if (examples.Count < 6)
                    examples.Add($"{name} {style}: {string.Join(", ", problems.Select(p => $"{p.What} by {p.Miss:P1}"))}");
            }
        }

        var judged = days - lowDays;
        var share = (double)met / judged;
        times.Sort();
        output.WriteLine($"[{(diet == "" ? "no diet" : diet)}] {met}/{judged} = {share:P1} of days from 1600 kcal; below 1600: {lowMet}/{lowDays} (least covered nutrient in the worst day {lowWorst:P0}, worst calorie miss {lowCalories:P0}); sides per day {(double)sides / days:F2}");
        output.WriteLine("  by kcal: " + string.Join("  ", byLevel.Select(l => $"{l.Key}+: {l.Value.Met}/{l.Value.All}")));
        output.WriteLine("  by goal: " + string.Join("  ", byGoal.Select(g => $"{g.Key}: {g.Value.Met}/{g.Value.All}")));
        output.WriteLine("  misses: " + string.Join("  ", misses.OrderByDescending(m => m.Value).Select(m => $"{m.Key} x{m.Value} (worst {worst[m.Key]:P0})")));
        output.WriteLine($"  time ms: median {times[times.Count / 2]:F1}, p95 {times[(int)(times.Count * 0.95)]:F1}, worst {times[^1]:F1}");
        output.WriteLine($"  days above an upper limit: {overLimit}/{days}  " + string.Join("  ", limits.Select(l => $"{l.Key} x{l.Value}")));
        foreach (var example in examples)
            output.WriteLine("  " + example);
        Assert.True(share >= requiredShare, $"{diet}: only {share:P1} of {judged} days meet every target.");
        Assert.True(overLimit <= days * 0.02, $"{diet}: {overLimit} of {days} days pass an adult upper limit.");
        var fatLoss = byGoal[UserGoal.FatLoss];
        Assert.True((double)fatLoss.Met / fatLoss.All >= 0.95, $"{diet}: fat loss meets every target on {fatLoss.Met}/{fatLoss.All} days.");
    }

    [Theory]
    [InlineData("", 12)]
    [InlineData("Vegan", 8)]
    public void DishesRotateOverFourWeeksAndNeverRepeatWithinThreeDays(string diet, int minimumDinners)
    {
        Assert.True(DietaryTagParser.TryParse(diet, out var tags));
        foreach (var target in new[] { Target(55f, UserGoal.FatLoss), Target(65f, UserGoal.MuscleTone), Target(80f, UserGoal.Strength) })
        foreach (var style in new[] { BreakfastPreference.Savoury, BreakfastPreference.Sweet })
        {
            var plans = Enumerable.Range(0, 28).Select(day => DayMealPlanner.Plan(MealPlanCatalog.Embedded,
                Request(new DateOnly(2027, 4, 1).AddDays(day), 42UL, target, tags, style))).ToList();
            var dinners = plans.Select(plan => plan.Meals.Single(meal => meal.MealType == MealType.Dinner).Recipe.Id).Distinct().Count();
            output.WriteLine($"[{diet}] {target.Calories:F0} kcal {style}: {dinners} different dinners in 28 days");
            Assert.True(dinners >= minimumDinners, $"{diet} {target.Calories:F0} kcal {style}: only {dinners} different dinners.");
            for (var day = 0; day < plans.Count; day++)
            for (var gap = 1; gap <= 3 && day + gap < plans.Count; gap++)
                Assert.Empty(plans[day].Meals.Select(meal => meal.Recipe.Id).Intersect(plans[day + gap].Meals.Select(meal => meal.Recipe.Id)));
        }
    }

    [Fact]
    public void AFatLossProfileOnTheGridEatsBelowMaintenance()
    {
        var deficit = Target(70f, UserGoal.FatLoss);
        var maintenance = Target(70f, UserGoal.MaintainHealth);
        output.WriteLine($"70 kg, 4 workouts: fat loss {deficit.Calories:F0} kcal, maintain {maintenance.Calories:F0}, tone {Target(70f, UserGoal.MuscleTone).Calories:F0}, strength {Target(70f, UserGoal.Strength).Calories:F0}");
        Assert.True(deficit.Calories < maintenance.Calories * 0.95f);
    }

    [Theory]
    [InlineData("", 0.40)]
    [InlineData("GlutenFree", 0.40)]
    [InlineData("LactoseFree", 0.40)]
    [InlineData("Vegetarian", 0.50)]
    [InlineData("Vegan", 0.55)]
    [InlineData("Vegan,GlutenFree", 0.55)]
    public void FourWeeksArePleasantToLiveWith(string diet, double mushroomShare)
    {
        Assert.True(DietaryTagParser.TryParse(diet, out var tags));
        var mushrooms = 0;
        var substitutes = 0;
        var days = 0;
        foreach (var (weight, goal, style) in new[]
                 {
                     (60f, UserGoal.FatLoss, BreakfastPreference.Savoury), (72f, UserGoal.FatLoss, BreakfastPreference.Sweet),
                     (65f, UserGoal.MuscleTone, BreakfastPreference.Sweet), (80f, UserGoal.Strength, BreakfastPreference.Savoury)
                 })
        {
            var target = Target(weight, goal);
            var plans = Enumerable.Range(0, 28).Select(day => DayMealPlanner.Plan(MealPlanCatalog.Embedded,
                Request(new DateOnly(2027, 4, 1).AddDays(day), (ulong)weight, target, tags, style))).ToList();
            days += plans.Count;
            mushrooms += plans.Count(plan => plan.Meals.Any(meal =>
                meal.Ingredients.Any(i => FoodFamilies.IsUvMushroom(i.Food)) || meal.Sides.Any(side => FoodFamilies.IsUvMushroom(side.Side.Food))));

            substitutes += plans.Count(plan => plan.Meals.Any(meal =>
                meal.Recipe.Ingredients.All(i => !MealPlanCatalog.Embedded.FoodsBySlug[i.Food].Diet.MeatOrFish) &&
                FoodFamilies.Main(meal.Recipe).Overlaps(FoodFamilies.MeatSubstitutes)));

            var texts = plans.Select(plan => string.Join(" | ", plan.Meals.Select(Text))).ToList();
            for (var day = 0; day < plans.Count; day++)
            {
                Assert.DoesNotContain(texts[day], texts.Skip(day + 1).Take(14));
                foreach (var meal in plans[day].Meals)
                foreach (var side in meal.Sides)
                    Assert.True(side.Side.Pairs == "Any" || side.Side.Pairs == "Sweet" == meal.Recipe.IsSweet, $"{side.Side.Id} beside {meal.Recipe.Id}");
            }
            for (var start = 0; start + 7 <= plans.Count; start++)
            {
                var week = plans.Skip(start).Take(7).ToList();
                Assert.True(week.Sum(plan => plan.Meals.Sum(meal => meal.Sides.Count(side => FoodFamilies.IsShake(side.Side.Food)))) <= 2, "more than two shakes in a week");
                var often = week.SelectMany(plan => plan.Meals).GroupBy(meal => meal.Recipe.Id).MaxBy(group => group.Count())!;
                Assert.True(often.Count() <= 2, $"{often.Key} {often.Count()} times in a week");
            }
        }
        output.WriteLine($"[{diet}] UV-exposed mushrooms on {mushrooms}/{days} days, a tofu, tempeh, seitan or lupin dish on {substitutes}/{days}");
        Assert.True((double)mushrooms / days <= mushroomShare, $"{diet}: {mushrooms}/{days}");
        if (!tags.Contains(DietaryTag.Vegan) && !tags.Contains(DietaryTag.Vegetarian))
            Assert.True(substitutes <= days * 0.10, $"{diet}: nobody asked for {substitutes} days with a meat substitute");
    }

    [Theory]
    [InlineData("", 0.95)]
    [InlineData("Vegan", 0.85)]
    public void ThreeSwapsInARowEachSeeTheMealsOnScreen(string diet, double requiredShare)
    {
        Assert.True(DietaryTagParser.TryParse(diet, out var tags));
        var good = 0;
        var tried = 0;
        foreach (var (goal, weight) in new[] { (UserGoal.MaintainHealth, 56f), (UserGoal.FatLoss, 72f) })
        for (var day = 0; day < 10; day++)
        {
            var target = Target(weight, goal, 3);
            var request = Request(new DateOnly(2027, 2, 8).AddDays(day), 9UL, target, tags, BreakfastPreference.Savoury);
            var screen = DayMealPlanner.Plan(MealPlanCatalog.Embedded, request).Meals.ToDictionary(meal => meal.MealType);
            foreach (var slot in new[] { MealType.Lunch, MealType.Dinner, MealType.Snack })
            {
                var again = DayMealPlanner.Plan(MealPlanCatalog.Embedded, request with
                {
                    Slots = [slot],
                    Locked = screen.Where(meal => meal.Key != slot).ToDictionary(meal => meal.Key, meal => PlanLockedMeal.From(meal.Value)),
                    ExcludedRecipeIds = new Dictionary<MealType, IReadOnlySet<string>> { [slot] = new HashSet<string> { screen[slot].Recipe.Id } }
                });
                Assert.NotEqual(screen[slot].Recipe.Id, again.Meals.Single(meal => meal.MealType == slot).Recipe.Id);
                screen[slot] = again.Meals.Single(meal => meal.MealType == slot);
                tried++;
                good += Problems(again, target).Count == 0 ? 1 : 0;
            }
        }
        output.WriteLine($"[{diet}] after each of three swaps the day meets every target in {good}/{tried}");
        Assert.True(good >= tried * requiredShare, $"{good}/{tried}");
    }

    [Theory]
    [InlineData("", 0.85)]
    [InlineData("Vegan", 0.5)] // Three vegan meals stay as they are, so the fourth cannot always close the day; the app then shows the gap.
    public void AnotherDishKeepsTheRestOfTheDayAndTheTargets(string diet, double requiredShare)
    {
        Assert.True(DietaryTagParser.TryParse(diet, out var tags));
        var target = Target(65f, UserGoal.MuscleTone);
        var good = 0;
        var tried = 0;
        for (var day = 0; day < 14; day++)
        {
            var request = Request(new DateOnly(2027, 5, 1).AddDays(day), 5UL, target, tags, BreakfastPreference.Savoury);
            var plan = DayMealPlanner.Plan(MealPlanCatalog.Embedded, request);
            foreach (var slot in new[] { MealType.Lunch, MealType.Dinner })
            {
                var replaced = plan.Meals.Single(meal => meal.MealType == slot);
                var again = DayMealPlanner.Plan(MealPlanCatalog.Embedded, request with
                {
                    Slots = [slot],
                    Locked = plan.Meals.Where(meal => meal.MealType != slot).ToDictionary(meal => meal.MealType, PlanLockedMeal.From),
                    ExcludedRecipeIds = new Dictionary<MealType, IReadOnlySet<string>> { [slot] = new HashSet<string> { replaced.Recipe.Id } }
                });
                tried++;
                good += Problems(again, target).Count == 0 ? 1 : 0;
                Assert.NotEqual(replaced.Recipe.Id, again.Meals.Single(meal => meal.MealType == slot).Recipe.Id);
                foreach (var kept in plan.Meals.Where(meal => meal.MealType != slot))
                    Assert.Equal(Text(kept), Text(again.Meals.Single(meal => meal.MealType == kept.MealType)));
            }
        }
        output.WriteLine($"[{diet}] another dish keeps every target in {good}/{tried}");
        Assert.True(good >= tried * requiredShare, $"{good}/{tried}");
    }

    [Fact]
    public void ExampleDaysForTheReport()
    {
        foreach (var (title, target, diet) in new[]
                 {
                     ("65 kg, tone", Target(65f, UserGoal.MuscleTone), ""), ("60 kg, fat loss", Target(60f, UserGoal.FatLoss), ""),
                     ("65 kg, vegan tone", Target(65f, UserGoal.MuscleTone), "Vegan"),
                     ("60 kg, vegan gluten-free fat loss", Target(60f, UserGoal.FatLoss), "Vegan,GlutenFree")
                 })
        {
            Assert.True(DietaryTagParser.TryParse(diet, out var tags));
            var plan = DayMealPlanner.Plan(MealPlanCatalog.Embedded,
                Request(new DateOnly(2027, 1, 5), 7UL, target, tags, BreakfastPreference.Savoury));
            output.WriteLine($"\n{title}: target {target.Calories:F0} kcal P{target.Protein:F0} C{target.Carbs:F0} F{target.Fats:F0}; " +
                             $"plan {plan.Totals[0]:F0} kcal P{plan.Totals[1]:F0} C{plan.Totals[2]:F0} F{plan.Totals[3]:F0}; lowest nutrient {plan.MinimumCoverageRatio:P0}");
            foreach (var meal in plan.Meals)
                output.WriteLine($"  {meal.MealType}: {meal.Recipe.Name} ({meal.Nutrients[0]:F0} kcal): {Text(meal)}");
            output.WriteLine("  " + string.Join(", ", plan.Coverage.Select(c => $"{c.Nutrient} {c.Ratio:P0}")));
            Assert.Empty(Problems(plan, target));
        }
    }

    private static string Text(PlannedMeal meal) =>
        string.Join(", ", meal.Ingredients.Select(i => $"{i.Food} {i.Grams:F0}")) +
        string.Concat(meal.Sides.Select(side => $" + {side.Side.Name} {side.Portion.Grams:F0}"));

    /// <summary>Rules with no exceptions: the diet, the plate, the portion and the proportions of every dish.</summary>
    private static void AssertServable(MealPlanCatalog catalog, DayPlanResult plan, IReadOnlySet<DietaryTag> tags)
    {
        Assert.Empty(plan.MissingSlots);
        Assert.Equal(4, plan.Meals.Count);
        foreach (var meal in plan.Meals)
        {
            foreach (var slug in meal.Ingredients.Select(i => i.Food).Concat(meal.Sides.Select(side => side.Side.Food)))
            {
                var food = catalog.FoodsBySlug[slug].Diet;
                Assert.False(tags.Contains(DietaryTag.Vegan) && (food.Animal || food.MeatOrFish), slug);
                Assert.False(tags.Contains(DietaryTag.Vegetarian) && food.MeatOrFish, slug);
                Assert.False(tags.Contains(DietaryTag.GlutenFree) && food.Gluten, slug);
                Assert.False(tags.Contains(DietaryTag.LactoseFree) && food.Lactose, slug);
            }

            Assert.True(meal.TotalGrams <= DayMealPlanner.PlateLimitGrams + 0.1f, meal.Recipe.Id);
            foreach (var ingredient in meal.Ingredients)
            {
                var spec = meal.Recipe.Ingredients.First(i => i.Food == ingredient.Food);
                Assert.InRange(ingredient.Grams, spec.Min - 0.1f, spec.Max + 0.1f);
                Assert.True(ingredient.Grams > 0f, $"{ingredient.Food} at 0 g in {meal.Recipe.Id}");
            }
            Assert.True(meal.Sides.Count <= 2);
            foreach (var side in meal.Sides)
                Assert.InRange(side.Portion.Grams, side.Side.Min - 0.1f, side.Side.Max + 0.1f);
        }
    }

    /// <summary>The plan names every upper limit it passes and no other, counted here again from the foods.</summary>
    private static void AssertLimitsAreReported(MealPlanCatalog catalog, DayPlanResult plan)
    {
        double Total(Func<PlanFood, double> per100) => plan.Meals.Sum(meal =>
            meal.Ingredients.Sum(i => per100(catalog.FoodsBySlug[i.Food]) * i.Grams / 100.0) +
            meal.Sides.Sum(side => per100(catalog.FoodsBySlug[side.Side.Food]) * side.Portion.Grams / 100.0));
        foreach (var (nutrient, limit, total) in new[]
                 {
                     (PlanLimitedNutrient.Calcium, 2500.0, Total(food => food.Per100g[(int)PlanNutrient.Calcium] ?? 0f)),
                     (PlanLimitedNutrient.Iron, 40.0, Total(food => food.Per100g[(int)PlanNutrient.Iron] ?? 0f)),
                     (PlanLimitedNutrient.Zinc, 25.0, Total(food => food.Per100g[(int)PlanNutrient.Zinc] ?? 0f)),
                     (PlanLimitedNutrient.VitaminD, 100.0, Total(food => food.Per100g[(int)PlanNutrient.VitaminD] ?? 0f)),
                     (PlanLimitedNutrient.VitaminB6, 12.0, Total(food => food.Per100g[(int)PlanNutrient.VitaminB6] ?? 0f)),
                     (PlanLimitedNutrient.Sodium, 2300.0, Total(food => food.Limits100g[0] ?? 0f)),
                     (PlanLimitedNutrient.Selenium, 255.0, Total(food => food.Limits100g[1] ?? 0f)),
                     (PlanLimitedNutrient.PreformedVitaminA, 3000.0,
                         Total(food => food.Limits100g[2] ?? (food.Diet.Animal ? food.Per100g[(int)PlanNutrient.VitaminA] ?? 0f : 0f)))
                 })
            if (Math.Abs(total / limit - 1.0) > 0.0001)
                Assert.Equal(total > limit, plan.OverLimits.Any(over => over.Nutrient == nutrient));
    }

    [Fact]
    public void ADayThatCannotStayBelowALimitSaysSo()
    {
        var catalog = MealPlanCatalog.Embedded;
        var tofu = catalog.Recipes.First(recipe => recipe.MealType == "Lunch" && recipe.Ingredients.Any(i => i.Food == "firm_tofu_calcium_set"));
        var plan = DayMealPlanner.Plan(catalog, Request(new DateOnly(2027, 1, 5), 7UL, Target(65f, UserGoal.MuscleTone), new HashSet<DietaryTag>(),
            BreakfastPreference.Savoury) with
        {
            Slots = [MealType.Breakfast, MealType.Dinner, MealType.Snack],
            Locked = new Dictionary<MealType, PlanLockedMeal>
            {
                [MealType.Lunch] = new(tofu.Id, tofu.Ingredients.GroupBy(i => i.Food).ToDictionary(group => group.Key,
                    group => group.Key == "firm_tofu_calcium_set" ? 500f : group.First().Typical))
            }
        });
        var calcium = Assert.Single(plan.OverLimits, over => over.Nutrient == PlanLimitedNutrient.Calcium);
        Assert.True(calcium is { IsSoft: false, Limit: 2500f } && calcium.Amount > 2500f);
    }

    /// <summary>A day that meets its targets does so without piling up protein or turning the snack into a meal.</summary>
    private static void AssertComfortable(DayPlanResult plan, ServerNutritionTargetResult target)
    {
        if (Problems(plan, target).Count > 0)
            return;
        Assert.True(plan.Totals[1] <= target.Protein * 1.505f, $"protein {plan.Totals[1]:F0} for a target of {target.Protein:F0}");
        var snack = plan.Meals.Single(meal => meal.MealType == MealType.Snack).Nutrients[0];
        Assert.True(snack <= plan.Totals[0] * 0.33f, $"snack {snack:F0} of {plan.Totals[0]:F0} kcal");
    }

    private static List<(string What, double Miss)> Problems(DayPlanResult plan, ServerNutritionTargetResult target)
    {
        var result = new List<(string, double)>();
        void Check(string what, double miss)
        {
            if (miss > 0.0005) result.Add((what, miss));
        }
        Check("calories", Math.Abs(plan.Totals[0] / target.Calories - 1.0) - 0.05);
        Check("protein", 0.90 - plan.Totals[1] / target.Protein);
        Check("carbs", Math.Abs(plan.Totals[2] / target.Carbs - 1.0) - 0.10);
        Check("fats", Math.Abs(plan.Totals[3] / target.Fats - 1.0) - 0.10);
        foreach (var nutrient in plan.Coverage)
            Check(nutrient.Nutrient.ToString(), 0.95 - nutrient.Ratio);
        return result;
    }

    private static IEnumerable<(string Name, UserGoal Goal, ServerNutritionTargetResult Target)> Profiles()
    {
        foreach (var goal in Enum.GetValues<UserGoal>())
        foreach (var weight in new[] { 50f, 60f, 70f, 85f })
        foreach (var workouts in new[] { 0, 2, 4 })
        foreach (var phase in new[] { CyclePhase.Follicular, CyclePhase.Luteal })
        foreach (var pace in goal == UserGoal.FatLoss ? Enum.GetValues<WeightGoalPace>() : [WeightGoalPace.Steady])
            yield return ($"{goal} {weight:F0}kg {workouts}x {phase} {pace}", goal, Target(weight, goal, workouts, phase, pace));
    }

    private static ServerNutritionTargetResult Target(float weight, UserGoal goal, int workouts = 4, CyclePhase phase = CyclePhase.Follicular,
        WeightGoalPace pace = WeightGoalPace.Steady) =>
        ServerNutritionTargetRule.Calculate(30, 158f + (weight - 50f) * 0.4f, weight, workouts, goal, pace, "Intermediate",
            phase, NotPregnant, ProfileNutritionGoals.Empty);

    private static DayPlanRequest Request(DateOnly date, ulong seed, ServerNutritionTargetResult target, IReadOnlySet<DietaryTag> tags,
        BreakfastPreference style) =>
        new(date, seed, target.Calories, target.Protein, target.Carbs, target.Fats, PlanNutrientGoals.Defaults, tags, style,
            AllSlots);
}
