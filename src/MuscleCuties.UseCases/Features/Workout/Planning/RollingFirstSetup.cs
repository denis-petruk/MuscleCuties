using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

/// <summary>What stands between a new account and its first plan.</summary>
public static class RollingSetupNeed
{
    /// <summary>No strength template has a reviewed minimum yet, so nobody can get a plan; nothing to change.</summary>
    public const string NotOpenYet = "NotOpenYet";
    /// <summary>The same equipment works with a longer session.</summary>
    public const string Time = "Time";
    /// <summary>The plan needs other equipment.</summary>
    public const string Equipment = "Equipment";
    /// <summary>Neither time nor equipment is enough: exclusions, injuries or the chosen style leave no session.</summary>
    public const string Choices = "Choices";
}

/// <summary>One change that was checked to give a first plan.</summary>
public sealed record RollingSetupOptionDto(string EquipmentLevel, bool HasDumbbells, bool HasBands,
    bool HasConfirmedBandAnchor, int SessionMinutes, bool KeepsEquipment);

/// <summary>Her saved week and the checked changes that would give it a plan.</summary>
public sealed record RollingPlanSetupDto(string Need, IReadOnlyList<DayOfWeek> Weekdays, int SessionMinutes,
    IReadOnlyList<RollingSetupOptionDto> Options);

/// <summary>Finds the nearest changes that give a new account a first plan. Every option is the unchanged planner's
/// own answer for the changed equipment or time, so no eligibility, dose or safety rule is relaxed.</summary>
public static class RollingFirstSetupAdvisor
{
    private const int LongestOfferedMinutes = 60;

    public static RollingPlanSetupDto Advise(StrengthPlanPreviewSourceV020 snapshot, DateOnly date, int minutes,
        WorkoutActivityType style, IEnumerable<DayOfWeek> weekdays, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var days = weekdays.OrderBy(day => ((int)day + 6) % 7).ToArray();
        if (snapshot.ReadyEvidence is not { } evidence)
            return new(RollingSetupNeed.NotOpenYet, days, minutes, []);

        var level = evidence.Profile.Equipment.Value ?? Equipment.Bodyweight;
        var saved = snapshot.SavedAnswers?.EquipmentCapabilities;
        var isHome = level == Equipment.HomeDumbbellsBands;
        var hasDumbbells = isHome && saved?.HasDumbbells != false;
        var hasBands = isHome && saved?.HasBands != false;
        var options = new List<RollingSetupOptionDto>();

        Add(level, hasDumbbells, hasBands, saved?.HasConfirmedBandAnchor == true, keeps: true);
        if (level != Equipment.FullGym)
        {
            if (!hasDumbbells) Add(Equipment.HomeDumbbellsBands, true, hasBands, false, keeps: false);
            if (saved?.HasConfirmedBandAnchor != true)
                Add(Equipment.HomeDumbbellsBands, hasDumbbells, true, true, keeps: false);
            Add(Equipment.FullGym, false, false, saved?.HasConfirmedBandAnchor == true, keeps: false);
        }

        return new(options.Count == 0 ? RollingSetupNeed.Choices
            : options[0].KeepsEquipment ? RollingSetupNeed.Time : RollingSetupNeed.Equipment, days, minutes, options);

        void Add(Equipment equipment, bool dumbbells, bool bands, bool anchor, bool keeps)
        {
            var home = equipment == Equipment.HomeDumbbellsBands;
            var changed = keeps ? snapshot : With(snapshot, evidence, equipment,
                new EquipmentCapabilities(saved?.HasSliders, anchor, home ? dumbbells : null, home ? bands : null));
            var lengths = WorkoutPreferencesRule.SessionDurationChoices(style)
                .Where(choice => choice > minutes && choice <= LongestOfferedMinutes).Order();
            foreach (var length in keeps ? lengths : lengths.Prepend(minutes))
            {
                var decision = PreviewReadyWorkoutUseCase.DecideRollingStrength(
                    WithMinutes(changed, style, length), date, length, style, ct);
                if (decision.Prescription is null) continue;
                options.Add(new(equipment.ToString(), dumbbells, bands, anchor, length, keeps));
                return;
            }
        }
    }

    private static StrengthPlanPreviewSourceV020 With(StrengthPlanPreviewSourceV020 snapshot,
        ReadyWorkoutEvidence evidence, Equipment equipment, EquipmentCapabilities capabilities) => snapshot with
        {
            // Saving the option writes these same answers. Stale or invalid answers stay as they are.
            SavedAnswers = (snapshot.SavedAnswers ?? new SavedActivityAnswersDto(0, [], null)) with
            { EquipmentCapabilities = capabilities },
            ReadyEvidence = evidence with
            {
                Profile = evidence.Profile with { Equipment = new(ReadyFieldState.Present, equipment) },
                Safety = evidence.Safety.ActivityAnswers == ReadyFieldState.Absent
                    ? evidence.Safety with { ActivityAnswers = ReadyFieldState.Present }
                    : evidence.Safety
            }
        };

    private static StrengthPlanPreviewSourceV020 WithMinutes(StrengthPlanPreviewSourceV020 snapshot,
        WorkoutActivityType style, int minutes)
    {
        var evidence = snapshot.ReadyEvidence!;
        var lengths = evidence.Profile.Minutes.Value?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? [];
        lengths[style] = minutes;
        return snapshot with
        {
            ReadyEvidence = evidence with
            {
                Profile = evidence.Profile with { Minutes = new(ReadyFieldState.Present, lengths) }
            }
        };
    }
}
