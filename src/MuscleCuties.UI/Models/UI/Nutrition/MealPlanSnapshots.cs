using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>A planned meal she logged with one tap. The id names the whole meal in the diary, so undo removes all of it.</summary>
/// <param name="Dish">The dish and grams the id was used for.</param>
/// <param name="Unresolved">Earlier saves of this slot that got no answer. One may have arrived, so they are removed before
/// another dish is saved.</param>
/// <param name="IsFromOldSettings">Planned for an earlier diet or target, so an open slot does not show the dish again.</param>
public sealed record LoggedPlannedMeal(string MealType, Guid RequestId, bool IsSaved, string? Dish = null,
    IReadOnlyList<Guid>? Unresolved = null, bool IsFromOldSettings = false);

/// <summary>What a saved plan or idea was made for. A copy made for other settings is never shown.</summary>
public sealed record MealPlanSettings(string Diet, float Calories)
{
    /// <summary>The settings from the stored tags, whatever their order and spelling.</summary>
    public static MealPlanSettings From(string? dietaryTags, float calories) => new(string.Join(',', (dietaryTags ?? string.Empty)
        .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(tag => tag.ToLowerInvariant()).Where(tag => tag != "none").Distinct().Order(StringComparer.Ordinal)), calories);

    /// <summary>True for the same diet and the same calories, apart from rounding.</summary>
    public bool Matches(MealPlanSettings? other) =>
        other is not null && Diet == other.Diet && Math.Abs(Calories - other.Calories) <= 1f;
}

