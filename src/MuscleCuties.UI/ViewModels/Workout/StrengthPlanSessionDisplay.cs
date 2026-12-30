using MuscleCuties.UI.Services.Exercise;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>
///     Display projection for one generated session on the generation page.
/// </summary>
public sealed record StrengthPlanSessionDisplay(string Title, string Duration,
    ObservableCollection<StrengthPlanSlotDisplay> Slots)
{
    /// <summary>Projects one preview session, preferring its weekday name and falling back to its position in the week,</summary>
    /// and flags the session when movements were left out to fit the time available. A row does not repeat
    /// <paramref name="sharedReserve"/>, the target the sheet states once for the whole week.</summary>
    public static StrengthPlanSessionDisplay From(StrengthPlanPreviewSessionV020 session, bool hasOmittedMovements = false,
        GenerationPlanV2? plan = null, int? sharedReserve = null)
    {
        var title = session.PlannedWeekday is { } weekday
            ? StrengthPlanGenerationDisplayMapper.FullWeekdayLabel(weekday)
            : LocalizedFormat.Format("Workout_Generation_SessionTitleFormat",
                session.SessionIndex.ToString(CultureInfo.CurrentCulture));
        var matches = plan?.Sessions.Where(s => s.SessionIndex == session.SessionIndex).Take(2).ToArray();
        var walk = matches is [var match] && session.TemplateId == "MC-V2" &&
                   match.Weekday == session.PlannedWeekday && match.Exercises.Count > 0 &&
                   match.EstimatedTotalMinutes == session.EstimatedMinutes ? match.AttachedFinisher : null;
        var duration = StrengthPlanGenerationDisplayMapper.StrengthDuration(session.EstimatedMinutes, walk);
        var slots = session.Slots.Select(slot =>
        {
            var omitted = hasOmittedMovements && slot.IsRequired && slot.ExerciseId is null;
            var name = omitted
                ? UiTextCatalog.Get(OmittedMovementKey((StrengthMovementSlotDto)slot.MovementSlot))
                : string.IsNullOrWhiteSpace(slot.ExerciseName)
                ? UiTextCatalog.Get("Workout_Generation_ExercisePending")
                : UiTextCatalog.TranslateRuntimeText(slot.ExerciseName);
            var details = omitted
                ? UiTextCatalog.Get("Workout_Generation_MovementOmittedReason")
                : slot.Sets is { } sets && slot.MinimumRepetitions is { } minimum &&
                          slot.MaximumRepetitions is { } maximum
                ? LocalizedFormat.Format("Workout_Generation_SlotDetailsFormat",
                    UiTextCatalog.FormatPlural("Workout_Session_TargetSets", sets), minimum.ToString(CultureInfo.CurrentCulture),
                    maximum.ToString(CultureInfo.CurrentCulture))
                : UiTextCatalog.Get("Workout_Generation_PrescriptionPending");
            if (!omitted)
            {
                var generated = matches?.SelectMany(match => match.Exercises).FirstOrDefault(exercise =>
                        !string.IsNullOrWhiteSpace(slot.SlotId) &&
                        string.Equals(exercise.SlotId, slot.SlotId, StringComparison.Ordinal)) ??
                    matches?.SelectMany(match => match.Exercises).FirstOrDefault(exercise =>
                        slot.ExerciseId is { } exerciseId && exercise.ExerciseId == exerciseId);
                if (FixedReserve(slot) is { } reserve && reserve != sharedReserve && slot.Sets is not null)
                    details = $"{details}, {UiTextCatalog.FormatPlural("Workout_Session_RepsLeft", reserve)}";
                var guidance = FormatResponseGuidance(slot, generated);
                if (!string.IsNullOrWhiteSpace(guidance)) details = $"{details} · {guidance}";
            }
            // The sheet says how to pick a first weight once, above the days.
            var rationale = slot.SelectionReason == CalibrationReason ? string.Empty : ResolveSlotRationale(slot.SelectionReason);
            return new StrengthPlanSlotDisplay(name, details, slot.IsRequired)
            {
                Rationale = rationale,
                // Pictures use the catalog id only. The planner id in ExerciseId names another exercise's art.
                Picture = slot.PublicExerciseId is { } pictured ? ExerciseTileArt.ForExercise(pictured) : null
            };
        }).ToList();

        return new StrengthPlanSessionDisplay(title, duration,
            new ObservableCollection<StrengthPlanSlotDisplay>(slots));
    }

    private const string CalibrationReason = "InitialLoadCalibrationRequired";
    private const string HoldCode = "Workout_Recommendation_Hold";
    private const string CalibrationCode = "Workout_Recommendation_Calibration";

    /// <summary>The start-light advice for the whole week, or empty when every load is known. Next to a shared rule for
    /// the reps to keep it says nothing about them again.</summary>
    public static string StartAdvice(IEnumerable<StrengthPlanPreviewSessionV020> sessions)
    {
        var week = sessions.ToList();
        if (!week.SelectMany(session => session.Slots).Any(slot =>
                slot.ResponseExplanationCode == CalibrationCode || slot.SelectionReason == CalibrationReason))
            return string.Empty;
        return UiTextCatalog.Get(SharedReserve(week) is null ? CalibrationCode : "Workout_Generation_StartLight");
    }

    /// <summary>The number of repetitions to keep in reserve that most exercises of the week share, so it can be said once.
    /// Null when nothing repeats, or when an exercise has no target of its own and the rule would not hold for it.</summary>
    public static int? SharedReserve(IEnumerable<StrengthPlanPreviewSessionV020> sessions)
    {
        var slots = PrescribedSlots(sessions);
        if (slots.Any(slot => (slot.ResponseTargetRir ?? slot.RepetitionsInReserve) is null)) return null;
        var common = slots.Select(FixedReserve).OfType<int>().GroupBy(reserve => reserve)
            .MaxBy(group => group.Count());
        return common is not null && common.Count() > 1 && common.Count() * 2 > slots.Count ? common.Key : null;
    }

    /// <summary>The shared target as a sentence, with a note when some exercises have another one; empty without a rule.</summary>
    public static string SharedReserveText(IEnumerable<StrengthPlanPreviewSessionV020> sessions)
    {
        var week = sessions.ToList();
        if (SharedReserve(week) is not { } shared) return string.Empty;
        var rule = UiTextCatalog.FormatPlural("Workout_Generation_SharedReps", shared);
        return PrescribedSlots(week).All(slot => FixedReserve(slot) == shared)
            ? rule
            : $"{rule} {UiTextCatalog.Get("Workout_Generation_SharedRepsExcept")}";
    }

    private static List<StrengthPlanSlotOutputV020> PrescribedSlots(IEnumerable<StrengthPlanPreviewSessionV020> sessions) =>
        sessions.SelectMany(session => session.Slots).Where(slot => slot.Sets is not null).ToList();

    /// <summary>One number of repetitions to keep in reserve; null when the slot has none or a range.</summary>
    private static int? FixedReserve(StrengthPlanSlotOutputV020 slot)
    {
        var target = slot.ResponseTargetRir ?? slot.RepetitionsInReserve;
        return target is { } single && slot.ResponseMaxRir is { } maximum && maximum > single ? null : target;
    }

    /// <summary>Formats the response policy set change, load and plain-language effort guidance for a slot.</summary>
    private static string FormatResponseGuidance(StrengthPlanSlotOutputV020 slot, GenerationExerciseV2? generated)
    {
        var parts = new List<string>();
        var hasLoad = generated?.PrescribedLoadKg is > 0m;
        // "Keep the load" is advice only where there is a load; at zero or bodyweight it says nothing.
        var code = slot.ResponseExplanationCode == HoldCode && !hasLoad ? null : slot.ResponseExplanationCode;
        var before = slot.ResponseBeforeWorkingSets ?? slot.Sets;
        var after = slot.ResponseAfterWorkingSets ?? slot.Sets;
        if (code == HoldCode && generated?.PrescribedLoadKg is { } steady)
            parts.Add(UiTextCatalog.Format("Workout_Recommendation_MaintainFormat",
                steady.ToString("0.#", CultureInfo.CurrentCulture)));
        else if (code != CalibrationCode && !string.IsNullOrWhiteSpace(code) && UiTextCatalog.HasKey(code))
        {
            if (IsSetChangeCode(code) && before is { } setPrior && after is { } setNext)
                parts.Add(UiTextCatalog.Format(code, setPrior, setNext));
            else
            {
                parts.Add(UiTextCatalog.Get(code));
                if (before is { } prior && after is { } next && prior != next && !IsSetChangeCode(code))
                    parts.Add(UiTextCatalog.Format("Workout_Generation_SlotSetsChangeFormat", prior, next));
            }
            if (hasLoad && generated?.PrescribedLoadKg is { } load && IsPolicyCode(code))
                parts.Add(UiTextCatalog.Format("Workout_Recommendation_LoadFormat",
                    load.ToString("0.#", CultureInfo.CurrentCulture)));
        }
        else if (before is { } prior && after is { } next && prior != next)
            parts.Add(UiTextCatalog.Format("Workout_Generation_SlotSetsChangeFormat", prior, next));

        var targetRir = slot.ResponseTargetRir ?? slot.RepetitionsInReserve;
        var maxRir = slot.ResponseMaxRir;
        if (targetRir is { } target && maxRir is { } maximum && maximum > target)
            parts.Add(UiTextCatalog.Format("Workout_Recommendation_EffortRangeFormat", target, maximum));
        return string.Join(" ", parts);
    }

    private static bool IsSetChangeCode(string code) => code is
        "Workout_Recommendation_AddSet" or "Workout_Recommendation_ReturnReduce" or
        "Workout_Recommendation_Restore" or "Workout_Recommendation_RecoveryReduce" or
        "Workout_Recommendation_SystemicRecovery";

    private static bool IsPolicyCode(string code) => IsSetChangeCode(code) || code is
        "Workout_Recommendation_Calibration" or "Workout_Recommendation_Hold" or
        "Workout_Recommendation_Earned" or "Workout_Recommendation_Reduce" or
        "Workout_Recommendation_OptionalPersonalSuggestion";

    /// <summary>The slot's reason as text: a catalog key if the server sent one, otherwise the sentence as it stands.</summary>
    private static string ResolveSlotRationale(string? selectionReason)
    {
        if (string.IsNullOrWhiteSpace(selectionReason))
            return string.Empty;

        if (UiTextCatalog.HasKey(selectionReason))
            return UiTextCatalog.Get(selectionReason);

        if (!selectionReason.Contains(' ', StringComparison.Ordinal))
        {
            var selectionReasonKey = $"Workout_Generation_SelectionReason_{selectionReason}";
            if (UiTextCatalog.HasKey(selectionReasonKey))
                return UiTextCatalog.Get(selectionReasonKey);
        }

        return selectionReason.Contains(' ', StringComparison.Ordinal)
            ? selectionReason
            : string.Empty;
    }

    /// <summary>The catalog key for an omitted movement.</summary>
    private static string OmittedMovementKey(StrengthMovementSlotDto movement) => movement switch
    {
        StrengthMovementSlotDto.KneeDominant => "Workout_Generation_MovementKneeOmitted",
        StrengthMovementSlotDto.HipDominant => "Workout_Generation_MovementHipOmitted",
        StrengthMovementSlotDto.UpperPush => "Workout_Generation_MovementUpperPushOmitted",
        StrengthMovementSlotDto.UpperPull => "Workout_Generation_MovementUpperPullOmitted",
        StrengthMovementSlotDto.Trunk => "Workout_Generation_MovementTrunkOmitted",
        StrengthMovementSlotDto.GoalSpecificAccessory => "Workout_Generation_MovementAccessoryOmitted",
        _ => "Workout_Generation_MovementUnavailable"
    };
}
