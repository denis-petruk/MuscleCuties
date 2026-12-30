using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout.Planning.V2;

/// <summary>Where the resolved session minute budget came from.</summary>
public enum DurationSourceV2
{
    Explicit = 0,
    ObservedCompletion = 1,
    EquipmentDefault = 2
}

/// <summary>The resolved strength session budget and its evidence source.</summary>
public sealed record WorkoutDurationResolutionV2(int Minutes, DurationSourceV2 Source);

/// <summary>A completed strength timing, usable only when comparable and interruption-free.</summary>
public sealed record ObservedExerciseTimingV2(
    int ExerciseId,
    StrengthStyleV2 Style,
    DateOnly LocalDate,
    Guid SessionId,
    decimal ObservedSetupSeconds,
    decimal ObservedExecutionSeconds,
    bool InterruptionExcluded,
    bool PrescriptionComplete);

/// <summary>Independent timing components that add up to one session or exercise estimate.</summary>
public sealed record WorkoutTimingBreakdownV2(
    decimal PreparationMinutes,
    decimal SetupMinutes,
    decimal TransitionMinutes,
    decimal WarmupMinutes,
    decimal WorkMinutes,
    decimal RestMinutes,
    decimal UncertaintyMinutes,
    decimal TotalMinutes,
    int WorkingSets,
    int WarmupSets,
    int? SupersetGroupId);

/// <summary>One prescribed movement fed into the shared session timing estimate.</summary>
public sealed record WorkoutTimingExerciseV2(
    ExerciseCatalogItemV2 Item,
    PlannedExercisePrescriptionV2 Dose,
    bool IsPriority,
    int OrderIndex,
    int SupersetGroupId)
{
    /// <summary>The style whose load determines warm-up demand.</summary>
    public StrengthStyleV2 Style { get; init; } = StrengthStyleV2.GeneralStrength;
    /// <summary>The experience whose skill determines warm-up demand; unknown stays conservative.</summary>
    public TrainingExperienceLevel Experience { get; init; } = TrainingExperienceLevel.Unknown;
    /// <summary>Observed setup time for this exercise, bounded against the catalog value.</summary>
    public decimal? ObservedSetupSeconds { get; init; }
}

/// <summary>One deterministic timing estimator shared by generation and ready search.</summary>
public static class WorkoutTimingEstimatorV2
{
    private const decimal SecondsPerMinute = 60m;

    /// <summary>Chooses explicit minutes, then comparable observed completion, then equipment default.</summary>
    public static WorkoutDurationResolutionV2 ResolveDuration(WorkoutGenerationInputV2 input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var styleActivity = input.StrengthStyle switch
        {
            StrengthStyleV2.HighVolumeStrength => WorkoutActivityType.HighVolumeStrength,
            StrengthStyleV2.StrengthHighIntensity => WorkoutActivityType.StrengthHighIntensity,
            _ => WorkoutActivityType.GeneralStrength
        };

        if (input.SessionDurationMinutesByActivity is not null)
        {
            if (input.SessionDurationMinutesByActivity.TryGetValue(styleActivity, out var explicitMinutes) &&
                explicitMinutes > 0)
                return new(explicitMinutes, DurationSourceV2.Explicit);
            if (input.SessionDurationMinutesByActivity.TryGetValue(
                    WorkoutActivityType.GeneralStrength, out var generalMinutes) && generalMinutes > 0)
                return new(generalMinutes, DurationSourceV2.Explicit);
        }

        var observed = (input.PriorExerciseTimings ?? [])
            .Where(timing => timing.Style == input.StrengthStyle &&
                timing.LocalDate < input.AccountLocalDate &&
                timing.InterruptionExcluded &&
                timing.PrescriptionComplete &&
                timing.ObservedSetupSeconds >= 0m &&
                timing.ObservedExecutionSeconds > 0m)
            .GroupBy(timing => timing.SessionId)
            .Select(group => new
            {
                LocalDate = group.Max(timing => timing.LocalDate),
                SessionId = group.Key,
                ObservedSeconds = group.Sum(timing => timing.ObservedSetupSeconds + timing.ObservedExecutionSeconds)
            })
            .OrderByDescending(session => session.LocalDate)
            .ThenByDescending(session => session.SessionId)
            .FirstOrDefault();
        if (observed is not null)
        {
            var observedMinutes = (int)Math.Ceiling(observed.ObservedSeconds / SecondsPerMinute);
            observedMinutes = Math.Clamp(observedMinutes,
                WorkoutPolicyV2.ObservedCompletionMinimumMinutes,
                WorkoutPolicyV2.ObservedCompletionMaximumMinutes);
            return new(observedMinutes, DurationSourceV2.ObservedCompletion);
        }

        var equipmentMinutes = input.EquipmentProfile switch
        {
            Equipment.FullGym => WorkoutPolicyV2.GymEquipmentDefaultMinutes,
            Equipment.HomeDumbbellsBands => WorkoutPolicyV2.HomeEquipmentDefaultMinutes,
            Equipment.Bodyweight => WorkoutPolicyV2.BodyweightEquipmentDefaultMinutes,
            _ => WorkoutPolicyV2.UnknownEquipmentDefaultMinutes
        };
        return new(equipmentMinutes, DurationSourceV2.EquipmentDefault);
    }

