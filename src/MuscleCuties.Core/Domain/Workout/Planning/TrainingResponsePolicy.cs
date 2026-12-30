namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>One deterministic response policy for generation and live session advice.</summary>
public static class TrainingResponsePolicy
{
    public const string PolicyVersion = "MC-TRAINING-RESPONSE-1.0";

    public const string CalibrationExplanationCode = "Workout_Recommendation_Calibration";
    public const string HoldExplanationCode = "Workout_Recommendation_Hold";
    public const string EarnedExplanationCode = "Workout_Recommendation_Earned";
    public const string ReduceExplanationCode = "Workout_Recommendation_Reduce";
    public const string AddSetExplanationCode = "Workout_Recommendation_AddSet";
    public const string ReturnReduceExplanationCode = "Workout_Recommendation_ReturnReduce";
    public const string RestoreExplanationCode = "Workout_Recommendation_Restore";
    public const string RecoveryReduceExplanationCode = "Workout_Recommendation_RecoveryReduce";
    public const string SystemicRecoveryExplanationCode = "Workout_Recommendation_SystemicRecovery";
    public const string OptionalPersonalSuggestionExplanationCode = "Workout_Recommendation_OptionalPersonalSuggestion";

    public const int AbsenceSetFactorNumerator = 2;
    public const int AbsenceSetFactorDenominator = 3;
    public const int MinimumWorkingSets = 1;
    public const int MaximumWorkingSets = 5;
    public const int PlateauMinimumExposures = 3;
    public const int PlateauMinimumDays = 21;
    public const int RegressionMinimumExposures = 2;
    public const int SystemicDeclineMinimumExercises = 2;

    public const int TrialReturnRirMinimum = 3;
    public const int TrialReturnRirMaximum = 4;
    public const int BeginnerRirMinimum = 2;
    public const int BeginnerRirMaximum = 3;
    public const int FamiliarRirMinimum = 1;
    public const int FamiliarRirMaximum = 3;

