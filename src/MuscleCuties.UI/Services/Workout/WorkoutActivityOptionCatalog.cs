using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UseCases.Features.Profile.WorkoutPreferences;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.UI.Services.Workout;

/// <summary>The activity list the workout-preferences screen offers, and the selection rules that keep a</summary>
/// plan plausible: at least one activity, and at least one of them a strength activity.</summary>
public static class WorkoutActivityOptionCatalog
{
    private static readonly ActivityDefinition[] Definitions =
    [
        new(
            WorkoutActivityDto.HighVolumeStrength,
            "High volume",
            "More sets, steady progress",
            ActivityGroup.Strength,
            true,
            "Dumbbell24",
            "activity_strength_volume.png"),
        new(
            WorkoutActivityDto.StrengthHighIntensity,
            "Heavy lifts",
            "Heavier main lifts, fewer reps",
            ActivityGroup.Strength,
            false,
            "Flash24",
            "activity_strength_intensity.png"),
        new(
            WorkoutActivityDto.RockClimbing,
            "Rock climbing",
            "Plan or log climbing time",
            ActivityGroup.Climbing,
            false,
            "Sport24",
            "activity_climbing.png"),
        new(
            WorkoutActivityDto.Hiit,
            "HIIT",
            "Short hard efforts with breaks",
            ActivityGroup.Cardio,
            false,
            "Fire24",
            "activity_hiit.png"),
        new(
            WorkoutActivityDto.Cycling,
            "Cycling",
            "Low-impact cardio",
            ActivityGroup.Cardio,
            false,
            "VehicleBicycle24",
            "activity_cycling.png"),
        new(
            WorkoutActivityDto.Running,
            "Running",
            "Steady runs or faster intervals",
            ActivityGroup.Cardio,
            false,
            "Run24",
            "activity_running.png"),
        new(
            WorkoutActivityDto.Swimming,
            "Swimming",
            "Full-body endurance",
            ActivityGroup.Cardio,
            false,
            "SwimmingPool24",
            "activity_swimming.png"),
        new(
            WorkoutActivityDto.Yoga,
            "Yoga",
            "Gentle or demanding sessions",
            ActivityGroup.Yoga,
            false,
            "LeafThree24",
            "activity_yoga.svg"),
        new(WorkoutActivityDto.GeneralStrength, "General strength",
            "Targets matched to your history", ActivityGroup.Strength, false, "Dumbbell24",
            "activity_strength_general.png"),
        new(WorkoutActivityDto.Walking, "Walking",
            "Steady daily movement", ActivityGroup.Cardio, false, "Run24",
            "activity_walking.png"),
        new(WorkoutActivityDto.Rowing, "Rowing",
            "Full-body cardio, strong back", ActivityGroup.Cardio, false, "PulseSquare24",
            "activity_rowing.svg"),
        new(WorkoutActivityDto.Elliptical, "Elliptical",
            "Steady cardio, easy on joints", ActivityGroup.Cardio, false, "PulseSquare24",
            "activity_elliptical.svg"),
        new(WorkoutActivityDto.Mobility, "Mobility",
            "Joint range and movement quality", ActivityGroup.Recovery, false, "LeafThree24",
            "activity_mobility.svg"),
        new(WorkoutActivityDto.GentleRecovery, "Gentle recovery",
            "Easy movement between hard days", ActivityGroup.Recovery, false, "LeafThree24",
            "activity_gentle_recovery.svg")
    ];

    /// <summary>Builds the option list for the current selection, adding the required activities when the saved</summary>
    /// set is empty so the screen never opens with nothing chosen.</summary>
    public static ObservableCollection<WorkoutActivityOptionItem> Build(
        IReadOnlySet<WorkoutActivityDto> selectedTypes)
    {
        var selected = selectedTypes.Count == 0
            ? WorkoutPreferencesConstraints.BuildDefaultActivitySelection()
            : selectedTypes;
        var defaults = WorkoutPreferencesConstraints.EnsureRequiredActivities(selected);

        return new ObservableCollection<WorkoutActivityOptionItem>(
            Definitions.Select(definition => ToOptionItem(definition, defaults)));
    }