    /// <summary>Estimates one movement dose with no session boundary transitions.</summary>
    public static WorkoutTimingBreakdownV2 EstimateExercise(
        ExerciseCatalogItemV2 item,
        StrengthStylePrescriptionSpec style,
        TrainingExperienceLevel experience,
        int workingSets,
        int maxReps,
        int restSeconds,
        int warmupSets,
        decimal? observedSetupSeconds,
        bool isSupersetMember = false)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(style);
        if (item.SetupMinutes < 0m || item.SecondsPerRep < 0)
            throw new ArgumentOutOfRangeException(nameof(item), "Exercise timing must not be negative.");
        if (workingSets < 0 || maxReps < 0 || restSeconds < 0 || warmupSets < 0)
            throw new ArgumentOutOfRangeException(nameof(workingSets), "Working sets, reps, rest and warm-ups must not be negative.");
        if (observedSetupSeconds is < 0m)
            throw new ArgumentOutOfRangeException(nameof(observedSetupSeconds), "Observed setup time must not be negative.");

        var setupMinutes = RoundTiming(ResolveSetupMinutes(item.SetupMinutes, observedSetupSeconds));
        var warmupMinutes = RoundTiming(warmupSets * WarmupSetSeconds(item, style.Style, experience) / SecondsPerMinute);
        var sides = item.IsUnilateral ? 2 : 1;
        var workMinutes = RoundTiming(workingSets * maxReps * item.SecondsPerRep * sides / SecondsPerMinute);
        var restMinutes = RoundTiming(Math.Max(0, workingSets - 1) * restSeconds / SecondsPerMinute);
        var beforeUncertainty = setupMinutes + warmupMinutes + workMinutes + restMinutes;
        var uncertaintyMinutes = RoundTiming(beforeUncertainty * WorkoutPolicyV2.TimingUncertaintyFactor);
        return new(
            PreparationMinutes: 0m,
            SetupMinutes: setupMinutes,
            TransitionMinutes: 0m,
            WarmupMinutes: warmupMinutes,
            WorkMinutes: workMinutes,
            RestMinutes: restMinutes,
            UncertaintyMinutes: uncertaintyMinutes,
            TotalMinutes: beforeUncertainty + uncertaintyMinutes,
            WorkingSets: workingSets,
            WarmupSets: warmupSets,
            SupersetGroupId: null);
    }

    /// <summary>Estimates one session with transitions, shared superset rest and uncertainty once.</summary>
    public static WorkoutTimingBreakdownV2 EstimateSession(
        IEnumerable<WorkoutTimingExerciseV2> exercises,
        int preparationMinutes)
    {
        ArgumentNullException.ThrowIfNull(exercises);
        if (preparationMinutes < 0)
            throw new ArgumentOutOfRangeException(nameof(preparationMinutes), "Preparation time must not be negative.");

        var ordered = exercises.OrderBy(exercise => exercise.OrderIndex)
            .ThenBy(exercise => exercise.Item.ExerciseId)
            .ToArray();

        decimal setup = 0m, transition = 0m, warmup = 0m, work = 0m, rest = 0m, savedRest = 0m; // rounded after aggregation
        var workingSets = 0;
        var warmupSets = 0;
        int? firstSupersetGroup = null;
        ExerciseCatalogItemV2? previous = null;

        foreach (var exercise in ordered)
        {
            var estimate = EstimateExercise(
                exercise.Item,
                WorkoutPolicyV2.GetStyleSpec(exercise.Style),
                exercise.Experience,
                exercise.Dose.WorkingSets,
                exercise.Dose.MaxRepetitions,
                exercise.Dose.RestSeconds,
                exercise.Dose.WarmUpSets,
                exercise.ObservedSetupSeconds,
                exercise.SupersetGroupId > 0);
            setup += estimate.SetupMinutes;
            warmup += estimate.WarmupMinutes;
            work += estimate.WorkMinutes;
            rest += estimate.RestMinutes;
            workingSets += exercise.Dose.WorkingSets;
            warmupSets += exercise.Dose.WarmUpSets;
            if (exercise.SupersetGroupId > 0)
                firstSupersetGroup ??= exercise.SupersetGroupId;

            if (previous is not null)
                transition += TransitionMinutes(previous, exercise.Item);
            previous = exercise.Item;
        }

        foreach (var group in ordered.Where(exercise => exercise.SupersetGroupId > 0)
            .GroupBy(exercise => exercise.SupersetGroupId))
        {
            var members = group.ToArray();
            var rounds = members.Select(member => Math.Max(0, member.Dose.WorkingSets - 1)).ToArray();
            var maxRounds = rounds.Length == 0 ? 0 : rounds.Max();
            for (var round = 1; round <= maxRounds; round++)
            {
                var active = Enumerable.Range(0, members.Length)
                    .Where(index => rounds[index] >= round)
                    .Select(index => (decimal)members[index].Dose.RestSeconds)
                    .ToArray();
                if (active.Length > 1)
                    savedRest += (active.Sum() - active.Max()) / SecondsPerMinute;
            }
        }

        setup = RoundTiming(setup);
        transition = RoundTiming(transition);
        warmup = RoundTiming(warmup);
        work = RoundTiming(work);
        rest = RoundTiming(rest - RoundTiming(savedRest));
        var beforeUncertainty = preparationMinutes + setup + transition + warmup + work + rest;
        var uncertainty = RoundTiming(beforeUncertainty * WorkoutPolicyV2.TimingUncertaintyFactor);
        return new(
            PreparationMinutes: preparationMinutes,
            SetupMinutes: setup,
            TransitionMinutes: transition,
            WarmupMinutes: warmup,
            WorkMinutes: work,
            RestMinutes: rest,
            UncertaintyMinutes: uncertainty,
            TotalMinutes: beforeUncertainty + uncertainty,
            WorkingSets: workingSets,
            WarmupSets: warmupSets,
            SupersetGroupId: firstSupersetGroup);
    }

    /// <summary>Estimates one ready movement, including movement transition, warm-ups, rests and uncertainty.</summary>
    public static decimal EstimateReadyMovementSeconds(decimal setupMinutes, decimal warmupSetSeconds,
        int warmupSets, int workingSets, decimal workSecondsPerSet, int sides, int restSeconds)
    {
        if (setupMinutes < 0m || warmupSetSeconds < 0m || warmupSets < 0 || workingSets <= 0 ||
            workSecondsPerSet <= 0m || sides <= 0 || restSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(workingSets), "Ready timing inputs must be non-negative and positive where required.");
        var setup = RoundTiming(setupMinutes);
        var transition = RoundTiming(WorkoutPolicyV2.BaseTransitionMinutes);
        var warmup = RoundTiming(warmupSets * warmupSetSeconds / SecondsPerMinute);
        var work = RoundTiming(workingSets * workSecondsPerSet * sides / SecondsPerMinute);
        var rest = RoundTiming(Math.Max(0, workingSets - 1) * restSeconds / SecondsPerMinute);
        var beforeUncertainty = setup + transition + warmup + work + rest;
        var uncertainty = RoundTiming(beforeUncertainty * WorkoutPolicyV2.TimingUncertaintyFactor);
        return (beforeUncertainty + uncertainty) * SecondsPerMinute;
    }

    /// <summary>Load, skill and compound-demand based warm-up seconds for one warm-up set.</summary>
    public static decimal WarmupSetSeconds(
        ExerciseCatalogItemV2 item,
        StrengthStyleV2 style,
        TrainingExperienceLevel experience)
    {
        ArgumentNullException.ThrowIfNull(item);
        var baseSeconds = !item.IsCompound
            ? WorkoutPolicyV2.WarmupSetSecondsIsolation
            : style == StrengthStyleV2.StrengthHighIntensity
                ? WorkoutPolicyV2.WarmupSetSecondsHighIntensityCompound
                : WorkoutPolicyV2.WarmupSetSecondsCompound;
        return experience is TrainingExperienceLevel.Beginner or TrainingExperienceLevel.Unknown
            ? baseSeconds + WorkoutPolicyV2.WarmupSkillExtraSeconds
            : baseSeconds;
    }

    private static decimal RoundTiming(decimal value) =>
        decimal.Round(value, 8, MidpointRounding.ToZero);

    private static decimal ResolveSetupMinutes(decimal catalogSetupMinutes, decimal? observedSetupSeconds)
    {
        if (observedSetupSeconds is null)
            return catalogSetupMinutes;

        var observedMinutes = observedSetupSeconds.Value / SecondsPerMinute;
        var lower = Math.Max(0m, catalogSetupMinutes - WorkoutPolicyV2.ObservedSetupMaxDecreaseMinutes);
        var upper = catalogSetupMinutes + WorkoutPolicyV2.ObservedSetupMaxIncreaseMinutes;
        return Math.Clamp(observedMinutes, lower, upper);
    }

    private static decimal TransitionMinutes(ExerciseCatalogItemV2 previous, ExerciseCatalogItemV2 next)
    {
        var minutes = WorkoutPolicyV2.BaseTransitionMinutes;
        var sameEquipment = previous.RequiredEquipment.SetEquals(next.RequiredEquipment);
        if (!sameEquipment)
            minutes += WorkoutPolicyV2.StationChangeExtraMinutes;
        else if (previous.ExerciseId != next.ExerciseId &&
            !(previous.IsBodyweightOnly && next.IsBodyweightOnly))
            minutes += WorkoutPolicyV2.WeightChangeExtraMinutes;
        return minutes;
    }
}