/// <summary>
/// Today's plan as it is on screen: the server's plan plus the dishes she replaced or logged. Saved encrypted for the day
/// and the account, so it holds plain data only.
/// </summary>
/// <param name="Items">The four slots with the dish each one shows.</param>
/// <param name="Baseline">The dish the server first planned per slot. A new baseline means a new plan.</param>
/// <param name="Refused">The dishes she already refused per slot, oldest first.</param>
/// <param name="Logged">The slots logged from the plan.</param>
/// <param name="Picked">The dishes she chose instead of the first ones, with the grams they came with.</param>
/// <param name="Settings">The diet and calories the plan was made for.</param>
/// <param name="IsWaiting">The open slots wait for dishes that fit new settings.</param>
public sealed record DayPlanSnapshot(
    IReadOnlyList<DayMealPlanItemDto> Items,
    IReadOnlyDictionary<string, string> Baseline,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Refused,
    IReadOnlyList<LoggedPlannedMeal> Logged,
    IReadOnlyDictionary<string, PlannedSlotDto>? Picked = null,
    MealPlanSettings? Settings = null,
    bool IsWaiting = false)
{
    private const int MaximumRefusedDishes = 200;

    /// <summary>The logged meal of a slot, or null when the slot was not logged from the plan.</summary>
    public LoggedPlannedMeal? LoggedIn(string mealType) => Logged.FirstOrDefault(meal => meal.MealType == mealType);

    /// <summary>What the server needs to fit the open meals around the diary without losing her choices.</summary>
    public DayPlanScreenDto Screen() => new((Picked ?? new Dictionary<string, PlannedSlotDto>()).Values.ToList(),
        Items.Where(item => !item.IsAlreadyLogged && !string.IsNullOrEmpty(item.Suggestion?.RecipeId)).Select(OnScreen).ToList(),
        Baseline, Refused);

    /// <summary>
    /// The server's plan joined with what is on screen. The server fits the open dishes around the diary and knows the
    /// ones she chose, so its dishes are shown; a server that does not name its first plan answers with that plan, and then
    /// the dishes on screen stay. A different first plan (new targets or diet) drops her choices.
    /// </summary>
    /// <param name="saving">Slots whose save is running now; the server does not know those meals yet.</param>
    public static DayPlanSnapshot Merge(DayPlanSnapshot? current, IReadOnlyList<DayMealPlanItemDto> fetched,
        IReadOnlySet<string>? saving = null)
    {
        ArgumentNullException.ThrowIfNull(fetched);
        var isFitted = fetched.All(item => item.FirstDish is not null);
        var baseline = isFitted ? fetched.ToDictionary(item => item.MealType, item => item.FirstDish!) : fetched
            .Select(item => (item.MealType, Dish: DishKey(item) ?? current?.Baseline.GetValueOrDefault(item.MealType)))
            .Where(item => item.Dish is not null)
            .ToDictionary(item => item.MealType, item => item.Dish!);
        var samePlan = current is not null && fetched.All(item => isFitted
            ? current.Baseline.GetValueOrDefault(item.MealType) == item.FirstDish : item.IsAlreadyLogged || DishKey(item) is { } dish && current.Baseline.GetValueOrDefault(item.MealType) == dish);
        // An unsaved meal keeps its id while its slot is open, so trying again cannot store it twice. A slot that something
        // else filled is not claimed for the plan.
        var logged = (current?.Logged ?? [])
            .Where(meal => saving?.Contains(meal.MealType) == true || fetched.Any(item => item.MealType == meal.MealType &&
                item.IsAlreadyLogged == meal.IsSaved))
            .ToList();
        bool FromPlan(string mealType) => logged.Any(meal => meal.MealType == mealType &&
            (meal.IsSaved || saving?.Contains(mealType) == true));

        var items = fetched.Select(item =>
        {
            var shown = current?.Items.FirstOrDefault(known => known.MealType == item.MealType);
            var fromPlan = FromPlan(item.MealType);
            // An undo that is still running already opened the slot; the server may not know it yet.
            var undoing = !fromPlan && saving?.Contains(item.MealType) == true;
            var isLogged = fromPlan || item.IsAlreadyLogged && !undoing;
            var suggestion = fromPlan ? shown?.Suggestion ?? item.Suggestion
                : undoing ? shown?.Suggestion ?? item.Suggestion
                : item.IsAlreadyLogged ? null
                : isFitted ? SameOrNew(shown?.Suggestion, item.Suggestion)
                : samePlan ? shown?.Suggestion ?? item.Suggestion
                : item.Suggestion;
            // The day numbers on screen already count the dishes she replaced; the server's first plan does not.
            return WithDay(item with { Suggestion = suggestion, IsAlreadyLogged = isLogged },
                samePlan && !isFitted && shown is not null ? shown : item);
        }).ToList();
        if (!isFitted && fetched.Any(item => item.Logged is not null) || !isFitted && current?.Items.Any(item => item.Logged is not null) == true)
            items = CountDay(items, fetched);
        return new DayPlanSnapshot(items, baseline,
            samePlan ? current!.Refused : new Dictionary<string, IReadOnlyList<string>>(), logged,
            samePlan ? current!.Picked : null);
    }

    /// <summary>The request for another dish: every dish refused so far, the one on screen last, and what the other slots show.</summary>
    public DayMealPlanItemDto RefreshRequest(string mealType)
    {
        var item = Items.Single(known => known.MealType == mealType);
        return item with
        {
            Suggestion = null,
            Logged = null,
            DayMicronutrients = null,
            UnknownMicronutrientNames = null,
            RefusedRecipeIds = RefusedWithShown(mealType),
            OtherMeals = Items.Where(other => other.MealType != mealType && !string.IsNullOrEmpty(other.Suggestion?.RecipeId))
                .Select(OnScreen).ToList()
        };
    }

    private static PlannedSlotDto OnScreen(DayMealPlanItemDto item) => new(item.MealType, item.Suggestion!.RecipeId,
        item.Suggestion.Components.Select(food => new PlannedPortionDto(food.FoodItemId, food.Grams)).ToList(),
        (item.Suggestion.Sides ?? []).Select(side => new PlannedSidePortionDto(side.SideId, side.FoodItemId, side.Grams)).ToList());

    /// <summary>An unchanged dish keeps its object, so its card is not drawn again.</summary>
    private static MealSuggestionDto? SameOrNew(MealSuggestionDto? shown, MealSuggestionDto? fetched) =>
        shown is not null && fetched is not null && JsonValueEqualityComparer<MealSuggestionDto>.Instance.Equals(shown, fetched) ? shown : fetched;

    /// <summary>The plan with the answer's dish in its slot, and the answer's day coverage on every slot.</summary>
    public DayPlanSnapshot WithReplacement(DayMealPlanItemDto answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (answer.Suggestion is null)
            return this;
        var refused = RefusedWithShown(answer.MealType);
        return this with
        {
            Items = Items.Select(item => WithDay(
                item.MealType == answer.MealType ? item with { Suggestion = answer.Suggestion, ErrorMessage = string.Empty } : item,
                answer)).ToList(),
            Refused = new Dictionary<string, IReadOnlyList<string>>(Refused)
            {
                // A dish that was refused before means that every dish was seen and the choice started over.
                [answer.MealType] = refused.Contains(answer.Suggestion.RecipeId) ? [] : refused
            },
            Picked = new Dictionary<string, PlannedSlotDto>(Picked ?? new Dictionary<string, PlannedSlotDto>())
            {
                [answer.MealType] = OnScreen(answer)
            }
            // The id of a save without an answer stays: that meal may be in the diary.
        };
    }

    /// <summary>The id for logging the dish on screen: the same one when this dish is tried again, otherwise a new one.</summary>
    public Guid RequestIdFor(string mealType) => LoggedIn(mealType) is { IsSaved: false } tried && tried.Dish == DishIn(mealType)
        ? tried.RequestId : Guid.CreateVersion7();

    /// <summary>The plan with a slot marked as logged from the plan.</summary>
    public DayPlanSnapshot WithLogged(string mealType, Guid requestId, bool isSaved)
    {
        var known = LoggedIn(mealType);
        var entry = known?.RequestId == requestId
            ? known with { IsSaved = isSaved, Unresolved = isSaved ? null : known.Unresolved }
            : new LoggedPlannedMeal(mealType, requestId, isSaved, DishIn(mealType),
                isSaved || known is not { IsSaved: false } ? null : [.. known.Unresolved ?? [], known.RequestId]);
        return this with
        {
            Items = Items.Select(item => item.MealType == mealType && !item.IsAlreadyLogged
                ? item with { IsAlreadyLogged = true, Logged = item.Logged is null ? null : Eaten(item) } : item).ToList(),
            Logged = [.. Logged.Where(meal => meal.MealType != mealType), entry]
        };
    }

    /// <summary>The plan with a slot open again after a failed save; its id is kept for the next try.</summary>
    public DayPlanSnapshot WithFailedLog(string mealType) => Opened(mealType);

    /// <summary>The plan with a slot open again.</summary>
    public DayPlanSnapshot WithoutLogged(string mealType) =>
        Opened(mealType) with { Logged = Logged.Where(meal => meal.MealType != mealType).ToList() };

    /// <summary>
    /// The plan after the diet or the targets changed: no open slot keeps a dish, a choice or a coverage number. What she
    /// logged stays, with the ids that undo it or keep it from being stored twice.
    /// </summary>
    public DayPlanSnapshot ForSettings(MealPlanSettings? settings) => new(
        Items.Select(item => (item.IsAlreadyLogged ? item : item with { Suggestion = null, ErrorMessage = string.Empty }) with
        {
            DayMicronutrients = null,
            UnknownMicronutrientNames = null,
            FirstDish = null
        }).ToList(),
        new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<string>>(),
        Logged.Select(meal => meal with { IsFromOldSettings = true }).ToList(), null, settings, IsWaiting: true);

    private DayPlanSnapshot Opened(string mealType)
    {
        var isOutdated = LoggedIn(mealType)?.IsFromOldSettings == true;
        return this with
        {
            Items = Items.Select(item => item.MealType == mealType
                ? item with { IsAlreadyLogged = false, Logged = null, Suggestion = isOutdated ? null : item.Suggestion } : item).ToList(),
            IsWaiting = IsWaiting || isOutdated
        };
    }

    private string? DishIn(string mealType) => Items.FirstOrDefault(item => item.MealType == mealType)?.Suggestion is { } dish
        ? string.Join('|', dish.Components.Select(food => FormattableString.Invariant($"{food.FoodItemId}:{food.Grams}"))
            .Concat((dish.Sides ?? []).Select(side => FormattableString.Invariant($"{side.FoodItemId}:{side.Grams}")))
            .Prepend(dish.RecipeId))
        : null;

    /// <summary>What a slot brings to the day: the diary once it was eaten, the planned dish and any extra before that.</summary>
    public static LoggedSlotDto? Eaten(DayMealPlanItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Suggestion is not { } dish || item.IsAlreadyLogged && item.Logged is not null)
            return item.Logged;
        var micronutrients = dish.Micronutrients ?? [];
        if (item.Logged is not { } extra)
            return new LoggedSlotDto(dish.Calories, dish.Protein, dish.Carbs, dish.Fats, micronutrients);
        return new LoggedSlotDto(dish.Calories + extra.Calories, dish.Protein + extra.Protein, dish.Carbs + extra.Carbs,
            dish.Fats + extra.Fats, micronutrients.Select(own => own with
            {
                Amount = own.Amount + (extra.Micronutrients.FirstOrDefault(other => other.Name == own.Name)?.Amount ?? 0f)
            }).ToList());
    }

    /// <summary>The day's numbers from what is on screen: the diary for logged slots and the dishes shown for the others.</summary>
    private static List<DayMealPlanItemDto> CountDay(List<DayMealPlanItemDto> items, IReadOnlyList<DayMealPlanItemDto> fetched)
    {
        var parts = items.Select(item => Eaten(item)?.Micronutrients).ToList();
        if (fetched[0].DayMicronutrients is not { Count: > 0 } goals || parts.Any(part => part is null))
            return items;
        var totals = goals.Select(goal => goal with
        {
            Amount = parts.Sum(part => part!.FirstOrDefault(own => own.Name == goal.Name)?.Amount ?? 0f)
        }).ToList();
        var lowest = totals.Min(total => total.Goal > 0f ? total.Amount / total.Goal : 1f);
        var day = fetched[0] with
        {
            DayMicronutrients = totals,
            MinimumMicronutrientRatio = lowest,
            DayMeetsMicronutrientFloor = lowest >= DayMealPlanner.CoverageFloor
        };
        return items.Select(item => WithDay(item, day)).ToList();
    }

    private List<string> RefusedWithShown(string mealType)
    {
        var shown = Items.FirstOrDefault(item => item.MealType == mealType)?.Suggestion?.RecipeId;
        var refused = (Refused.GetValueOrDefault(mealType) ?? []).Where(id => id != shown).ToList();
        if (!string.IsNullOrEmpty(shown))
            refused.Add(shown);
        return refused.TakeLast(MaximumRefusedDishes).ToList();
    }

    private static string? DishKey(DayMealPlanItemDto item) => item.Suggestion is { } dish
        ? $"{dish.RecipeId}|{dish.ConceptName}|{Math.Round(dish.Calories)}|{Math.Round(item.TargetCalories)}" : null;

    private static DayMealPlanItemDto WithDay(DayMealPlanItemDto item, DayMealPlanItemDto day) => item with
    {
        DailyCaloriesTarget = day.DailyCaloriesTarget,
        DayMicronutrients = day.DayMicronutrients,
        MinimumMicronutrientRatio = day.MinimumMicronutrientRatio,
        DayMeetsMicronutrientFloor = day.DayMeetsMicronutrientFloor,
        UnknownMicronutrientNames = day.UnknownMicronutrientNames
    };
}

