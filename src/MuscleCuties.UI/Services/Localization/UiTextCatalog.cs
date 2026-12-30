
namespace MuscleCuties.UI.Services.Localization;

/// <summary>The app's copy. English strings are registered by feature partials, Russian lives in</summary>
/// <see cref="RussianUiText" />, and text that arrives from the database is translated by exact match.</summary>
public static partial class UiTextCatalog
{
    private const char HashKeyPrefix = 'T';
    private const int HashKeyLength = 11;

    private static readonly Dictionary<string, string> English = new(StringComparer.Ordinal)
    {
        ["Tab_Today"] = "Today",
        ["Tab_Cycle"] = "Cycle",
        ["Tab_Train"] = "Train",
        ["Tab_Nutrition"] = "Nutrition",
        ["Tab_You"] = "You",
        ["Nutrition_IngredientsGramsHeader"] = "Ingredients · grams",
        ["Nutrition_MealTypeHeader"] = "Meal type",
        ["Progress_SelfWorthNote"] = "Use it to test progress, not to prove your worth.",
        ["NutritionSettings_SaveFailed"] = "Nutrition settings could not be saved. Please try again.",
        ["Dashboard_HydrationValueFormat"] = "Hydration: {0}",
    };

    /// <summary>Loads the catalog and registers every string group.</summary>
    static UiTextCatalog()
    {
        RegisterDashboardStrings();
        RegisterCycleWorkoutStrings();
        RegisterNutritionProfileAuthStrings();
        RegisterWorkoutGenerationStrings();
        RegisterWorkoutPhaseAdjustmentStrings();
        RegisterHydrationStrings();
        RegisterBodyMeasurementStrings();
        RegisterFoodSearchStrings();
        RegisterDayMenuStrings();
        // Server-seeded quiz, exercise and session copy is translated by exact English text.
        foreach (var (english, russian) in SeededCopyRussian)
            RuntimeRussian.TryAdd(english, russian);
        AuthoredKeyByEnglish = English
            .Where(pair => !IsHashKey(pair.Key))
            .GroupBy(pair => pair.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Key, StringComparer.Ordinal);
        foreach (var (key, text) in English.ToArray())
            English[key] = KeepUnitsTogether(text);
        foreach (var (key, text) in RussianUiText.Values.ToArray())
            RussianUiText.Values[key] = KeepUnitsTogether(text);
    }

    /// <summary>Joins a number to its unit with a no-break space, so a line never ends between "22" and "g".</summary>
    private static string KeepUnitsTogether(string text) =>
        text.Contains(' ', StringComparison.Ordinal) ? UnitGap().Replace(text, "\u00A0") : text;

    [System.Text.RegularExpressions.GeneratedRegex(
        @"(?<=[\d}]) (?=(?:g|kg|kcal|mg|mcg|µg|ml|km|cm|lb|min|г|кг|ккал|мг|мкг|мл|км|см|мин)(?!\p{L}))")]
    private static partial System.Text.RegularExpressions.Regex UnitGap();

    /// <summary>Declares the dashboard string registration.</summary>
    static partial void RegisterDashboardStrings();
    /// <summary>Declares the cycle and workout string registration.</summary>
    static partial void RegisterCycleWorkoutStrings();
    /// <summary>Declares the nutrition, profile and auth string registration.</summary>
    static partial void RegisterNutritionProfileAuthStrings();
    /// <summary>Declares the workout generation string registration.</summary>
    static partial void RegisterWorkoutGenerationStrings();
    /// <summary>Declares the phase adjustment string registration.</summary>
    static partial void RegisterWorkoutPhaseAdjustmentStrings();
    /// <summary>Declares the hydration string registration.</summary>
    static partial void RegisterHydrationStrings();
    /// <summary>Declares the body measurement string registration.</summary>
    static partial void RegisterBodyMeasurementStrings();
    /// <summary>Declares the food search string registration.</summary>
    static partial void RegisterFoodSearchStrings();
    /// <summary>Declares the menu string registration.</summary>
    static partial void RegisterDayMenuStrings();

    private static readonly Dictionary<string, string> AuthoredKeyByEnglish;

    /// <summary>True when the key is registered, used before resolving text that may be a plain string.</summary>
    internal static bool HasKey(string key)
    {
        return English.ContainsKey(key);
    }

    /// <summary>The text for a key in the active language, falling back to English and then to the key itself,</summary>
    /// so a missing entry is visible instead of blank.</summary>
    public static string Get(string key)
    {
        if (!English.TryGetValue(key, out var english))
            return key;
        if (LocalizationService.ActiveLanguage == LocalizationService.RussianLanguageCode &&
            RussianUiText.Values.TryGetValue(key, out var russian))
        {
            return russian;
        }
        return english;
    }

    /// <summary>Resolves a format string and fills it with composite formatting in the current culture.</summary>
    public static string Format(string key, params object?[] args)
    {
        return string.Format(CultureInfo.CurrentCulture, Get(key), args);
    }

    /// <summary>Formats a count with its plural family: <c>OneFormat</c> for a single item, <c>FewFormat</c>
    /// for the Russian 2–4 range, and <c>ManyFormat</c> for everything else, including the 11–14 exception.
    /// English uses the same family, so "1 exercise" never reads as "1 exercises".</summary>
    public static string FormatPlural(string baseKey, int count)
    {
        return Format(PluralKey(baseKey, count), count);
    }

    /// <summary>The plural key for a count: English is singular only for exactly one; Russian counts the
    /// last digit, except the teens, which are always plural.</summary>
    private static string PluralKey(string baseKey, int count)
    {
        if (LocalizationService.ActiveLanguage != LocalizationService.RussianLanguageCode)
            return baseKey + (count == 1 ? "OneFormat" : "ManyFormat");

        var suffix = count % 100 is >= 11 and <= 14
            ? "ManyFormat"
            : count % 10 == 1
                ? "OneFormat"
                : count % 10 is 2 or 3 or 4
                    ? "FewFormat"
                    : "ManyFormat";
        return baseKey + suffix;
    }

    /// <summary>Recognises generated keys (<c>T</c> plus ten hex digits), which are excluded when English text is</summary>
    /// mapped back to an authored key.</summary>
    private static bool IsHashKey(string key)
    {
        if (key.Length != HashKeyLength || key[0] != HashKeyPrefix)
            return false;
        for (var index = 1; index < key.Length; index++)
            if (!char.IsAsciiHexDigit(key[index]))
                return false;
        return true;
    }

}