    /// <summary>Returns the next load, set and effort decision for every exercise in one session.</summary>
    public static TrainingResponseSessionDecision EvaluateSession(TrainingResponseSessionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var exercises = (input.Exercises ?? []).ToArray();
        var invalid = IsInvalidInput(exercises);
        var safetyHold = input.HasUnresolvedPainOrSafetyStop || invalid;
        var prescribed = exercises.Select(item => SafeWorkingSets(item?.Prescription?.WorkingSets ?? 0)).ToArray();
        var before = prescribed.Sum();
        var effort = exercises.Select(item => EffortFor(input, item?.Prescription?.TargetRir ?? 0)).ToArray();

        if (safetyHold)
        {
            var safePlan = BuildSetPlan(exercises, prescribed, prescribed, HoldExplanationCode);
            return BuildDecision(input, exercises, safePlan, safetyHold: true, invalid: invalid, effort);
        }

        var analyses = exercises.Select(item => Analyze(item, input)).ToArray();
        var returning = input.ReturningAfterDetraining;
        var systemic = analyses.Count(analysis => analysis.RepeatedRegression) >= SystemicDeclineMinimumExercises;
        var poorRecovery = !input.RecoveryAdequate;

        if (returning || systemic)
        {
            var explanation = returning ? ReturnReduceExplanationCode : SystemicRecoveryExplanationCode;
            var target = Math.Max(ActiveCount(prescribed), (int)Math.Floor(before * (decimal)AbsenceSetFactorNumerator / AbsenceSetFactorDenominator));
            var allocation = ReduceAllocation(exercises, prescribed, target);
            var plan = BuildSetPlan(exercises, prescribed, allocation, explanation);
            return BuildSessionOverride(input, exercises, plan, allocation, effort, explanation, TrainingResponseAction.ReduceRecoveryDemand);
        }

        if (poorRecovery)
        {
            var optionalIndex = Enumerable.Range(0, exercises.Length)
                .Where(index => prescribed[index] > 1 && exercises[index] is not null && exercises[index].Prescription.IsOptional)
                .OrderByDescending(index => prescribed[index])
                .ThenBy(index => index)
                .Select(index => (int?)index)
                .FirstOrDefault();
            if (optionalIndex is { } chosen)
            {
                var allocation = prescribed.ToArray();
                allocation[chosen] = Math.Max(MinimumWorkingSets, allocation[chosen] - 1);
                var plan = BuildSetPlan(exercises, prescribed, allocation, RecoveryReduceExplanationCode);
                var decisions = new List<TrainingResponseDecision>(exercises.Length);
                for (var index = 0; index < exercises.Length; index++)
                {
                    var item = exercises[index];
                    if (item is null)
                    {
                        decisions.Add(InvalidDecision(index, 0, effort[index]));
                        continue;
                    }
                    var holdsLoad = HoldLoad(item);
                    decisions.Add(index == chosen
                        ? new TrainingResponseDecision(item.Exercise.ExerciseId, TrainingResponseAction.ReduceRecoveryDemand,
                            holdsLoad.Load, allocation[index], item.Prescription.BaselineWorkingSets, effort[index].Target,
                            effort[index].Maximum, RecoveryReduceExplanationCode)
                        : DecisionFor(item, allocation[index], holdsLoad.Load, holdsLoad.Action, HoldExplanationCode, effort[index]));
                }
                var suggestion = OptionalSuggestionFor(input);
                return new TrainingResponseSessionDecision(PolicyVersion, decisions, plan, suggestion);
            }

            var recoveryHoldAllocation = prescribed.ToArray();
            var recoveryHoldPlan = BuildSetPlan(exercises, prescribed, recoveryHoldAllocation, HoldExplanationCode);
            var holdDecisions = exercises.Select((item, index) =>
            {
                if (item is null) return InvalidDecision(index, 0, effort[index]);
                var holdsLoad = HoldLoad(item);
                return DecisionFor(item, recoveryHoldAllocation[index], holdsLoad.Load, holdsLoad.Action, HoldExplanationCode, effort[index]);
            }).ToArray();
            return new TrainingResponseSessionDecision(PolicyVersion, holdDecisions, recoveryHoldPlan, OptionalSuggestionFor(input));
        }

        var baselineTotal = exercises.Sum(item => BaselineFor(item));
        var canRestore = baselineTotal > before && input.RecoveryAdequate &&
            analyses.Any(analysis => analysis.Comparable.Count > 0 && analysis.LatestMeetsMinimum);
        if (canRestore)
        {
            var delta = baselineTotal - before;
            var target = Math.Min(baselineTotal, before + Math.Max(1, (delta + 1) / 2));
            var allocation = RestoreAllocation(exercises, prescribed, target);
            var plan = BuildSetPlan(exercises, prescribed, allocation, RestoreExplanationCode);
            return BuildSessionOverride(input, exercises, plan, allocation, effort, RestoreExplanationCode, TrainingResponseAction.RestoreDemand);
        }

        var normalDecisions = new List<TrainingResponseDecision>(exercises.Length);
        var normalAllocation = prescribed.ToArray();
        var plateauIndex = -1;
        for (var index = 0; index < exercises.Length; index++)
        {
            var item = exercises[index];
            if (item is null)
            {
                normalDecisions.Add(InvalidDecision(index, 0, effort[index]));
                continue;
            }
            var analysis = analyses[index];
            var decision = EvaluateExercise(item, analysis, effort[index], input);
            if (decision.Action == TrainingResponseAction.AddTargetSet)
            {
                if (plateauIndex < 0)
                {
                    plateauIndex = index;
                    normalAllocation[index] = Math.Min(MaximumWorkingSets, normalAllocation[index] + 1);
                    decision = decision with { WorkingSets = normalAllocation[index] };
                }
                else
                {
                    decision = DecisionFor(item, normalAllocation[index], decision.PrescribedLoadKg,
                        TrainingResponseAction.Hold, HoldExplanationCode, effort[index]);
                }
            }
            else if (decision.WorkingSets != normalAllocation[index])
            {
                decision = decision with { WorkingSets = normalAllocation[index] };
            }
            normalDecisions.Add(decision);
        }

        var normalPlan = plateauIndex >= 0
            ? BuildSetPlan(exercises, prescribed, normalAllocation, AddSetExplanationCode)
            : BuildSetPlan(exercises, prescribed, normalAllocation, HoldExplanationCode);
        return new TrainingResponseSessionDecision(PolicyVersion, normalDecisions, normalPlan, OptionalSuggestionFor(input));
    }