/// <summary>The meal ideas last shown for one meal of the day. Saved encrypted for the day and the account.</summary>
public sealed record MealIdeasSnapshot(IReadOnlyList<MealSuggestionDto> Ideas, MealPlanSettings? Settings = null);

/// <summary>One saved food card: numbers and the food's own name. The card's text is built when it is shown.</summary>
public sealed record QuickMealCardCopy(string Name, float Calories, float Protein, float Carbs, float Fats, string? CatalogFoodSeedCode,
    float Grams = 0f);

/// <summary>The food cards last shown on Add meal, with the key of the heading above them.</summary>
public sealed record QuickMealCardsSnapshot(IReadOnlyList<QuickMealCardCopy> Cards, string HeadingKey);

/// <summary>Shows a planned meal in the day's diary before the server confirms it, and takes it out again.</summary>
public static class PlannedMealDiaryEdit
{
    /// <summary>The meal as the diary command: the dish's foods and its sides with their catalog ids.</summary>
    public static IReadOnlyList<MealIngredientInputDto> Ingredients(MealSuggestionDto dish)
    {
        ArgumentNullException.ThrowIfNull(dish);
        return dish.Components.Select(food => new MealIngredientInputDto(food.FoodItemId, food.Name, food.Grams, food.Grams, "g",
                food.Calories, food.Protein, food.Carbs, food.Fats, string.Empty))
            // A side carries totals for its portion; a diary ingredient stores densities per 100 g.
            .Concat((dish.Sides ?? []).Select(side => new MealIngredientInputDto(side.FoodItemId, side.Name, side.Grams, side.Grams, "g",
                PerHundredGrams(side.Calories, side.Grams), PerHundredGrams(side.Protein, side.Grams),
                PerHundredGrams(side.Carbs, side.Grams), PerHundredGrams(side.Fats, side.Grams), string.Empty)))
            .Where(food => food.Grams > 0f)
            .ToList();
    }

