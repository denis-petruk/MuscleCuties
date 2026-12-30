using MuscleCuties.Core.Models.Enums.Nutrition;

namespace MuscleCuties.UI.Navigation;

/// <summary>
/// The single place that knows how Nutrition reaches the food diary. Callers hand over a logged
/// record instead of assembling route strings, and the diary reads the same contract back out of
/// its navigation query. Moving the diary therefore means editing this file, not hunting for route
/// literals across view models and pages.
/// </summary>
public static class NutritionNavigation
{
    public const string FoodLogRoute = "FoodLogPage";

    private const string EntryIdKey = "entryId";
    private const string AddFoodKey = "addFood";

    /// <summary>Route to the log entry for a history id.</summary>
    public static string ToLogEntry(Guid historyId) => $"{FoodLogRoute}?{EntryIdKey}={historyId}";

    /// <summary>Route to the diary with an empty entry open for a meal.</summary>
    public static string ToAddFood(MealType mealType) => $"{FoodLogRoute}?{AddFoodKey}={mealType}";

    /// <summary>Reads the meal the diary was asked to open an entry for.</summary>
    public static bool TryReadAddFood(IDictionary<string, object> query, out MealType mealType)
    {
        mealType = default;
        return query.TryGetValue(AddFoodKey, out var value) &&
               Enum.TryParse(value?.ToString(), out mealType) && Enum.IsDefined(mealType);
    }

    /// <summary>Reads the diary entry id back out of the navigation query, so the diary does not</summary>
    /// have to know the key or its format.</summary>
    public static bool TryReadEntryId(IDictionary<string, object> query, out Guid historyId)
    {
        historyId = Guid.Empty;
        return query.TryGetValue(EntryIdKey, out var value) &&
               Guid.TryParse(value?.ToString(), out historyId);
    }
}