    private static TrainingResponseSessionDecision BuildDecision(
        TrainingResponseSessionInput input,
        TrainingResponseExerciseInput?[] exercises,
        TrainingResponseSetPlan plan,
        bool safetyHold,
        bool invalid,
        (int Target, int Maximum)[] effort)
    {
        var decisions = new List<TrainingResponseDecision>(exercises.Length);
        for (var index = 0; index < exercises.Length; index++)
        {
            var item = exercises[index];
            if (item is null)
            {
                decisions.Add(InvalidDecision(index, 0, effort[index]));
                continue;
            }
            var load = (item.Prescription is null || invalid) ? null : HoldLoad(item).Load;
            if (safetyHold && item.Exercise is not null && item.Exercise.IsBodyweightOnly) load = 0m;
            decisions.Add(new TrainingResponseDecision(item.Exercise?.ExerciseId ?? 0, TrainingResponseAction.Hold,
                load, plan.WorkingSetsByExerciseId.GetValueOrDefault(item.Exercise?.ExerciseId ?? 0, 0),
                item.Prescription?.BaselineWorkingSets, effort[index].Target, effort[index].Maximum, HoldExplanationCode));
        }
        return new TrainingResponseSessionDecision(PolicyVersion, decisions, plan,
            safetyHold || invalid ? null : OptionalSuggestionFor(input));
    }

    private static TrainingResponseSessionDecision BuildSessionOverride(
        TrainingResponseSessionInput input,
        TrainingResponseExerciseInput?[] exercises,
        TrainingResponseSetPlan plan,
        int[] allocation,
        (int Target, int Maximum)[] effort,
        string explanation,
        TrainingResponseAction action)
    {
        var decisions = new List<TrainingResponseDecision>(exercises.Length);
        for (var index = 0; index < exercises.Length; index++)
        {
            var item = exercises[index];
            if (item is null)
            {
                decisions.Add(InvalidDecision(index, 0, effort[index]));
                continue;
            }
            var holdsLoad = HoldLoad(item);
            var appliedAction = action;
            var appliedExplanation = explanation;
            if (holdsLoad.Action == TrainingResponseAction.Calibrate)
            {
                appliedAction = TrainingResponseAction.Calibrate;
                appliedExplanation = CalibrationExplanationCode;
            }
            if (item.Exercise.IsBodyweightOnly)
            {
                holdsLoad = (0m, TrainingResponseAction.Hold);
                if (appliedAction == TrainingResponseAction.Calibrate) appliedAction = TrainingResponseAction.Hold;
            }
            decisions.Add(new TrainingResponseDecision(item.Exercise.ExerciseId, appliedAction, holdsLoad.Load,
                allocation[index], item.Prescription.BaselineWorkingSets, effort[index].Target, effort[index].Maximum,
                appliedExplanation));
        }
        return new TrainingResponseSessionDecision(PolicyVersion, decisions, plan, OptionalSuggestionFor(input));
    }