    /// <summary>Groups the options under their headings, in catalog order.</summary>
    public static IReadOnlyList<WorkoutActivityGroupSection> BuildGroups(
        IEnumerable<WorkoutActivityOptionItem> options)
    {
        return options
            .GroupBy(option => option.Tag)
            .Select((group, index) =>
            {
                var first = group.First();
                return new WorkoutActivityGroupSection(
                    first.GroupTitle,
                    first.GroupDescription,
                    group.ToList(),
                    isExpanded: index == 0);
            })
            .ToList();
    }

    /// <summary>Applies a tap, or refuses it with the reason: the last activity and the last strength activity</summary>
    /// cannot be deselected, and an unavailable option cannot be newly selected.</summary>
    public static string ToggleSelection(
        IEnumerable<WorkoutActivityOptionItem> options,
        WorkoutActivityOptionItem item)
    {
        var optionsList = options as IReadOnlyList<WorkoutActivityOptionItem> ?? options.ToList();
        if (item.IsSelected)
        {
            var selectedList = optionsList.Where(option => option.IsSelected).ToList();
            if (selectedList.Count == 1)
                return "Choose at least one activity.";

            if (WorkoutPlanningConstants.IsStrengthActivity(item.ActivityType) &&
                selectedList.Count(option => WorkoutPlanningConstants.IsStrengthActivity(option.ActivityType)) == 1)
            {
                return "At least one strength activity is required for your plan.";
            }
        }

        else if (!item.IsOffered)
        {
            // Not offered as a new selection; the card shows the reason and the alternative.
            return string.Empty;
        }

        item.IsSelected = !item.IsSelected;
        return string.Empty;
    }

    /// <summary>The option item for a catalog activity.</summary>
    private static WorkoutActivityOptionItem ToOptionItem(
        ActivityDefinition definition,
        IReadOnlySet<WorkoutActivityDto> selectedTypes)
    {
        return new WorkoutActivityOptionItem
        {
            ActivityType = definition.ActivityType,
            // Activity copy is authored in English; the runtime catalog translates it on a Russian
            // device so a card never mixes languages with the rest of the screen.
            Title = UiTextCatalog.TranslateRuntimeText(definition.Title),
            Subtitle = UiTextCatalog.TranslateRuntimeText(definition.Subtitle),
            UnavailableReason = definition.ActivityType == WorkoutActivityDto.Hiit &&
                                !selectedTypes.Contains(WorkoutActivityDto.Hiit)
                ? UiTextCatalog.Get("Profile_WorkoutPrefs_HiitNotAvailable")
                : string.Empty,
            GroupTitle = UiTextCatalog.TranslateRuntimeText(GetGroupTitle(definition.Group)),
            GroupDescription = string.Empty,
            Tag = GetGroupTag(definition.Group),
            IconGlyph = definition.IconGlyph,
            IconImage = definition.IconImage,
            IsRequired = definition.IsCoreDefault,
            IsSelected = selectedTypes.Contains(definition.ActivityType)
        };
    }

    /// <summary>English group heading, translated at render time on a Russian device.</summary>
    private static string GetGroupTitle(ActivityGroup group) =>
        Enum.IsDefined(group) ? group.ToString() : string.Empty;

    /// <summary>Stable tag the visual palette and grouping keys use; never display copy.</summary>
    private static string GetGroupTag(ActivityGroup group) =>
        Enum.IsDefined(group) ? group.ToString().ToUpperInvariant() : string.Empty;

    /// <summary>One entry of the catalog: what the option selects, its copy, its group and its artwork.</summary>
    private sealed record ActivityDefinition(
        WorkoutActivityDto ActivityType,
        string Title,
        string Subtitle,
        ActivityGroup Group,
        bool IsCoreDefault,
        string IconGlyph,
        string IconImage = "");

    /// <summary>Headings the options are listed under.</summary>
    private enum ActivityGroup
    {
        Strength,
        Cardio,
        Recovery,
        Climbing,
        Yoga
    }
}
