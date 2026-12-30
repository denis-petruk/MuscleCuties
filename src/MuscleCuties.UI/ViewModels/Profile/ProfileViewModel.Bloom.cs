using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Privacy;

namespace MuscleCuties.UI.ViewModels.Profile;

/// <summary>B17 Bloom presentation: the hero meta line and the detail text of each settings row, all derived
/// from the loaded overview so the page never carries its own copy of the profile data.</summary>
public partial class ProfileViewModel
{
    private const string UnknownValue = "\u00A0";

    /// <summary>Count of available training days, kept for the localized availability row.</summary>
    [ObservableProperty] private int _bloomAvailableWeekdayCount;

    /// <summary>The hero line under the name: the completed workout count and the membership start.</summary>
    public string BloomHeroSubtitleText
    {
        get
        {
            if (!HasProfileContent)
                return UnknownValue;
            if (string.IsNullOrWhiteSpace(MemberSince))
            {
                return CompletedSessions == 1
                    ? UiTextCatalog.Get("Profile_Bloom_WorkoutsOnlyOne")
                    : UiTextCatalog.Format("Profile_Bloom_WorkoutsOnlyManyFormat", CompletedSessions);
            }

            return CompletedSessions == 1
                ? UiTextCatalog.Format("Profile_Bloom_WorkoutsOneFormat", MemberSince)
                : UiTextCatalog.Format("Profile_Bloom_WorkoutsManyFormat", CompletedSessions, MemberSince);
        }
    }

    private bool _hasMixedUnits;

    /// <summary>The units row detail in the selected system.</summary>
    public string BloomUnitsDetailText => !HasProfileContent ? UnknownValue : _hasMixedUnits
        ? UiTextCatalog.Get("Profile_Bloom_UnitsMixed")
        : UnitsDisplayText.StartsWith("Imperial", StringComparison.OrdinalIgnoreCase)
            ? UiTextCatalog.Get("Profile_Bloom_UnitsImperial")
            : UiTextCatalog.Get("Profile_Bloom_UnitsMetric");

    private IReadOnlyList<int> _availableWeekdays = [];
    private int? _sessionMinutes;
    private float? _targetCalories;

    /// <summary>The availability row detail: the saved training days, with the session length when there is one.</summary>
    public string BloomAvailabilityDetailText
    {
        get
        {
            if (!HasProfileContent)
                return UnknownValue;
            if (BloomAvailableWeekdayCount <= 0)
                return UiTextCatalog.Get("Profile_Bloom_AvailabilityNone");
            if (_availableWeekdays.Count == 0)
                return UiTextCatalog.Format("Profile_Bloom_AvailabilityFormat", BloomAvailableWeekdayCount);

            // Monday first; 21 December 2026 is a Monday and only supplies the weekday name.
            var days = string.Join(", ", _availableWeekdays
                .Select(day => (day + 6) % 7)
                .Order()
                .Select(offset => DisplayFormat.DayOfWeekShort(new DateTime(2026, 12, 21).AddDays(offset))));
            return _sessionMinutes is { } minutes
                ? UiTextCatalog.Format("Profile_Bloom_AvailabilityDaysLengthFormat", days, DisplayFormat.Minutes(minutes))
                : days;
        }
    }

    /// <summary>The nutrition settings row detail: today's calorie target when one exists.</summary>
    public string BloomNutritionDetailText => !HasProfileContent ? UnknownValue : _targetCalories is { } target
        ? UiTextCatalog.Format("Profile_Bloom_NutritionTargetFormat", DisplayFormat.Calories(target))
        : UiTextCatalog.Get("Profile_Bloom_NutritionDetail");

    /// <summary>The privacy row detail: whether cycle phase detail is shown on this account.</summary>
    public string BloomPrivacyDetailText => _phaseContext?.IsHidden == true
        ? UiTextCatalog.Get("Profile_Bloom_PrivacyHidden")
        : UiTextCatalog.Get("Profile_Bloom_PrivacyVisible");

    private PhotoLockStatus? _photoLockStatus;

    /// <summary>The private photos row detail: locked, off or unavailable, as the lock really is.</summary>
    public string BloomPhotosDetailText => _photoLockStatus is { } status
        ? PhotoLockText.RowDetail(status)
        : UiTextCatalog.Get("Profile_Bloom_PhotosDetail");

    /// <summary>Each row is spoken as the title and detail it shows.</summary>
    public string BloomUnitsAccessibilityText => RowAccessibilityText("Profile_Bloom_Units", BloomUnitsDetailText);

    /// <inheritdoc cref="BloomUnitsAccessibilityText" />
    public string BloomAvailabilityAccessibilityText =>
        RowAccessibilityText("Profile_Bloom_Availability", BloomAvailabilityDetailText);

    /// <inheritdoc cref="BloomUnitsAccessibilityText" />
    public string BloomNutritionAccessibilityText =>
        RowAccessibilityText("Profile_Bloom_Nutrition", BloomNutritionDetailText);

    /// <inheritdoc cref="BloomUnitsAccessibilityText" />
    public string BloomPrivacyAccessibilityText =>
        RowAccessibilityText("Profile_Bloom_Privacy", BloomPrivacyDetailText);

    /// <inheritdoc cref="BloomUnitsAccessibilityText" />
    public string BloomPhotosAccessibilityText =>
        RowAccessibilityText("Profile_Bloom_Photos", BloomPhotosDetailText);

    /// <summary>Refreshes every derived B17 text after the overview loads or the phase context changes.</summary>
    private void NotifyBloomChanged()
    {
        foreach (var name in new[]
                 {
                     nameof(BloomHeroSubtitleText), nameof(BloomUnitsDetailText), nameof(BloomAvailabilityDetailText),
                     nameof(BloomNutritionDetailText), nameof(BloomPrivacyDetailText), nameof(BloomPhotosDetailText),
                     nameof(BloomUnitsAccessibilityText), nameof(BloomAvailabilityAccessibilityText),
                     nameof(BloomNutritionAccessibilityText), nameof(BloomPrivacyAccessibilityText),
                     nameof(BloomPhotosAccessibilityText)
                 })
            OnPropertyChanged(name);
    }
}
