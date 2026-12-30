using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>Bloom B15 display values: a ring with a real target, no percentage when the target is missing or exceeded,
/// and spoken summaries that always carry units.</summary>
public partial class NutritionViewModel
{
    private const float BloomPercentScale = 100f;
    private const string UnknownValue = "\u00A0";

    /// <summary>Swaps the first-open dashes for the day's values, or back when the account changes.</summary>
    partial void OnHasNutritionContentChanged(bool value)
    {
        NotifyDisplayProperties();
        OnPropertyChanged(nameof(HasNoMeals));
    }

    /// <summary>True when the plan gives a real calorie target for the day.</summary>
    public bool HasCaloriesTarget => float.IsFinite(TargetCalories) && TargetCalories > 0f;

    /// <summary>The target under the calorie value, or a plain "target unknown" when it is missing.</summary>
    public string CaloriesOfTargetText => !HasNutritionContent ? UnknownValue : HasCaloriesTarget
        ? UiTextCatalog.Format("Nutrition_Bloom_OfTargetFormat", Whole(TargetCalories))
        : UiTextCatalog.Get("Nutrition_Bloom_TargetUnknown");

    /// <summary>The pill under the ring: what is left, or how far the day is over; never a negative remainder.
    /// Empty before anything is eaten, when it would only repeat the target in the ring.</summary>
    public string CaloriesLeftText
    {
        get
        {
            if (!HasNutritionContent)
                return UnknownValue;
            if (!HasCaloriesTarget || !float.IsFinite(ConsumedCalories) || ConsumedCalories <= 0f)
                return string.Empty;
            var difference = ConsumedCalories - TargetCalories;
            return difference > 0f
                ? UiTextCatalog.Format("Nutrition_Bloom_KcalOverFormat", Whole(difference))
                : UiTextCatalog.Format("Nutrition_Bloom_KcalLeftFormat", Whole(-difference));
        }
    }

    /// <summary>Whole-percent progress, shown only when a real target exists and the value is not above it.</summary>
    public string CaloriesPercentText => FormatBloomPercent(ConsumedCalories, TargetCalories);
    /// <summary>Protein progress as a whole percent, or empty without a real target or above it.</summary>
    public string ProteinPercentText => FormatBloomPercent(ConsumedProtein, TargetProtein);
    /// <summary>Carbohydrate progress as a whole percent, or empty without a real target or above it.</summary>
    public string CarbsPercentText => FormatBloomPercent(ConsumedCarbs, TargetCarbs);
    /// <summary>Fat progress as a whole percent, or empty without a real target or above it.</summary>
    public string FatsPercentText => FormatBloomPercent(ConsumedFats, TargetFats);

    /// <summary>The calorie ring's spoken summary with units.</summary>
    public string CaloriesRingAccessibilityText => HasCaloriesTarget
        ? UiTextCatalog.Format("Nutrition_Bloom_CaloriesRingFormat", Whole(ConsumedCalories), Whole(TargetCalories))
        : UiTextCatalog.Format("Nutrition_Bloom_CaloriesNoTargetFormat", Whole(ConsumedCalories));

    /// <summary>One spoken line for the three macro rows, with grams and unknown targets named rather than zero.</summary>
    public string MacrosAccessibilityText => UiTextCatalog.Format("Nutrition_Bloom_MacrosSummaryFormat",
        MacroSpoken(UiTextCatalog.Get("Nutrition_Macro_Protein"), ConsumedProtein, TargetProtein),
        MacroSpoken(UiTextCatalog.Get("Nutrition_Macro_Carbs"), ConsumedCarbs, TargetCarbs),
        MacroSpoken(UiTextCatalog.Get("Nutrition_Macro_Fat"), ConsumedFats, TargetFats));

    /// <summary>Spoken protein row: grams against its target, or just grams when the target is missing.</summary>
    public string ProteinAccessibilityText => MacroRowSpoken("Nutrition_Macro_Protein", ConsumedProtein, TargetProtein);
    /// <summary>Spoken carbohydrate row.</summary>
    public string CarbsAccessibilityText => MacroRowSpoken("Nutrition_Macro_Carbs", ConsumedCarbs, TargetCarbs);
    /// <summary>Spoken fat row.</summary>
    public string FatsAccessibilityText => MacroRowSpoken("Nutrition_Macro_Fat", ConsumedFats, TargetFats);

    /// <summary>Raises every Bloom display property after a load or a value change.</summary>
    private void NotifyBloomDisplayProperties()
    {
        OnPropertyChanged(nameof(HasCaloriesTarget));
        OnPropertyChanged(nameof(CaloriesOfTargetText));
        OnPropertyChanged(nameof(CaloriesLeftText));
        OnPropertyChanged(nameof(CaloriesPercentText));
        OnPropertyChanged(nameof(ProteinPercentText));
        OnPropertyChanged(nameof(CarbsPercentText));
        OnPropertyChanged(nameof(FatsPercentText));
        OnPropertyChanged(nameof(CaloriesRingAccessibilityText));
        OnPropertyChanged(nameof(MacrosAccessibilityText));
        OnPropertyChanged(nameof(ProteinAccessibilityText));
        OnPropertyChanged(nameof(CarbsAccessibilityText));
        OnPropertyChanged(nameof(FatsAccessibilityText));
    }

    /// <summary>A whole number written like every other number on the page; unknown values show as zero.</summary>
    private static string Whole(float value) => DisplayFormat.WholeNumber(float.IsFinite(value) ? value : 0f);

    /// <summary>A whole percent only when progress exists, the target is real and the consumed value is not above it.</summary>
    private static string FormatBloomPercent(float consumed, float target)
    {
        if (!float.IsFinite(consumed) || !float.IsFinite(target) || target <= 0f || consumed <= 0f || consumed > target)
            return string.Empty;
        return UiTextCatalog.Format("Nutrition_Bloom_PercentFormat",
            (int)Math.Round(consumed / target * BloomPercentScale));
    }

    /// <summary>A macro as "name grams of target g" or "name grams, target unknown" for the combined summary.</summary>
    private static string MacroSpoken(string name, float consumed, float target) =>
        float.IsFinite(target) && target > 0f
            ? UiTextCatalog.Format("Nutrition_Bloom_MacroSpokenFormat", name, Whole(consumed), Whole(target))
            : UiTextCatalog.Format("Nutrition_Bloom_MacroSpokenUnknownFormat", name, Whole(consumed));

    /// <summary>One macro row's full spoken sentence.</summary>
    private static string MacroRowSpoken(string nameKey, float consumed, float target) =>
        MacroSpoken(UiTextCatalog.Get(nameKey), consumed, target);

    /// <summary>Calorie value with its unit, for the B16 diary eyebrow.</summary>
    public string CaloriesEyebrowValue => Whole(ConsumedCalories);
}