    private static TrainingResponseDecision EvaluateExercise(
        TrainingResponseExerciseInput item,
        ExerciseAnalysis analysis,
        (int Target, int Maximum) effort,
        TrainingResponseSessionInput input)
    {
        var exercise = item.Exercise;
        var prescription = item.Prescription;
        var baseline = prescription.BaselineWorkingSets;
        if (exercise.IsBodyweightOnly && analysis.CurrentLoad is null or 0m)
        {
            return new TrainingResponseDecision(exercise.ExerciseId, TrainingResponseAction.Hold, 0m,
                prescription.WorkingSets, baseline, effort.Target, effort.Maximum, HoldExplanationCode);
        }

        if (analysis.CurrentLoad is null or <= 0m && !exercise.IsBodyweightOnly)
        {
            return new TrainingResponseDecision(exercise.ExerciseId, TrainingResponseAction.Calibrate, null,
                prescription.WorkingSets, baseline, effort.Target, effort.Maximum, CalibrationExplanationCode);
        }

        var currentLoad = analysis.CurrentLoad ?? 0m;
        if (analysis.Comparable.Count == 0)
            return new TrainingResponseDecision(exercise.ExerciseId, TrainingResponseAction.Hold, currentLoad,
                prescription.WorkingSets, baseline, effort.Target, effort.Maximum, HoldExplanationCode);

        var latest = analysis.Comparable[0];
        if (analysis.RepeatedRegression && analysis.HasIncrement && currentLoad > 0m)
        {
            var reduced = Math.Max(0m, currentLoad - exercise.LoadIncrementKg!.Value);
            return new TrainingResponseDecision(exercise.ExerciseId, TrainingResponseAction.DecreaseLoad, reduced,
                prescription.WorkingSets, baseline, effort.Target, effort.Maximum, ReduceExplanationCode);
        }

        if (analysis.RepeatedRegression)
            return new TrainingResponseDecision(exercise.ExerciseId, TrainingResponseAction.Hold, currentLoad,
                prescription.WorkingSets, baseline, effort.Target, effort.Maximum, HoldExplanationCode);

        if (analysis.QualifiesTop && analysis.PreviousQualifiesTop && analysis.HasIncrement &&
            !exercise.IsBodyweightOnly)
        {
            return new TrainingResponseDecision(exercise.ExerciseId, TrainingResponseAction.IncreaseLoad,
                currentLoad + exercise.LoadIncrementKg!.Value, prescription.WorkingSets, baseline, effort.Target,
                effort.Maximum, EarnedExplanationCode);
        }

        if (IsWeak(latest, exercise))
            return new TrainingResponseDecision(exercise.ExerciseId, TrainingResponseAction.Hold, currentLoad,
                prescription.WorkingSets, baseline, effort.Target, effort.Maximum, HoldExplanationCode);

        if (input.RecoveryAdequate && analysis.IsPlateau && prescription.WorkingSets < MaximumWorkingSets)
            return new TrainingResponseDecision(exercise.ExerciseId, TrainingResponseAction.AddTargetSet, currentLoad,
                prescription.WorkingSets, baseline, effort.Target, effort.Maximum, AddSetExplanationCode);

        return new TrainingResponseDecision(exercise.ExerciseId, TrainingResponseAction.Hold, currentLoad,
            prescription.WorkingSets, baseline, effort.Target, effort.Maximum, HoldExplanationCode);
    }