    /// <summary>The density per 100 g of an amount given for a whole portion.</summary>
    public static float PerHundredGrams(float total, float grams) => grams > 0f ? total * 100f / grams : 0f;

    /// <summary>The day with the meal in it.</summary>
    public static NutritionDaySnapshot Add(NutritionDaySnapshot day, Guid requestId, string mealType, string name, string time,
        MealSuggestionDto dish)
    {
        if (day.Overview.Meals.Any(meal => meal.HistoryId == requestId))
            return day;
        var summary = new MealSummaryDto(requestId, 0, time, mealType, name, $"{dish.Calories:N0} kcal",
            $"{dish.Protein:N0}g P · {dish.Carbs:N0}g C · {dish.Fats:N0}g F", string.Empty, string.Empty,
            dish.Calories, dish.Protein, dish.Carbs, dish.Fats, [], dish.Micronutrients ?? []);
        return Change(day, summary, 1f);
    }

    /// <summary>The day without the meal.</summary>
    public static NutritionDaySnapshot Remove(NutritionDaySnapshot day, Guid requestId, MealSuggestionDto? dish) =>
        day.Overview.Meals.FirstOrDefault(meal => meal.HistoryId == requestId) is { } logged
            ? Change(day, logged with { Micronutrients = dish?.Micronutrients ?? logged.Micronutrients }, -1f)
            : day;

    private static NutritionDaySnapshot Change(NutritionDaySnapshot day, MealSummaryDto meal, float sign)
    {
        var overview = day.Overview;
        var consumed = overview.Consumed;
        var share = meal.Micronutrients.ToDictionary(item => item.Name, item => item.Amount);
        return day with
        {
            Overview = overview with
            {
                Meals = sign > 0f ? [.. overview.Meals, meal] : overview.Meals.Where(item => item.HistoryId != meal.HistoryId).ToList(),
                Consumed = new NutritionConsumedMacrosDto(
                    Math.Max(0f, consumed.Calories + sign * meal.Calories), Math.Max(0f, consumed.Protein + sign * meal.Protein),
                    Math.Max(0f, consumed.Carbs + sign * meal.Carbs), Math.Max(0f, consumed.Fats + sign * meal.Fats)),
                Micronutrients = overview.Micronutrients.Select(item => item with
                {
                    Amount = Math.Max(0f, item.Amount + sign * share.GetValueOrDefault(item.Name))
                }).ToList()
            }
        };
    }
}
