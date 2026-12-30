using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>The day the Nutrition page shows, kept so the diary can start from it instead of from an empty page. It holds
/// one day of one account, only in memory, and is dropped when a meal or the account changes.</summary>
public sealed class LoadedNutritionDay(AccountSessionGate? session = null)
{
    private const string IngredientSeparator = " + ";
    private readonly AccountSessionGate _session = session ?? AccountSessionGate.Shared;
    private Entry? _entry;

    /// <summary>Remembers the day Nutrition put on screen.</summary>
    public void Set(Guid accountId, DateOnly date, NutritionOverviewResponse day) =>
        _entry = new Entry(accountId, _session.Version, ToLog(date, day));

    /// <summary>Forgets the day, because it no longer describes what is logged.</summary>
    public void Clear() => _entry = null;

    /// <summary>The day in the diary's shape when it is for this date and the account has not changed since; else null.</summary>
    public (Guid AccountId, DailyNutritionLogSnapshot Log)? Find(DateOnly date) =>
        _entry is { } entry && entry.Log.Date == date && entry.SessionVersion == _session.Version
            ? (entry.AccountId, entry.Log)
            : null;

    private static DailyNutritionLogSnapshot ToLog(DateOnly date, NutritionOverviewResponse day) => new(
        Guid.Empty, date, 0, day.Targets.Calories, day.Targets.Protein, day.Targets.Carbs, day.Targets.Fats,
        day.Consumed.Calories, day.Consumed.Protein, day.Consumed.Carbs, day.Consumed.Fats, null, default, default,
        [.. day.Meals.Select(meal => ToEntry(date, meal)).OrderBy(entry => entry.LoggedAtTimestamp)]);

    /// <summary>The overview has no amounts, so the entry carries none; the diary fills them in from its own answer.</summary>
    private static LoggedFoodItemDto ToEntry(DateOnly date, MealSummaryDto meal)
    {
        var time = TimeOnly.TryParse(meal.Time, CultureInfo.InvariantCulture, out var parsed) ? parsed : default;
        var slot = Enum.TryParse<MealType>(meal.MealType, true, out var type) && Enum.IsDefined(type) ? type : MealType.Snack;
        var isMeal = meal.LoggedMealId > 0;
        IReadOnlyList<LoggedIngredientDto> ingredients = isMeal && !string.IsNullOrWhiteSpace(meal.IngredientSummary)
            ? [.. meal.IngredientSummary.Split(IngredientSeparator).Select(name => new LoggedIngredientDto(0, name, 0f))]
            : [];
        return new LoggedFoodItemDto(meal.HistoryId, Guid.Empty, slot, meal.Name, 0, string.Empty, 0,
            meal.Calories, meal.Protein, meal.Carbs, meal.Fats, date.ToDateTime(time), ingredients,
            LoggedMealId: isMeal ? meal.LoggedMealId : null);
    }

    private sealed record Entry(Guid AccountId, long SessionVersion, DailyNutritionLogSnapshot Log);
}