    private static ExerciseAnalysis Analyze(TrainingResponseExerciseInput? item, TrainingResponseSessionInput input)
    {
        if (item?.Exercise is null || item.Prescription is null)
            return ExerciseAnalysis.Empty;

        var exercise = item.Exercise;
        var ordered = (item.Exposures ?? [])
            .OrderByDescending(exposure => exposure?.CompletedAtUtc ?? DateTimeOffset.MinValue)
            .ThenByDescending(exposure => exposure?.LocalDate ?? DateOnly.MinValue)
            .ThenByDescending(exposure => exposure?.SessionId ?? Guid.Empty)
            .ToArray();
        var structural = new List<TrainingResponseExposure>();
        foreach (var exposure in ordered)
        {
            if (!IsStructurallyComparable(exposure, item)) break;
            structural.Add(exposure!);
        }

        decimal? currentLoad = item.CurrentLoadKg;
        if (currentLoad is null && structural.Count > 0)
            currentLoad = structural[0].Sets[0].LoadKg;
        if (exercise.IsBodyweightOnly && currentLoad is null)
            currentLoad = 0m;

        if (currentLoad is null or <= 0m && !exercise.IsBodyweightOnly)
            return ExerciseAnalysis.WithLoad(currentLoad);

        var comparable = new List<TrainingResponseExposure>();
        foreach (var exposure in structural)
        {
            if (!AllLoadsEqual(exposure, currentLoad!.Value))
                break;
            comparable.Add(exposure);
        }

        if (comparable.Count == 0)
            return ExerciseAnalysis.WithLoad(currentLoad);

        var latest = comparable[0];
        var latestBelow = IsBelowMinimum(latest, exercise);
        var latestTechnique = latest.Sets.All(set => set.TechniqueAcceptable);
        var latestTop = QualifiesTop(latest, exercise);
        var priorTop = comparable.Count > 1 && QualifiesTop(comparable[1], exercise);
        var repeatedRegression = comparable.Count >= RegressionMinimumExposures &&
            comparable.Take(RegressionMinimumExposures).All(exposure =>
                exposure.Sets.All(set => set.TechniqueAcceptable) && IsBelowMinimum(exposure, exercise));
        var plateau = comparable.Count >= PlateauMinimumExposures &&
            input.RecoveryAdequate &&
            comparable.Take(PlateauMinimumExposures).All(exposure =>
                !IsBelowMinimum(exposure, exercise) &&
                exposure.Sets.All(set => set.TechniqueAcceptable) &&
                !QualifiesTop(exposure, exercise)) &&
            comparable[0].LocalDate.DayNumber - comparable[PlateauMinimumExposures - 1].LocalDate.DayNumber >= PlateauMinimumDays;
        var latestMeetsMinimum = latestTechnique && !latestBelow;

        _ = latestBelow;
        _ = latestTechnique;
        return new ExerciseAnalysis(currentLoad, comparable, latestTop, priorTop, repeatedRegression,
            plateau, latestMeetsMinimum, exercise.LoadIncrementKg is > 0m);
    }

    private static bool IsInvalidInput(TrainingResponseExerciseInput?[] exercises)
    {
        var ids = new HashSet<int>();
        foreach (var item in exercises)
        {
            if (item?.Exercise is null || item.Prescription is null) return true;
            var exercise = item.Exercise;
            var prescription = item.Prescription;
            if (exercise.ExerciseId <= 0 || !ids.Add(exercise.ExerciseId)) return true;
            if (exercise.EquipmentCodes is null || prescription.WorkingSets <= 0 ||
                prescription.WorkingSets > MaximumWorkingSets ||
                prescription.MinReps <= 0 || prescription.MaxReps < prescription.MinReps ||
                prescription.TargetRir < 0 || prescription.RestSeconds < 0 || prescription.OrderIndex < 0)
                return true;
            if (prescription.BaselineWorkingSets is < 0 or > MaximumWorkingSets) return true;
            if (item.CurrentLoadKg is < 0m || exercise.LoadIncrementKg is < 0m) return true;
        }
        return false;
    }

    private static bool IsStructurallyComparable(TrainingResponseExposure? exposure, TrainingResponseExerciseInput input)
    {
        if (exposure is null || input.Exercise is null || input.Prescription is null) return false;
        var exercise = input.Exercise;
        var prescription = input.Prescription;
        if (exposure.ExerciseId != exercise.ExerciseId || exposure.IsDeload || !exposure.PrescriptionComplete ||
            exposure.IsOptional != prescription.IsOptional || exposure.PrescribedSets != prescription.WorkingSets ||
            exposure.MinReps != prescription.MinReps || exposure.MaxReps != prescription.MaxReps ||
            exposure.TargetRir != prescription.TargetRir || exposure.RestSeconds != prescription.RestSeconds ||
            exposure.OrderIndex != prescription.OrderIndex ||
            !string.Equals(exposure.SlotId ?? string.Empty, prescription.SlotId ?? string.Empty, StringComparison.Ordinal))
            return false;
        if (exposure.EquipmentCodes is null || exercise.EquipmentCodes is null ||
            exposure.EquipmentCodes.Count == 0 || exercise.EquipmentCodes.Count == 0 ||
            !exposure.EquipmentCodes.SequenceEqual(exercise.EquipmentCodes, StringComparer.Ordinal))
            return false;
        if (exposure.Sets is null || exposure.Sets.Count != exposure.PrescribedSets || exposure.PrescribedSets <= 0)
            return false;
        var numbers = exposure.Sets.Where(set => set is not null).Select(set => set.Number).OrderBy(number => number).ToArray();
        if (numbers.Length != exposure.PrescribedSets ||
            !numbers.SequenceEqual(Enumerable.Range(1, exposure.PrescribedSets)))
            return false;
        foreach (var set in exposure.Sets)
        {
            if (set is null || set.Reps < 0 || set.LoadKg < 0m || set.Rir is < 0 ||
                exercise.IsBodyweightOnly && set.LoadKg != 0m ||
                !exercise.IsBodyweightOnly && set.LoadKg <= 0m)
                return false;
            if (exercise.IsUnilateral && (!set.LeftReps.HasValue || !set.RightReps.HasValue ||
                set.LeftReps <= 0 || set.RightReps <= 0))
                return false;
        }
        return true;
    }

