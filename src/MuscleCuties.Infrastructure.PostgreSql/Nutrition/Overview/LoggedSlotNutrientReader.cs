using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;

namespace MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;

/// <summary>
/// Reads what the diary holds for each slot of one day, so the plan counts what she ate and not what was planned. A food
/// entered with macros only keeps its macros, and its micronutrients are marked as unknown. Meals saved under a catalog
/// dish's name are the planned dish of their slot.
/// </summary>
public static class LoggedSlotNutrientReader
{
    /// <summary>The logged slots of the day with their nutrient totals.</summary>
    public static async Task<IReadOnlyDictionary<MealType, PlanLoggedMeal>> LoadAsync(
        PostgresDbContext db, Guid userId, DateOnly date, MealPlanCatalog catalog, Func<MealType, float> plannedCalories, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync<IReadOnlyDictionary<MealType, PlanLoggedMeal>>(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, userId, cancellationToken).ConfigureAwait(false);
            var meals = await db.LoggedMeals.AsNoTracking().Where(meal => meal.UserId == userId && meal.Date == date)
                .ToDictionaryAsync(meal => meal.Id, meal => new { meal.MealType, meal.AcceptedSuggestionName }, cancellationToken).ConfigureAwait(false);
            var entries = await db.FoodItemEntries.AsNoTracking()
                .Where(entry => entry.UserId == userId && entry.LocalDate == date && !entry.IsDeleted)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var slots = new Dictionary<MealType, PlanLoggedMeal>();

            if (meals.Count > 0)
            {
                var ids = meals.Keys.ToArray();
                var shared = await (from entry in db.LoggedMealEntries.AsNoTracking()
                    join food in db.CatalogFoodItems.AsNoTracking() on entry.CatalogFoodItemId equals food.Id
                    where entry.UserId == userId && ids.Contains(entry.LoggedMealId)
                    select new { entry.LoggedMealId, entry.Grams, Food = food }).ToListAsync(cancellationToken).ConfigureAwait(false);
                var own = await (from entry in db.LoggedMealEntries.AsNoTracking()
                    join food in db.UserFoodItems.AsNoTracking()
                        on new { entry.UserId, entry.UserFoodItemId } equals new { food.UserId, UserFoodItemId = (Guid?)food.Id }
                    where entry.UserId == userId && ids.Contains(entry.LoggedMealId)
                    select new { entry.LoggedMealId, entry.Grams, Food = food }).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var meal in meals.Values)
                    _ = Slot(slots, meal.MealType);
                foreach (var row in shared)
                    Add(Slot(slots, meals[row.LoggedMealId].MealType), Per100(row.Food), row.Grams);
                foreach (var row in own)
                    Add(Slot(slots, meals[row.LoggedMealId].MealType), Per100(row.Food), row.Grams);
            }

            var linked = (await LinkedDiaryNutrientReader.LoadAsync(db, entries, cancellationToken).ConfigureAwait(false))
                .ToDictionary(link => link.EntryId);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            foreach (var entry in entries)
            {
                var micronutrients = linked.TryGetValue(entry.Id, out var link) ? Per100(link.Food) : new float?[16];
                // The entry's own macros are what the diary shows; the linked food only adds the micronutrients.
                for (var n = 0; n < 4; n++)
                    micronutrients[n] = 0f;
                var slot = Slot(slots, entry.MealType);
                Add(slot, micronutrients, link?.Grams ?? 0m, countUnknown: true);
                if (slot is null)
                    continue;
                slot.Nutrients[(int)PlanNutrient.Calories] += (float)entry.Calories;
                slot.Nutrients[(int)PlanNutrient.Protein] += (float)entry.Protein;
                slot.Nutrients[(int)PlanNutrient.Carbs] += (float)entry.Carbs;
                slot.Nutrients[(int)PlanNutrient.Fats] += (float)entry.Fat;
            }
            var dishes = catalog.Recipes.SelectMany(recipe => new[] { (recipe.MealType, recipe.Name), (recipe.MealType, recipe.NameRu) })
                .ToHashSet();
            var planned = meals.Values.Where(meal => dishes.Contains((meal.MealType, meal.AcceptedSuggestionName ?? string.Empty)))
                .Select(meal => meal.MealType).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return slots.ToDictionary(slot => slot.Key, slot => slot.Value with
            {
                TakesSlot = PlanLoggedMeal.IsWholeMeal(planned.Contains(slot.Key.ToString()), slot.Value.Nutrients[0], plannedCalories(slot.Key))
            });
        }).ConfigureAwait(false);
    }

    private static PlanLoggedMeal? Slot(Dictionary<MealType, PlanLoggedMeal> slots, string name)
    {
        if (!Enum.TryParse<MealType>(name, true, out var slot))
            return null;
        if (!slots.TryGetValue(slot, out var meal))
            slots[slot] = meal = new PlanLoggedMeal(new float[16], new bool[16]);
        return meal;
    }

    private static void Add(PlanLoggedMeal? meal, float?[] per100, decimal grams, bool countUnknown = false)
    {
        if (meal is null)
            return;
        for (var n = 0; n < per100.Length; n++)
        {
            meal.Nutrients[n] += (per100[n] ?? 0f) * (float)grams / 100f;
            meal.Unknown[n] |= per100[n] is null && (grams > 0m || countUnknown);
        }
    }

    // In PlanNutrient order.
    private static float?[] Per100(FoodItem food) =>
    [
        (float?)food.Calories, (float?)food.Protein, (float?)food.Carbs, (float?)food.Fats, (float?)food.Fiber,
        (float?)food.VitaminA, (float?)food.VitaminC, (float?)food.VitaminD, (float?)food.VitaminB6, (float?)food.VitaminB12,
        (float?)food.Folate, (float?)food.Calcium, (float?)food.Iron, (float?)food.Magnesium, (float?)food.Zinc, (float?)food.Potassium
    ];

    private static float?[] Per100(UserFoodItemRecord food) =>
    [
        (float?)food.Calories, (float?)food.Protein, (float?)food.Carbs, (float?)food.Fats, (float?)food.Fiber,
        (float?)food.VitaminA, (float?)food.VitaminC, (float?)food.VitaminD, (float?)food.VitaminB6, (float?)food.VitaminB12,
        (float?)food.Folate, (float?)food.Calcium, (float?)food.Iron, (float?)food.Magnesium, (float?)food.Zinc, (float?)food.Potassium
    ];
}
