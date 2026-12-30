using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Models.Nutrition;
using MuscleCuties.Core.Models.Nutrition.Planning;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Targets;

namespace MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;

/// <summary>
/// Owner-scoped PostgreSQL store for nutrition overview, grouped meals, custom foods, daily consumption, and meal planning.
/// </summary>
public sealed class PostgresNutritionOverviewStore(
    PostgresDbContext db,
    IServerNutritionTargetProjectionStore targetStore,
    PlanFoodIdCache? planFoodIds = null) : IServerNutritionOverviewStore, INutritionOverviewStore
{
    private const long PackageLockSalt = 741093;
    private static readonly MealType[] PlannedSlots = [MealType.Breakfast, MealType.Lunch, MealType.Dinner, MealType.Snack];
    private readonly PlanFoodIdCache _planFoodIds = planFoodIds ?? new PlanFoodIdCache();

    /// <summary>A stable int for a logged meal's GUID, for the DTO fields that still use ints.</summary>
    public static int ToStableLoggedMealIntId(Guid mealId)
    {
        var bytes = mealId.ToByteArray();
        var raw = (BitConverter.ToInt32(bytes, 0) ^ BitConverter.ToInt32(bytes, 4)) & 0x7FFFFFFF;
        return raw > 0 ? raw : 1;
    }

    /// <summary>The same for a custom food.</summary>
    public static int ToStableCustomFoodIntId(Guid customFoodId)
    {
        var bytes = customFoodId.ToByteArray();
        return BitConverter.ToInt32(bytes, 0) ^ BitConverter.ToInt32(bytes, sizeof(int));
    }

    /// <summary>Loads the nutrition overview for the day.</summary>
    public async Task<NutritionOverviewResponse> GetOverviewAsync(
        Guid userId,
        DateOnly date,
        string breakfastPreference,
        CancellationToken cancellationToken = default)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync<NutritionOverviewResponse>(async () =>
        {
            var target = await targetStore.LoadAsync(userId, date, cancellationToken).ConfigureAwait(false);

            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, userId, cancellationToken).ConfigureAwait(false);

            var snapshots = await db.FoodItemEntries.AsNoTracking()
                .Where(x => x.UserId == userId && x.LocalDate == date && !x.IsDeleted)
                .OrderBy(x => x.LoggedAtTimestamp).ThenBy(x => x.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            var meals = await db.LoggedMeals.AsNoTracking()
                .Where(x => x.UserId == userId && x.Date == date)
                .OrderBy(x => x.LoggedAt).ThenBy(x => x.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            var mealIds = meals.Select(x => x.Id).ToArray();
            MealEntryNutrientRow[] allMealEntries;
            if (mealIds.Length == 0)
            {
                allMealEntries = [];
            }
            else
            {
                var catalogEntries = await (from entry in db.LoggedMealEntries.AsNoTracking()
                                            join food in db.CatalogFoodItems.AsNoTracking() on entry.CatalogFoodItemId equals food.Id
                                            where entry.UserId == userId && mealIds.Contains(entry.LoggedMealId)
                                            select new MealEntryNutrientRow(
                                                entry.LoggedMealId,
                                                entry.Grams,
                                                food.Name,
                                                (float?)food.Calories,
                                                (float?)food.Protein,
                                                (float?)food.Carbs,
                                                (float?)food.Fats,
                                                (float?)food.Fiber,
                                                (float?)food.VitaminA,
                                                (float?)food.VitaminC,
                                                (float?)food.VitaminD,
                                                (float?)food.VitaminB6,
                                                (float?)food.VitaminB12,
                                                (float?)food.Folate,
                                                (float?)food.Calcium,
                                                (float?)food.Iron,
                                                (float?)food.Magnesium,
                                                (float?)food.Zinc,
                                                (float?)food.Potassium
                                            )).ToListAsync(cancellationToken).ConfigureAwait(false);

                var userFoodEntries = await (from entry in db.LoggedMealEntries.AsNoTracking()
                                             join food in db.UserFoodItems.AsNoTracking() on new { entry.UserId, entry.UserFoodItemId } equals new { food.UserId, UserFoodItemId = (Guid?)food.Id }
                                             where entry.UserId == userId && mealIds.Contains(entry.LoggedMealId)
                                             select new MealEntryNutrientRow(
                                                 entry.LoggedMealId,
                                                 entry.Grams,
                                                 food.Name,
                                                 (float?)food.Calories,
                                                 (float?)food.Protein,
                                                 (float?)food.Carbs,
                                                 (float?)food.Fats,
                                                 (float?)food.Fiber,
                                                 (float?)food.VitaminA,
                                                 (float?)food.VitaminC,
                                                 (float?)food.VitaminD,
                                                 (float?)food.VitaminB6,
                                                 (float?)food.VitaminB12,
                                                 (float?)food.Folate,
                                                 (float?)food.Calcium,
                                                 (float?)food.Iron,
                                                 (float?)food.Magnesium,
                                                 (float?)food.Zinc,
                                                 (float?)food.Potassium
                                             )).ToListAsync(cancellationToken).ConfigureAwait(false);

                allMealEntries = [.. catalogEntries, .. userFoodEntries];
            }

            var linkedFoods = await LinkedDiaryNutrientReader.LoadAsync(db, snapshots, cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            var linkedIds = linkedFoods.Select(link => link.EntryId).ToHashSet();
            var unlinkedSnapshots = snapshots.Where(snapshot => !linkedIds.Contains(snapshot.Id)).ToList();
            var linkedRows = linkedFoods.Select(link => new MealEntryNutrientRow(
                Guid.Empty, link.Grams, link.Food.Name,
                (float?)link.Food.Calories, (float?)link.Food.Protein, (float?)link.Food.Carbs, (float?)link.Food.Fats,
                (float?)link.Food.Fiber, (float?)link.Food.VitaminA, (float?)link.Food.VitaminC, (float?)link.Food.VitaminD,
                (float?)link.Food.VitaminB6, (float?)link.Food.VitaminB12, (float?)link.Food.Folate, (float?)link.Food.Calcium,
                (float?)link.Food.Iron, (float?)link.Food.Magnesium, (float?)link.Food.Zinc, (float?)link.Food.Potassium)).ToArray();
            var nutrientEntries = allMealEntries.Concat(linkedRows).ToArray();
            var partialEntries = nutrientEntries.Where(HasUnknownNutrient).ToList();

            var snapshotCalories = snapshots.Sum(s => (float)s.Calories);
            var snapshotProtein = snapshots.Sum(s => (float)s.Protein);
            var snapshotCarbs = snapshots.Sum(s => (float)s.Carbs);
            var snapshotFat = snapshots.Sum(s => (float)s.Fat);

            var mealCalories = allMealEntries.Sum(e => Known(e.Calories, e.Grams));
            var mealProtein = allMealEntries.Sum(e => Known(e.Protein, e.Grams));
            var mealCarbs = allMealEntries.Sum(e => Known(e.Carbs, e.Grams));
            var mealFat = allMealEntries.Sum(e => Known(e.Fats, e.Grams));

            var consumed = new NutritionConsumedMacrosDto(
                snapshotCalories + mealCalories,
                snapshotProtein + mealProtein,
                snapshotCarbs + mealCarbs,
                snapshotFat + mealFat);

            var targetMacros = new NutritionTargetMacrosDto(
                target.Calories, target.Protein, target.Carbs, target.Fats);

            var targetBreakdown = new NutritionTargetBreakdownDto(
                target.Source,
                target.StartingEnergyCalories,
                target.GoalAdjustmentCalories,
                target.PhaseAdjustmentCalories,
                target.CalculatedCalories,
                target.SavedRequestedCalories,
                target.Calories,
                target.HasSavedMacroOverride,
                target.SavedRequestDiffersFromShownTarget);

            var mealCards = new List<MealSummaryDto>();

            foreach (var s in snapshots)
            {
                var cal = (float)s.Calories;
                var pro = (float)s.Protein;
                var carb = (float)s.Carbs;
                var fat = (float)s.Fat;
                mealCards.Add(new MealSummaryDto(
                    s.Id,
                    0,
                    s.LoggedAtTimestamp.ToString("h:mm tt", CultureInfo.InvariantCulture),
                    s.MealType,
                    s.Name,
                    $"{cal:N0} kcal",
                    $"{pro:N0}g P · {carb:N0}g C · {fat:N0}g F",
                    string.Empty,
                    string.Empty,
                    cal, pro, carb, fat,
                    BuildMacroBreakdownDtos(cal, pro, carb, fat),
                    []
                ));
            }

            foreach (var meal in meals)
            {
                var items = allMealEntries.Where(e => e.LoggedMealId == meal.Id).ToList();
                var c = items.Sum(i => Known(i.Calories, i.Grams));
                var p = items.Sum(i => Known(i.Protein, i.Grams));
                var cb = items.Sum(i => Known(i.Carbs, i.Grams));
                var f = items.Sum(i => Known(i.Fats, i.Grams));
                var names = items.Select(i => i.Name).Distinct().Take(3).ToList();
                var ingredientSummary = names.Count == 0 ? string.Empty : string.Join(" + ", names);
                var name = string.IsNullOrWhiteSpace(meal.AcceptedSuggestionName)
                    ? (string.IsNullOrWhiteSpace(ingredientSummary) ? "Logged meal" : ingredientSummary)
                    : meal.AcceptedSuggestionName;

                mealCards.Add(new MealSummaryDto(
                    meal.Id,
                    ToStableLoggedMealIntId(meal.Id),
                    meal.LoggedAt.ToString("h:mm tt", CultureInfo.InvariantCulture),
                    meal.MealType,
                    name,
                    $"{c:N0} kcal",
                    $"{p:N0}g P · {cb:N0}g C · {f:N0}g F",
                    string.Empty,
                    string.Empty,
                    c, p, cb, f,
                    BuildMacroBreakdownDtos(c, p, cb, f),
                    [],
                    ingredientSummary
                ));
            }

            var goals = ResolveNutrientGoals(target);
            var micronutrientDtos = MealPlanContractMapper.Labels.Select((def, index) =>
            {
                var amount = def.Name switch
                {
                    "Fiber" => nutrientEntries.Sum(e => Known(e.Fiber, e.Grams)),
                    "Vitamin A" => nutrientEntries.Sum(e => Known(e.VitaminA, e.Grams)),
                    "Vitamin C" => nutrientEntries.Sum(e => Known(e.VitaminC, e.Grams)),
                    "Vitamin D" => nutrientEntries.Sum(e => Known(e.VitaminD, e.Grams)),
                    "Vitamin B6" => nutrientEntries.Sum(e => Known(e.VitaminB6, e.Grams)),
                    "Vitamin B12" => nutrientEntries.Sum(e => Known(e.VitaminB12, e.Grams)),
                    "Folate" => nutrientEntries.Sum(e => Known(e.Folate, e.Grams)),
                    "Calcium" => nutrientEntries.Sum(e => Known(e.Calcium, e.Grams)),
                    "Iron" => nutrientEntries.Sum(e => Known(e.Iron, e.Grams)),
                    "Magnesium" => nutrientEntries.Sum(e => Known(e.Magnesium, e.Grams)),
                    "Zinc" => nutrientEntries.Sum(e => Known(e.Zinc, e.Grams)),
                    "Potassium" => nutrientEntries.Sum(e => Known(e.Potassium, e.Grams)),
                    _ => 0f
                };
                return new DailyMicronutrientDto(def.Group, def.Name, def.Unit, amount, goals[index]);
            }).ToList();

            // Truthful coverage: catalog/user-food meal entries carry nutrient joins; independent
            // food snapshots contribute macros only. Name the uncovered items instead of letting a
            // zero-filled join imply a measured zero.
            var uncoveredItemNames = unlinkedSnapshots
                .Select(snapshot => snapshot.Name)
                .Concat(partialEntries.Select(row => row.Name))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .ToArray();
            var uncoveredCount = unlinkedSnapshots.Count + partialEntries.Count;
            var coveredCount = nutrientEntries.Length - partialEntries.Count;
            var coverageStatus = MicronutrientCoverageRule.Classify(coveredCount, uncoveredCount);
            var coverage = new MicronutrientCoverageDto(
                coverageStatus.ToString(),
                coveredCount,
                uncoveredCount,
                uncoveredItemNames,
                [.. MealPlanContractMapper.Labels.Select(def => def.Name)
                    .Where(name => linkedFoods.Any(link => link.Estimated.Contains(name)))]);

            var (focusTitle, focusCopy) = GetPhaseFocus(target.Phase);

            return new NutritionOverviewResponse(
                targetMacros,
                consumed,
                target.Phase.ToString(),
                target.Phase.ToString(),
                focusTitle,
                focusCopy,
                mealCards,
                micronutrientDtos,
                breakfastPreference,
                target.AvailabilityCode,
                target.Source,
                targetBreakdown,
                coverage,
                target.DietaryTags
            );
        }).ConfigureAwait(false);
    }

    /// <summary>Logs a meal for the day. A repeated request id stores nothing new.</summary>
    public async Task LogMealAsync(
        Guid userId,
        LogMealRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await InsertMealAsync(userId, request, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (request.RequestId is not null &&
            exception.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Two copies of one request ran at the same time. The other one stored the meal, or the id is not hers.
            if (!await MealExistsAsync(userId, request.RequestId.Value, cancellationToken).ConfigureAwait(false))
                throw;
        }
    }

    /// <summary>Removes one logged meal with everything in it.</summary>
    public async Task DeleteMealAsync(Guid userId, Guid requestId, CancellationToken cancellationToken = default)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, userId, cancellationToken).ConfigureAwait(false);
            // The meal's foods go with it: logged_meal_entries cascades from logged_meals.
            await db.LoggedMeals.Where(meal => meal.UserId == userId && meal.Id == requestId)
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private async Task<bool> MealExistsAsync(Guid userId, Guid mealId, CancellationToken cancellationToken) =>
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, userId, cancellationToken).ConfigureAwait(false);
            var exists = await db.LoggedMeals.AnyAsync(meal => meal.UserId == userId && meal.Id == mealId, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return exists;
        }).ConfigureAwait(false);

    private async Task InsertMealAsync(Guid userId, LogMealRequest request, CancellationToken cancellationToken)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, userId, cancellationToken).ConfigureAwait(false);

            if (request.RequestId is { } requestId && await db.LoggedMeals
                    .AnyAsync(existing => existing.UserId == userId && existing.Id == requestId, cancellationToken)
                    .ConfigureAwait(false))
                return;

            var nowUtc = DateTime.UtcNow;
            var loggedAtUtc = DateTime.SpecifyKind(
                request.Date.ToDateTime(TimeOnly.FromTimeSpan(request.MealTime)),
                DateTimeKind.Utc);

            var meal = new LoggedMealRecord
            {
                Id = request.RequestId ?? Guid.CreateVersion7(),
                UserId = userId,
                Date = request.Date,
                LoggedAt = loggedAtUtc,
                MealType = request.MealType,
                AcceptedSuggestionName = request.AcceptedSuggestionName,
                AcceptedSuggestionPhase = request.AcceptedSuggestionPhase,
                CreatedAt = nowUtc
            };
            db.LoggedMeals.Add(meal);

            var entries = await ResolveMealEntriesAsync(userId, meal.Id, request.Ingredients, nowUtc, cancellationToken)
                .ConfigureAwait(false);
            db.LoggedMealEntries.AddRange(entries);

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Updates a logged meal.</summary>
    public async Task UpdateMealAsync(
        Guid userId,
        UpdateMealRequest request,
        CancellationToken cancellationToken = default)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, userId, cancellationToken).ConfigureAwait(false);

            var userMeals = await db.LoggedMeals
                .Where(m => m.UserId == userId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var meal = userMeals.FirstOrDefault(m => ToStableLoggedMealIntId(m.Id) == request.MealId)
                       ?? throw new InvalidOperationException("Logged meal not found for the authenticated user.");

            meal.Date = request.Date;
            meal.MealType = request.MealType;
            meal.LoggedAt = DateTime.SpecifyKind(
                request.Date.ToDateTime(TimeOnly.FromTimeSpan(request.MealTime)),
                DateTimeKind.Utc);

            var existingEntries = await db.LoggedMealEntries
                .Where(e => e.UserId == userId && e.LoggedMealId == meal.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            db.LoggedMealEntries.RemoveRange(existingEntries);

            var replacementEntries = await ResolveMealEntriesAsync(
                    userId, meal.Id, request.Ingredients, DateTime.UtcNow, cancellationToken)
                .ConfigureAwait(false);
            db.LoggedMealEntries.AddRange(replacementEntries);

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>The ingredient inputs of a logged meal.</summary>
    public async Task<IReadOnlyList<MealIngredientInputDto>> GetMealIngredientsAsync(
        Guid userId,
        int mealId,
        CancellationToken cancellationToken = default)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync<IReadOnlyList<MealIngredientInputDto>>(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, userId, cancellationToken).ConfigureAwait(false);

            var userMeals = await db.LoggedMeals.AsNoTracking()
                .Where(m => m.UserId == userId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var meal = userMeals.FirstOrDefault(m => ToStableLoggedMealIntId(m.Id) == mealId);
            if (meal is null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return [];
            }

            var catalogRows = await (from entry in db.LoggedMealEntries.AsNoTracking()
                                     join food in db.CatalogFoodItems.AsNoTracking() on entry.CatalogFoodItemId equals food.Id
                                     where entry.UserId == userId && entry.LoggedMealId == meal.Id
                                     select new MealIngredientInputDto(
                                         food.Id,
                                         food.Name,
                                         (float)entry.Grams,
                                         (float)entry.Grams,
                                         "g",
                                         (float)(food.Calories ?? 0m),
                                         (float)(food.Protein ?? 0m),
                                         (float)(food.Carbs ?? 0m),
                                         (float)(food.Fats ?? 0m),
                                         food.DataType ?? "Catalog"
                                     )).ToListAsync(cancellationToken).ConfigureAwait(false);

            var customRows = await (from entry in db.LoggedMealEntries.AsNoTracking()
                                    join food in db.UserFoodItems.AsNoTracking() on new { entry.UserId, entry.UserFoodItemId } equals new { food.UserId, UserFoodItemId = (Guid?)food.Id }
                                    where entry.UserId == userId && entry.LoggedMealId == meal.Id
                                    select new
                                    {
                                        Food = food,
                                        entry.Grams
                                    }).ToListAsync(cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            var customDtos = customRows.Select(row => new MealIngredientInputDto(
                ToStableCustomFoodIntId(row.Food.Id),
                row.Food.Name,
                (float)row.Grams,
                (float)row.Grams,
                "g",
                (float)(row.Food.Calories ?? 0m),
                (float)(row.Food.Protein ?? 0m),
                (float)(row.Food.Carbs ?? 0m),
                (float)(row.Food.Fats ?? 0m),
                "Custom"));

            return catalogRows.Concat(customDtos).ToList();
        }).ConfigureAwait(false);
    }

    /// <summary>Creates a custom food.</summary>
    public async Task<CustomFoodResultDto> CreateCustomFoodAsync(
        Guid userId,
        CreateCustomFoodRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!CustomFoodCreationRule.TryCreate(
                request.Name,
                request.ServingAmount,
                request.ServingUnit,
                request.Calories,
                request.Protein,
                request.Carbs,
                request.Fats,
                out var validated,
                out var error,
                request.IsLabelData))
        {
            throw new ArgumentException(error);
        }

        if (!CustomFoodCreationRule.TryNormalizeMicronutrients(
                request.IronMilligrams,
                request.VitaminB12Micrograms,
                request.VitaminDMicrograms,
                request.CalciumMilligrams,
                validated.ServingGrams,
                out var micronutrients))
            throw new ArgumentException("Micronutrients are outside the supported range.", nameof(request));

        var barcode = request.GtinUpc is null ? null : Barcode.Create(request.GtinUpc);
        if (barcode is { IsValid: false })
            throw new ArgumentException("The barcode is not valid.", nameof(request));

        return await db.Database.CreateExecutionStrategy().ExecuteAsync<CustomFoodResultDto>(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, userId, cancellationToken).ConfigureAwait(false);

            var nowUtc = DateTime.UtcNow;
            if (barcode is not null)
            {
                // One package is one food: scanning it again never adds a second copy.
                // Without the lock two requests at once would both find nothing and store it twice.
                var codes = barcode.GetExactLookupValues().ToArray();
                await LockPackageAsync(userId, barcode, cancellationToken).ConfigureAwait(false);
                var known = await db.UserFoodItems.AsNoTracking()
                    .Where(food => food.UserId == userId && food.DataType != GeneratedMealSnapshotMetadata.DataType &&
                                   food.GtinUpc != null && codes.Contains(food.GtinUpc) &&
                                   food.Calories != null && food.Protein != null && food.Carbs != null && food.Fats != null &&
                                   food.ServingSize != null && food.ServingSizeUnit != null)
                    .OrderBy(food => food.CreatedAt)
                    .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                if (known is not null)
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return ToCustomFoodResult(known);
                }
            }

            var scanned = barcode is not null;
            var record = new UserFoodItemRecord
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                Name = validated.Name,
                Calories = PerHundredGrams((decimal)validated.CaloriesPer100Grams, scanned),
                Protein = PerHundredGrams((decimal)validated.ProteinPer100Grams, scanned),
                Carbs = PerHundredGrams((decimal)validated.CarbsPer100Grams, scanned),
                Fats = PerHundredGrams((decimal)validated.FatsPer100Grams, scanned),
                BrandOwner = string.IsNullOrWhiteSpace(request.CompanySource) ? null : request.CompanySource.Trim(),
                Iron = PerHundredGrams(micronutrients.IronMilligramsPer100Grams, scanned),
                VitaminB12 = PerHundredGrams(micronutrients.VitaminB12MicrogramsPer100Grams, scanned),
                VitaminD = PerHundredGrams(micronutrients.VitaminDMicrogramsPer100Grams, scanned),
                Calcium = PerHundredGrams(micronutrients.CalciumMilligramsPer100Grams, scanned),
                Fiber = LabelNutrient(request.FiberGrams, validated.ServingGrams, scanned),
                VitaminC = LabelNutrient(request.VitaminCMilligrams, validated.ServingGrams, scanned),
                VitaminA = LabelNutrient(request.VitaminAMicrograms, validated.ServingGrams, scanned),
                VitaminB6 = LabelNutrient(request.VitaminB6Milligrams, validated.ServingGrams, scanned),
                Folate = LabelNutrient(request.FolateMicrograms, validated.ServingGrams, scanned),
                Magnesium = LabelNutrient(request.MagnesiumMilligrams, validated.ServingGrams, scanned),
                Zinc = LabelNutrient(request.ZincMilligrams, validated.ServingGrams, scanned),
                Potassium = LabelNutrient(request.PotassiumMilligrams, validated.ServingGrams, scanned),
                DataType = request.IsLabelData ? FoodCatalogProvenanceRule.OpenFoodFactsDataType : "Custom",
                GtinUpc = barcode?.NormalizedValue,
                ServingSize = (decimal)validated.ServingAmount,
                ServingSizeUnit = validated.ServingUnit,
                CreatedAt = nowUtc,
                UpdatedAt = nowUtc
            };
            db.UserFoodItems.Add(record);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            // IsShared from a client is ignored: in 1.0 a custom food is its owner's alone.
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return ToCustomFoodResult(record);
        }).ConfigureAwait(false);
    }

    /// <summary>Lets one request at a time store a package for this person, until its transaction ends. A UPC and its EAN form
    /// differ only in leading zeros and share the lock.</summary>
    private Task<int> LockPackageAsync(Guid userId, Barcode barcode, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"{userId:D}:{barcode.NormalizedValue.TrimStart('0')}"}, {PackageLockSalt}))",
            cancellationToken);

    /// <summary>A stored personal food as the client receives it.</summary>
    private static CustomFoodResultDto ToCustomFoodResult(UserFoodItemRecord record)
    {
        var numericId = ToStableCustomFoodIntId(record.Id);
        var cals = (float)record.Calories!.Value;
        var pro = (float)record.Protein!.Value;
        var carbs = (float)record.Carbs!.Value;
        var fats = (float)record.Fats!.Value;
        return new CustomFoodResultDto(
            numericId,
            record.Name,
            cals,
            pro,
            carbs,
            fats,
            record.BrandOwner ?? "Custom food",
            (float)record.ServingSize!.Value,
            record.ServingSizeUnit!,
            null,
            $"{cals:N0} kcal · P {pro:N1}g · C {carbs:N1}g · F {fats:N1}g per 100g");
    }

    private static decimal? LabelNutrient(float? value, float servingGrams, bool round) =>
        CustomFoodCreationRule.TryNormalizeOptionalMicronutrient(value, servingGrams, out var perHundredGrams)
            ? PerHundredGrams(perHundredGrams, round)
            : throw new ArgumentException("Micronutrients are outside the supported range.", nameof(value));

    // A label value went through "per serving" and back, so the noise of that conversion is cut off.
    private static decimal? PerHundredGrams(decimal? value, bool round) =>
        value is { } amount && round ? Math.Round(amount, 3) : value;

    /// <summary>The entries a meal is made of.</summary>
    private async Task<List<LoggedMealEntryRecord>> ResolveMealEntriesAsync(
        Guid userId,
        Guid loggedMealId,
        IReadOnlyList<MealIngredientInputDto> ingredients,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (ingredients.Count == 0)
            return [];

        var userCustomFoods = await db.UserFoodItems
            .Where(f => f.UserId == userId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var wantedIds = ingredients.Where(i => i.FoodItemId > 0).Select(i => i.FoodItemId).Distinct().ToArray();
        var wantedNames = ingredients.Where(i => i.FoodItemId <= 0 || wantedIds.Length == 0).Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var catalogFoods = wantedIds.Length == 0 && wantedNames.Length == 0
            ? new List<FoodItem>()
            : await db.CatalogFoodItems.AsNoTracking()
                .Where(f => wantedIds.Contains(f.Id) || wantedNames.Contains(f.Name))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

        var entries = new List<LoggedMealEntryRecord>(ingredients.Count);
        foreach (var ingredient in ingredients)
        {
            // Unlinked generated ingredients carry their own nutrient snapshot, not a catalog identity.
            var isNutrientSnapshot = ingredient.FoodItemId == 0;
            var matchedCustom = isNutrientSnapshot ? null : userCustomFoods.FirstOrDefault(f => ToStableCustomFoodIntId(f.Id) == ingredient.FoodItemId);
            if (matchedCustom is not null)
            {
                entries.Add(new LoggedMealEntryRecord
                {
                    Id = Guid.CreateVersion7(),
                    UserId = userId,
                    LoggedMealId = loggedMealId,
                    UserFoodItemId = matchedCustom.Id,
                    Grams = (decimal)ingredient.Grams
                });
                continue;
            }

            var matchedCatalog = isNutrientSnapshot ? null :
                catalogFoods.FirstOrDefault(f => f.Id == ingredient.FoodItemId)
                ?? catalogFoods.FirstOrDefault(f => string.Equals(f.Name, ingredient.Name, StringComparison.OrdinalIgnoreCase));
            if (matchedCatalog is not null)
            {
                entries.Add(new LoggedMealEntryRecord
                {
                    Id = Guid.CreateVersion7(),
                    UserId = userId,
                    LoggedMealId = loggedMealId,
                    CatalogFoodItemId = matchedCatalog.Id,
                    Grams = (decimal)ingredient.Grams
                });
                continue;
            }

            var matchedCustomByName = userCustomFoods.FirstOrDefault(f =>
                string.Equals(f.Name, ingredient.Name, StringComparison.OrdinalIgnoreCase) &&
                (isNutrientSnapshot
                    ? f.DataType == GeneratedMealSnapshotMetadata.DataType && MatchesNutrientSnapshot(f, ingredient)
                    : f.DataType != GeneratedMealSnapshotMetadata.DataType));
            if (matchedCustomByName is null)
            {
                matchedCustomByName = new UserFoodItemRecord
                {
                    Id = Guid.CreateVersion7(),
                    UserId = userId,
                    Name = string.IsNullOrWhiteSpace(ingredient.Name) ? "Meal ingredient" : ingredient.Name.Trim(),
                    Calories = (decimal)Math.Max(0f, ingredient.Calories),
                    Protein = (decimal)Math.Max(0f, ingredient.Protein),
                    Carbs = (decimal)Math.Max(0f, ingredient.Carbs),
                    Fats = (decimal)Math.Max(0f, ingredient.Fats),
                    DataType = isNutrientSnapshot ? GeneratedMealSnapshotMetadata.DataType : "Custom",
                    ServingSize = 100m,
                    ServingSizeUnit = "g",
                    CreatedAt = nowUtc,
                    UpdatedAt = nowUtc
                };
                db.UserFoodItems.Add(matchedCustomByName);
                userCustomFoods.Add(matchedCustomByName);
            }

            entries.Add(new LoggedMealEntryRecord
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                LoggedMealId = loggedMealId,
                UserFoodItemId = matchedCustomByName.Id,
                Grams = (decimal)ingredient.Grams
            });
        }

        return entries;
    }

    /// <summary>True when the ingredient matches the food's stored nutrients.</summary>
    private static bool MatchesNutrientSnapshot(UserFoodItemRecord food, MealIngredientInputDto ingredient) =>
        food.Calories == (decimal)ingredient.Calories && food.Protein == (decimal)ingredient.Protein &&
        food.Carbs == (decimal)ingredient.Carbs && food.Fats == (decimal)ingredient.Fats;

    /// <summary>The plan's macro targets for the profile.</summary>
    public async Task<NutritionTargetMacrosDto> GetPlanTargetsAsync(
        Guid userId,
        string breakfastPreference,
        CancellationToken cancellationToken = default)
    {
        var target = await targetStore.LoadAsync(userId, DateOnly.FromDateTime(DateTime.UtcNow), cancellationToken).ConfigureAwait(false);
        return new NutritionTargetMacrosDto(target.Calories, target.Protein, target.Carbs, target.Fats);
    }

    /// <summary>
    /// The day's meal plan, computed on the server from the catalog with no network call. Once she has eaten something the
    /// open slots are fitted around it; the dishes she chose are kept as long as they belong to the same first plan.
    /// </summary>
    public async Task<IReadOnlyList<DayMealPlanItemDto>> GetDayMealPlanAsync(
        Guid userId,
        DateOnly date,
        string breakfastPreference,
        DayPlanScreenDto? screen = null,
        CancellationToken cancellationToken = default)
    {
        var inputs = await LoadPlanInputsAsync(userId, date, breakfastPreference, cancellationToken).ConfigureAwait(false);
        if (!inputs.DietReadable)
            return UnreadableDietItems(inputs);
        var catalog = MealPlanCatalog.Embedded;
        var logged = await LoggedSlotNutrientReader.LoadAsync(db, userId, date, catalog, inputs.CaloriesOf, cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<DayMealPlanItemDto> Items(DayPlanResult plan) => MealPlanContractMapper.ToDayItems(plan, catalog, inputs.Goals,
            inputs.Calories, inputs.Protein, inputs.Carbs, inputs.Fats, inputs.Style, inputs.FoodItemIdOf);

        var first = DayMealPlanner.Plan(catalog, inputs.Request(PlannedSlots));
        var firstItems = Items(first);
        var firstDishes = firstItems.ToDictionary(item => item.MealType, MealPlanContractMapper.DishKey);
        var known = screen is not null && firstDishes.All(dish => screen.FirstDishes.GetValueOrDefault(dish.Key) == dish.Value) ? screen : null;
        var refused = (known?.Refused ?? new Dictionary<string, IReadOnlyList<string>>())
            .Where(item => Enum.TryParse<MealType>(item.Key, true, out _))
            .GroupBy(item => Enum.Parse<MealType>(item.Key, true))
            .ToDictionary(group => group.Key, group => (IReadOnlySet<string>)group.SelectMany(item => item.Value).ToHashSet(StringComparer.Ordinal));
        var plan = DayMealPlanner.Adapt(catalog, inputs.Request(PlannedSlots) with { ExcludedRecipeIds = refused }, first,
            DayMealRefreshRequest.Meals(known?.Picked, catalog, inputs.KnownFoodItemIdOf),
            DayMealRefreshRequest.Meals(known?.Shown, catalog, inputs.KnownFoodItemIdOf), logged);

        return (ReferenceEquals(plan, first) ? firstItems : Items(plan)).Select(item =>
        {
            var answer = item with { FirstDish = firstDishes[item.MealType] };
            if (!logged.TryGetValue(Enum.Parse<MealType>(item.MealType), out var eaten))
                return answer;
            answer = answer with { Logged = MealPlanContractMapper.ToLogged(eaten, inputs.Goals) };
            // What she ate may not be the planned dish, so a slot that was eaten carries no suggestion.
            return eaten.TakesSlot ? answer with { IsAlreadyLogged = true, Suggestion = null, ErrorMessage = string.Empty } : answer;
        }).ToList();
    }

    /// <summary>
    /// Replaces one planned dish with a different one; every other meal keeps its dish and grams. A client that says what is
    /// on its screen gets a dish that fits that day; an older client gets one that fits the first plan of the day.
    /// </summary>
    public async Task<DayMealPlanItemDto> RefreshDayMealAsync(
        Guid userId,
        DayMealPlanItemDto item,
        DateOnly date,
        string breakfastPreference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var inputs = await LoadPlanInputsAsync(userId, date, breakfastPreference, cancellationToken).ConfigureAwait(false);
        if (!inputs.DietReadable || !Enum.TryParse<MealType>(item.MealType, true, out var slot))
            return item;

        var catalog = MealPlanCatalog.Embedded;
        // The diary knows what she ate; the request only knows what the plan had there.
        // Whatever this slot already holds, she asked for a dish next to it.
        var logged = (await LoggedSlotNutrientReader.LoadAsync(db, userId, date, catalog, inputs.CaloriesOf, cancellationToken).ConfigureAwait(false))
            .ToDictionary(meal => meal.Key, meal => meal.Key == slot ? meal.Value with { TakesSlot = false } : meal.Value);
        var refused = DayMealRefreshRequest.Refused(item, catalog).ToList();
        var locked = DayMealRefreshRequest.OnScreen(item, slot, catalog, inputs.KnownFoodItemIdOf);
        if (item.RefusedRecipeIds is null ||
            PlannedSlots.Any(other => other != slot && !locked.ContainsKey(other) && !(logged.TryGetValue(other, out var eaten) && eaten.TakesSlot)))
        {
            var baseline = DayMealPlanner.Plan(catalog, inputs.Request(PlannedSlots));
            foreach (var meal in baseline.Meals.Where(meal => meal.MealType != slot))
                locked.TryAdd(meal.MealType, PlanLockedMeal.From(meal));
            if (item.RefusedRecipeIds is null && baseline.Meals.FirstOrDefault(meal => meal.MealType == slot) is { } current)
                refused.Insert(0, current.Recipe.Id);
        }

        // When every dish was refused the choice starts over: first without the dish on screen, then with every dish.
        DayPlanResult? plan = null;
        foreach (var excluded in new[] { refused, refused.TakeLast(1), [] })
        {
            cancellationToken.ThrowIfCancellationRequested();
            plan = DayMealPlanner.Replace(catalog, inputs.Request([slot]) with
            {
                Locked = locked,
                ExcludedRecipeIds = new Dictionary<MealType, IReadOnlySet<string>>
                    { [slot] = excluded.ToHashSet(StringComparer.Ordinal) }
            }, slot, logged);
            if (plan.Meals.Any(meal => meal.MealType == slot))
                break;
        }

        return MealPlanContractMapper.ToDayItems(plan!, catalog, inputs.Goals, inputs.Calories, inputs.Protein,
                inputs.Carbs, inputs.Fats, inputs.Style, inputs.FoodItemIdOf)
            .Single(day => day.MealType == slot.ToString());
    }

    /// <summary>Three dishes for a slot, sized to what is left of the day after what she has logged.</summary>
    public async Task<IReadOnlyList<MealSuggestionDto>> GetMealSuggestionsAsync(
        Guid userId,
        string mealType,
        string breakfastPreference,
        IReadOnlySet<string>? exclude = null,
        DateOnly? date = null,
        CancellationToken cancellationToken = default)
    {
        var day = date ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var inputs = await LoadPlanInputsAsync(userId, day, breakfastPreference, cancellationToken).ConfigureAwait(false);
        if (!inputs.DietReadable || !Enum.TryParse<MealType>(mealType, true, out var slot))
            return [];

        var catalog = MealPlanCatalog.Embedded;
        var overview = await GetOverviewAsync(userId, day, breakfastPreference, cancellationToken).ConfigureAwait(false);
        var loggedSlots = overview.Meals
            .Select(meal => Enum.TryParse<MealType>(meal.MealType, true, out var parsed) ? parsed : (MealType?)null)
            .OfType<MealType>()
            .ToHashSet();
        var shares = MealDistributionRule.GetShares(inputs.Style);
        var unlogged = PlannedSlots.Where(s => s == slot || !loggedSlots.Contains(s)).ToArray();
        var shareOf = (MealType s) => s switch
        {
            MealType.Breakfast => shares.Breakfast,
            MealType.Lunch => shares.Lunch,
            MealType.Dinner => shares.Dinner,
            _ => shares.Snack
        };
        var fraction = shareOf(slot) / Math.Max(unlogged.Sum(shareOf), 0.0001f);

        var consumed = overview.Consumed;
        var remaining = (float value) => Math.Max(0f, value) * fraction;
        var remainingGoals = new float[PlanNutrientGoals.TrackedCount];
        for (var i = 0; i < remainingGoals.Length; i++)
        {
            var name = MealPlanContractMapper.Labels[i].Name;
            var eaten = overview.Micronutrients.FirstOrDefault(m => m.Name == name)?.Amount ?? 0f;
            remainingGoals[i] = remaining(inputs.Goals[i] - eaten);
        }
        var excludedIds = catalog.Recipes
            .Where(recipe => exclude is not null && (exclude.Contains(recipe.Id) || exclude.Contains(recipe.Name)))
            .Select(recipe => recipe.Id)
            .ToHashSet(StringComparer.Ordinal);
        var request = inputs.Request([slot]) with
        {
            Calories = remaining(overview.Targets.Calories - consumed.Calories),
            Protein = remaining(overview.Targets.Protein - consumed.Protein),
            Carbs = remaining(overview.Targets.Carbs - consumed.Carbs),
            Fats = remaining(overview.Targets.Fats - consumed.Fats),
            NutrientGoals = remainingGoals,
            ExcludedRecipeIds = new Dictionary<MealType, IReadOnlySet<string>> { [slot] = excludedIds }
        };
        var dishes = DayMealPlanner.RankSlot(catalog, request, slot, 3);
        if (dishes.Count == 0 && excludedIds.Count > 0)
            // Every dish was offered already, so the list starts over.
            dishes = DayMealPlanner.RankSlot(catalog, request with { ExcludedRecipeIds = null }, slot, 3);
        return MealPlanContractMapper.ToSuggestions(dishes, catalog, inputs.Goals, inputs.FoodItemIdOf);
    }

    /// <summary>Loads the nutrition overview, ignoring the user because the store is already scoped.</summary>
    public Task<NutritionOverviewResponse> GetOverviewAsync(
        NutritionOverviewRequest request,
        CancellationToken cancellationToken = default) =>
        GetOverviewAsync(Guid.Empty, request.Date, request.BreakfastPreference, cancellationToken);

    /// <summary>The plan's macro targets for the scoped profile.</summary>
    public Task<NutritionTargetMacrosDto> GetPlanTargetsAsync(
        string breakfastPreference,
        CancellationToken cancellationToken = default) =>
        GetPlanTargetsAsync(Guid.Empty, breakfastPreference, cancellationToken);

    /// <summary>Logs a meal through the scoped store.</summary>
    public Task LogMealAsync(LogMealRequest request, CancellationToken cancellationToken = default) =>
        LogMealAsync(Guid.Empty, request, cancellationToken);

    /// <summary>Removes a logged meal through the scoped store.</summary>
    public Task DeleteMealAsync(Guid requestId, CancellationToken cancellationToken = default) =>
        DeleteMealAsync(Guid.Empty, requestId, cancellationToken);

    /// <summary>Updates a logged meal through the scoped store.</summary>
    public Task UpdateMealAsync(UpdateMealRequest request, CancellationToken cancellationToken = default) =>
        UpdateMealAsync(Guid.Empty, request, cancellationToken);

    /// <summary>The ingredient inputs of a meal.</summary>
    public Task<IReadOnlyList<MealIngredientInputDto>> GetMealIngredientsAsync(
        int mealId,
        CancellationToken cancellationToken = default) =>
        GetMealIngredientsAsync(Guid.Empty, mealId, cancellationToken);

    /// <summary>Creates a custom food through the scoped store.</summary>
    public Task<CustomFoodResultDto> CreateCustomFoodAsync(
        CreateCustomFoodRequest request,
        CancellationToken cancellationToken = default) =>
        CreateCustomFoodAsync(Guid.Empty, request, cancellationToken);

    /// <summary>The meal suggestions for the scoped day.</summary>
    public Task<IReadOnlyList<MealSuggestionDto>> GetMealSuggestionsAsync(
        string mealType,
        string breakfastPreference,
        IReadOnlySet<string>? excludeConceptNames,
        CancellationToken cancellationToken = default) =>
        GetMealSuggestionsAsync(Guid.Empty, mealType, breakfastPreference, excludeConceptNames, null, cancellationToken);

    /// <summary>The day's meal plan.</summary>
    public Task<IReadOnlyList<DayMealPlanItemDto>> GetDayMealPlanAsync(
        string breakfastPreference,
        CancellationToken cancellationToken = default) =>
        GetDayMealPlanAsync(Guid.Empty, DateOnly.FromDateTime(DateTime.UtcNow), breakfastPreference, null, cancellationToken);

    /// <summary>Regenerates one planned meal.</summary>
    public Task<DayMealPlanItemDto> RefreshDayMealAsync(
        DayMealPlanItemDto item,
        string breakfastPreference,
        CancellationToken cancellationToken = default) =>
        RefreshDayMealAsync(Guid.Empty, item, DateOnly.FromDateTime(DateTime.UtcNow), breakfastPreference, cancellationToken);

    /// <summary>Ensures the reference rows the overview reads are present.</summary>
    public Task EnsureReferenceDataReadyAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>Everything a planning call reads from storage: the targets, the diet, the goals and the food ids.</summary>
    private async Task<PlanInputs> LoadPlanInputsAsync(
        Guid userId,
        DateOnly date,
        string breakfastPreference,
        CancellationToken cancellationToken)
    {
        var target = await targetStore.LoadAsync(userId, date, cancellationToken).ConfigureAwait(false);
        var catalog = MealPlanCatalog.Embedded;
        var dietReadable = DietaryTagParser.TryParse(target.DietaryTags, out var diet);
        var idBySeedCode = await _planFoodIds.GetAsync(db, catalog.Foods.Select(f => f.SeedCode).ToArray(), cancellationToken)
            .ConfigureAwait(false);
        var available = catalog.Foods.Where(f => idBySeedCode.ContainsKey(f.SeedCode)).Select(f => f.Slug)
            .ToHashSet(StringComparer.Ordinal);
        var style = string.Equals(breakfastPreference, nameof(BreakfastPreference.Sweet), StringComparison.OrdinalIgnoreCase)
            ? BreakfastPreference.Sweet
            : BreakfastPreference.Savoury;
        return new PlanInputs(
            date,
            BitConverter.ToUInt64(userId.ToByteArray(), 0),
            target.Calories,
            target.Protein,
            target.Carbs,
            target.Fats,
            ResolveNutrientGoals(target),
            diet,
            dietReadable,
            style,
            available,
            idBySeedCode);
    }

    /// <summary>Her own nutrient goals; fibre she has not set follows the calculated calories, as settings show it.</summary>
    private static float[] ResolveNutrientGoals(ServerNutritionTargetProjection target) =>
        PlanNutrientGoals.Resolve(target.SavedGoals, target.CalculatedCalories is > 0f and var calories
            ? ProfileNutritionTargetsRule.FiberTarget(calories, target.Phase)
            : null);

    private static IReadOnlyList<DayMealPlanItemDto> UnreadableDietItems(PlanInputs inputs) =>
        PlannedSlots.Select(slot => new DayMealPlanItemDto(
            slot.ToString(), 0f, 0f, 0f, 0f, inputs.Calories, false, null,
            "Dietary preferences could not be read, so no plan is shown.")).ToList();

    /// <summary>The planning inputs for one day, read once per request.</summary>
    private sealed record PlanInputs(
        DateOnly Date,
        ulong Seed,
        float Calories,
        float Protein,
        float Carbs,
        float Fats,
        float[] Goals,
        IReadOnlySet<DietaryTag> Diet,
        bool DietReadable,
        BreakfastPreference Style,
        IReadOnlySet<string> AvailableFoods,
        IReadOnlyDictionary<string, int> IdBySeedCode)
    {
        public DayPlanRequest Request(IReadOnlyCollection<MealType> slots) => new(
            Date, Seed, Calories, Protein, Carbs, Fats, Goals, Diet, Style, slots, null, null, AvailableFoods);

        /// <summary>The calories planned for a slot.</summary>
        public float CaloriesOf(MealType slot)
        {
            var shares = MealDistributionRule.GetShares(Style);
            return Calories * slot switch
            {
                MealType.Breakfast => shares.Breakfast,
                MealType.Lunch => shares.Lunch,
                MealType.Dinner => shares.Dinner,
                _ => shares.Snack
            };
        }

        public int FoodItemIdOf(PlanFood food) => IdBySeedCode[food.SeedCode];

        public int? KnownFoodItemIdOf(PlanFood food) => IdBySeedCode.TryGetValue(food.SeedCode, out var id) ? id : null;
    }

    /// <summary>The macro breakdown of a day, computed from its entries so the parts always sum to the totals shown.</summary>
    private static IReadOnlyList<MacroBreakdownItemDto> BuildMacroBreakdownDtos(float cals, float p, float c, float f)
    {
        var totalCals = cals <= 0 ? 1f : cals;
        var pCals = p * 4f;
        var cCals = c * 4f;
        var fCals = f * 9f;

        return
        [
            new MacroBreakdownItemDto("Protein", p, pCals, Math.Clamp(pCals / totalCals, 0f, 1f)),
            new MacroBreakdownItemDto("Carbs", c, cCals, Math.Clamp(cCals / totalCals, 0f, 1f)),
            new MacroBreakdownItemDto("Fats", f, fCals, Math.Clamp(fCals / totalCals, 0f, 1f))
        ];
    }

    /// <summary>The focus heading and copy shown for the cycle phase.</summary>
    private static (string title, string copy) GetPhaseFocus(CyclePhase phase) => phase switch
    {
        CyclePhase.Menstrual => ("Iron + comfort", "Iron, warm carbs, easy protein."),
        CyclePhase.Follicular => ("Fuel base", "Clean carbs, lean protein."),
        CyclePhase.Ovulatory => ("Peak plate", "Hydrate, balance, push."),
        CyclePhase.Luteal => ("Steady cravings", "Fiber, magnesium, steady carbs."),
        _ => ("Nutrition focus", "Balanced nutrition guidance.")
    };

    /// <summary>One food's contribution to a meal, read once so the macro breakdown sums real rows.</summary>
    private sealed record MealEntryNutrientRow(
        Guid LoggedMealId,
        decimal Grams,
        string Name,
        float? Calories,
        float? Protein,
        float? Carbs,
        float? Fats,
        float? Fiber,
        float? VitaminA,
        float? VitaminC,
        float? VitaminD,
        float? VitaminB6,
        float? VitaminB12,
        float? Folate,
        float? Calcium,
        float? Iron,
        float? Magnesium,
        float? Zinc,
        float? Potassium);

    /// <summary>A nutrient's amount for the grams eaten; an unknown value (null) contributes nothing and is reported as partial coverage.</summary>
    private static float Known(float? per100g, decimal grams) => per100g is { } v ? v * (float)grams / 100f : 0f;

    /// <summary>True when any of the sixteen per-100 g values is unknown, so the row cannot prove a full day total.</summary>
    private static bool HasUnknownNutrient(MealEntryNutrientRow row) =>
        row.Calories is null || row.Protein is null || row.Carbs is null || row.Fats is null || row.Fiber is null ||
        row.VitaminA is null || row.VitaminC is null || row.VitaminD is null || row.VitaminB6 is null ||
        row.VitaminB12 is null || row.Folate is null || row.Calcium is null || row.Iron is null ||
        row.Magnesium is null || row.Zinc is null || row.Potassium is null;
}