    private static bool AllLoadsEqual(TrainingResponseExposure exposure, decimal currentLoad) =>
        exposure.Sets.All(set => set.LoadKg == currentLoad);

    private static bool QualifiesTop(TrainingResponseExposure exposure, TrainingResponseExercise exercise)
    {
        var rirFloor = Math.Max(0, exposure.TargetRir - 1);
        return exposure.Sets.All(set =>
            set.TechniqueAcceptable &&
            EffectiveReps(set, exercise.IsUnilateral) >= exposure.MaxReps &&
            (!set.Rir.HasValue || set.Rir.Value >= rirFloor));
    }

    private static bool IsBelowMinimum(TrainingResponseExposure exposure, TrainingResponseExercise exercise) =>
        exposure.Sets.Any(set => EffectiveReps(set, exercise.IsUnilateral) < exposure.MinReps);

    private static bool IsWeak(TrainingResponseExposure exposure, TrainingResponseExercise exercise)
    {
        var rirFloor = Math.Max(0, exposure.TargetRir - 1);
        return exposure.Sets.Any(set =>
            !set.TechniqueAcceptable ||
            EffectiveReps(set, exercise.IsUnilateral) < exposure.MinReps ||
            set.Rir.HasValue && set.Rir.Value < rirFloor);
    }

    private static int EffectiveReps(TrainingResponseSet set, bool isUnilateral) =>
        isUnilateral && set.LeftReps.HasValue && set.RightReps.HasValue
            ? Math.Min(set.LeftReps.Value, set.RightReps.Value)
            : set.Reps;

    private static (decimal? Load, TrainingResponseAction Action) HoldLoad(TrainingResponseExerciseInput item)
    {
        if (item.Exercise.IsBodyweightOnly) return (0m, TrainingResponseAction.Hold);
        if (item.CurrentLoadKg is null or <= 0m) return (null, TrainingResponseAction.Calibrate);
        return (item.CurrentLoadKg, TrainingResponseAction.Hold);
    }

    private static TrainingResponseDecision DecisionFor(
        TrainingResponseExerciseInput item,
        int workingSets,
        decimal? load,
        TrainingResponseAction action,
        string explanation,
        (int Target, int Maximum) effort) =>
        new(item.Exercise.ExerciseId, action, load, workingSets, item.Prescription.BaselineWorkingSets,
            effort.Target, effort.Maximum, explanation);

    private static TrainingResponseDecision InvalidDecision(int index, int workingSets, (int Target, int Maximum) effort) =>
        new(index, TrainingResponseAction.Hold, null, workingSets, null, effort.Target, effort.Maximum, HoldExplanationCode);

    private static TrainingResponseOptionalSuggestion? OptionalSuggestionFor(TrainingResponseSessionInput input) =>
        input.ConsentAllowsOptionalCycleSuggestion && input.HasRepeatedReliableCycleEvidence &&
        !input.CycleSafetyConcern && !input.HasUnresolvedPainOrSafetyStop
            ? new TrainingResponseOptionalSuggestion(OptionalPersonalSuggestionExplanationCode)
            : null;

    private static (int Target, int Maximum) EffortFor(TrainingResponseSessionInput input, int targetRir)
    {
        if (input.ReturningAfterDetraining)
            return (TrialReturnRirMinimum, TrialReturnRirMaximum);
        if (input.IsBeginner)
            return (Math.Clamp(targetRir, BeginnerRirMinimum, BeginnerRirMaximum), BeginnerRirMaximum);
        return (Math.Clamp(targetRir, FamiliarRirMinimum, FamiliarRirMaximum), FamiliarRirMaximum);
    }

    private static int SafeWorkingSets(int sets) => sets <= 0 ? 0 : Math.Min(sets, MaximumWorkingSets);

    private static int ActiveCount(int[] prescribed) => prescribed.Count(sets => sets > 0);

    private static int BaselineFor(TrainingResponseExerciseInput? item) =>
        item?.Prescription?.BaselineWorkingSets is { } baseline
            ? SafeWorkingSets(baseline)
            : SafeWorkingSets(item?.Prescription?.WorkingSets ?? 0);

    private static int[] ReduceAllocation(
        TrainingResponseExerciseInput?[] exercises,
        int[] prescribed,
        int target)
    {
        var allocation = prescribed.Select(sets => sets > 0 ? MinimumWorkingSets : 0).ToArray();
        var remaining = Math.Max(0, target - allocation.Sum());
        while (remaining > 0)
        {
            var candidate = Enumerable.Range(0, exercises.Length)
                .Where(index => allocation[index] > 0 && allocation[index] < prescribed[index] &&
                    exercises[index] is not null)
                .OrderBy(index => exercises[index]!.Prescription.IsOptional)
                .ThenByDescending(index => exercises[index]!.Exercise.IsCompound)
                .ThenBy(index => allocation[index])
                .ThenBy(index => index)
                .Select(index => (int?)index)
                .FirstOrDefault();
            if (candidate is not { } chosen) break;
            allocation[chosen]++;
            remaining--;
        }
        return allocation;
    }

    private static int[] RestoreAllocation(
        TrainingResponseExerciseInput?[] exercises,
        int[] prescribed,
        int target)
    {
        var allocation = prescribed.ToArray();
        var remaining = Math.Max(0, target - allocation.Sum());
        while (remaining > 0)
        {
            var candidate = Enumerable.Range(0, exercises.Length)
                .Where(index => allocation[index] > 0 && exercises[index] is not null &&
                    allocation[index] < Math.Min(MaximumWorkingSets, BaselineFor(exercises[index])))
                .OrderBy(index => exercises[index]!.Prescription.IsOptional)
                .ThenByDescending(index => exercises[index]!.Exercise.IsCompound)
                .ThenByDescending(index => exercises[index]!.Exercise.IsGluteDominant)
                .ThenBy(index => allocation[index])
                .ThenBy(index => index)
                .Select(index => (int?)index)
                .FirstOrDefault();
            if (candidate is not { } chosen) break;
            allocation[chosen]++;
            remaining--;
        }
        return allocation;
    }

    private static TrainingResponseSetPlan BuildSetPlan(
        TrainingResponseExerciseInput?[] exercises,
        int[] prescribed,
        int[] allocation,
        string explanation)
    {
        var byExercise = new Dictionary<int, int>();
        for (var index = 0; index < exercises.Length; index++)
        {
            var id = exercises[index]?.Exercise?.ExerciseId ?? index;
            byExercise.TryAdd(id, allocation[index]);
        }
        return new TrainingResponseSetPlan(prescribed.Sum(), allocation.Sum(), explanation, byExercise);
    }

    private sealed record ExerciseAnalysis(
        decimal? CurrentLoad,
        IReadOnlyList<TrainingResponseExposure> Comparable,
        bool QualifiesTop,
        bool PreviousQualifiesTop,
        bool RepeatedRegression,
        bool IsPlateau,
        bool LatestMeetsMinimum,
        bool HasIncrement)
    {
        internal static ExerciseAnalysis Empty { get; } = new(null, [], false, false, false, false, false, false);

        internal static ExerciseAnalysis WithLoad(decimal? load) => new(load, [], false, false, false, false, false, false);
    }
}
