using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Exercise;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;

namespace MuscleCuties.UI.Services.Workout;

/// <summary>Turns a session DTO into the activity blocks and exercise cards the session screen binds,</summary>
/// including the per-set rows and their numbering.</summary>
internal static class WorkoutSessionPresentationMapper
{
    /// <summary>Builds the blocks in plan order. A plan without activity blocks is shown as one block, and a plan</summary>
    /// with neither blocks nor exercises maps to nothing rather than an empty section.</summary>
    public static IReadOnlyList<WorkoutActivitySectionItem> MapActivities(WorkoutSessionDetailDto detail)
    {
        var exercises = detail.Exercises.Select(exercise => MapExercise(exercise, detail)).ToArray();
        var byId = exercises.ToDictionary(item => item.WorkoutDayExerciseId);
        if (detail.Activities.Count == 0)
        {
            if (exercises.Length == 0) return [];
            var tag = exercises[0].ActivityTag;
            return
            [
                new WorkoutActivitySectionItem
                {
                    OrderIndex = 1,
                    TotalActivities = 1,
                    Tag = tag,
                    Title = detail.Title,
                    Subtitle = detail.Subtitle,
                    ActivityBackground = WorkoutPresentationPalette.Background(tag),
                    ActivityTextColor = WorkoutPresentationPalette.Text(tag),
                    Exercises = new ObservableCollection<WorkoutExerciseItem>(exercises)
                }
            ];
        }

        return detail.Activities.Select(activity => new WorkoutActivitySectionItem
        {
            OrderIndex = activity.OrderIndex,
            TotalActivities = activity.TotalActivities,
            Tag = activity.Tag,
            Title = activity.Title,
            Subtitle = activity.Subtitle,
            MetricText = activity.MetricText,
            SummaryText = activity.SummaryText,
            Prescription = activity.Prescription,
            ActivityType = activity.ActivityType,
            ActivityBackground = WorkoutPresentationPalette.Background(activity.Tag),
            ActivityTextColor = WorkoutPresentationPalette.Text(activity.Tag),
            Exercises = new ObservableCollection<WorkoutExerciseItem>(
                activity.WorkoutDayExerciseIds
                    .Where(byId.ContainsKey)
                    .Select(id => byId[id]))
        }).ToArray();
    }

    /// <summary>Builds one exercise card: its planned values, its metric fields, and its sets renumbered by kind
    /// so a warm-up never hides "working set 1".</summary>
    private static WorkoutExerciseItem MapExercise(WorkoutExerciseDetailDto source, WorkoutSessionDetailDto detail)
    {
        var displaySets = source.RecommendationSets is > 0 ? source.RecommendationSets.Value : source.PlannedSets;
        var item = new WorkoutExerciseItem
        {
            WorkoutDayExerciseId = source.WorkoutDayExerciseId,
            ExerciseId = source.ExerciseId,
            Name = source.Name,
            ActivityTag = source.ActivityTag,
            ActivityTitle = source.ActivityTitle,
            ActivityBackground = WorkoutPresentationPalette.Background(source.ActivityTag),
            ActivityTextColor = WorkoutPresentationPalette.Text(source.ActivityTag),
            IsLogged = source.IsLogged,
            IsOptional = source.IsOptional,
            OptionalSets = source.OptionalSets,
            PlannedSets = source.PlannedSets,
            PlannedWarmUpSets = source.PlannedWarmUpSets,
            SupersetGroupId = source.SupersetGroupId,
            IsUnilateral = source.IsUnilateral,
            RequiresInitialCalibration = source.RequiresInitialCalibration,
            Description = source.Description,
            ImageUrl = source.ImageUrl,
            TechniqueNotes = source.TechniqueNotes,
            QuickTipsText = source.QuickTipsText,
            TargetText = FormatTarget(source, displaySets) ?? source.TargetText,
            InstructionText = FormatInstruction(source) ?? string.Empty,
            RepsToFail = RepsToFailOf(source),
            TargetMuscleText = source.InspectionMuscle ?? string.Empty,
            EquipmentText = source.InspectionEquipment ?? string.Empty,
            PreviousText = source.PreviousText,
            RecommendationText = FormatRecommendation(source, detail),
            IsStartingWeightAdvice = source.RecommendationCode is "Workout_Recommendation_StartingWeight" or
                "Workout_Recommendation_Calibration",
            MovementNotes = source.MovementNotes,
            LoggedSetsText = source.LoggedSetsText,
            LoggedRepsText = source.LoggedRepsText,
            LoggedWeightText = source.LoggedWeightText,
            LoggedDurationMinutesText = source.LoggedDurationMinutesText,
            LoggedDistanceKmText = source.LoggedDistanceKmText,
            LoggedPaceText = source.LoggedPaceText,
            LoggedHeartRateText = source.LoggedHeartRateText,
            LoggedPowerWattsText = source.LoggedPowerWattsText,
            LoggedCadenceRpmText = source.LoggedCadenceRpmText,
            LoggedEffortText = source.LoggedEffortText,
            DurationLabel = source.DurationLabel,
            DistanceLabel = source.DistanceLabel,
            PaceLabel = source.PaceLabel,
            UsesEnduranceMetrics = source.UsesEnduranceMetrics,
            UsesDurationMetric = source.UsesDurationMetric,
            UsesDistanceMetric = source.UsesDistanceMetric,
            UsesPaceMetric = source.UsesPaceMetric,
            UsesHeartRateMetric = source.UsesHeartRateMetric,
            UsesPowerMetric = source.UsesPowerMetric,
            UsesCadenceMetric = source.UsesCadenceMetric,
            UsesEffortMetric = source.UsesEffortMetric,
            UsesWeight = source.UsesWeight
        };
        if (item.IsBodyweight)
        {
            // No load is needed here, so nothing asks for a starting weight and the card already says "Bodyweight".
            item.RequiresInitialCalibration = false;
            if (source.RecommendationCode is "Workout_Recommendation_StartingWeight" or
                "Workout_Recommendation_Calibration" or "Workout_Recommendation_Bodyweight")
                item.RecommendationText = string.Empty;
            item.HasAddedWeight = source.Sets.Any(set => set.WeightKg > 0);
        }
        var hasObservedSets = source.Sets.Any(set => set.IsObserved);
        var warmupSetNumber = 0;
        var workingSetNumber = 0;
        foreach (var set in source.Sets)
        {
            var input = new ExerciseSetInputItem(
                Guid.NewGuid(), Guid.Empty, source.ExerciseId.ToString(CultureInfo.InvariantCulture), source.Name,
                set.SetNumber, set.WeightKg, set.RepsCompleted, set.Rpe,
                set.IsWarmup, set.RestTimeSeconds)
            {
                // A saved exercise names its sets, or only how many there were: then every planned row stands for one.
                IsCompleted = source.IsLogged && (set.IsObserved || set.IsWarmup || !hasObservedSets),
                OnChanged = () => item.UpdateAggregatesFromSets(fromUser: true),
                RemoveCommand = item.RemoveSetCommand,
                ShowWeight = item.ShowsWeight,
                DisplaySetNumber = set.IsWarmup ? ++warmupSetNumber : ++workingSetNumber,
                IsObserved = set.IsObserved,
                TechniqueAcceptable = set.TechniqueAcceptable,
                WasEdited = false,
                ShowPerSideReps = item.IsUnilateral
            };
            if (item.RequiresInitialCalibration && !set.IsObserved)
                input.ClearUnobservedCalibrationWeightInput();
            input.HydrateSideRepetitions(set.LeftSideReps, set.RightSideReps);
            item.Sets.Add(input);
        }
        if (item.Sets.Count == 0 && item.UsesStrengthMetrics)
            item.EnsureSets(source.PlannedSets + source.PlannedWarmUpSets > 0
                ? source.PlannedSets + source.PlannedWarmUpSets : 3);
        item.RenumberSets();
        item.SyncSavedOptionalState();
        return item;
    }

    /// <summary>The counted prescription line, with an equal rep range shown as one number; null when the
    /// plan has no rep prescription to format.</summary>
    internal static string? FormatTarget(WorkoutExerciseDetailDto source, int sets)
    {
        var (min, max) = (source.MinRepetitions, source.MaxRepetitions);
        if (sets <= 0 || min <= 0 || max < min) return null;
        var setsText = UiTextCatalog.FormatPlural("Workout_Session_TargetSets", sets);
        var stopText = UiTextCatalog.FormatPlural("Workout_Session_RepsLeft", source.TargetRir);
        return min == max
            ? UiTextCatalog.Format("Workout_Session_TargetExactFormat", setsText, min, stopText)
            : UiTextCatalog.Format("Workout_Session_TargetRangeFormat", setsText, min, max, stopText);
    }

    /// <summary>The one line for the set in hand: "8 reps, stop with 4 left". Null when the plan has no rep range.</summary>
    internal static string? FormatInstruction(WorkoutExerciseDetailDto source)
    {
        var (min, max) = (source.MinRepetitions, source.MaxRepetitions);
        if (min <= 0 || max < min) return null;
        var left = source.TargetRir;
        if (left <= 0)
            return min == max
                ? UiTextCatalog.Format("Workout_Live_InstructionPlainFormat", min)
                : UiTextCatalog.Format("Workout_Live_InstructionPlainRangeFormat", min, max);
        return min == max
            ? UiTextCatalog.Format("Workout_Live_InstructionExactFormat", min, left)
            : UiTextCatalog.Format("Workout_Live_InstructionRangeFormat", min, max, left);
    }

    /// <summary>Top of the rep range plus the reps left: the count a first load is picked for. Zero when unknown.</summary>
    internal static int RepsToFailOf(WorkoutExerciseDetailDto source) =>
        source.MaxRepetitions > 0 && source.TargetRir >= 0 ? source.MaxRepetitions + source.TargetRir : 0;

    /// <summary>Uses the localized recommendation when the catalog has its key, otherwise the server text, so an</summary>
    /// unknown code never appears raw on screen.</summary>
    internal static string FormatRecommendation(WorkoutExerciseDetailDto source, WorkoutSessionDetailDto detail)
    {
        var code = source.RecommendationCode;
        if (string.IsNullOrWhiteSpace(code) || !UiTextCatalog.HasKey(code))
            return source.RecommendationText;

        string text;
        // Without a load there is nothing to hold steady or ease back to; only the effort is worth saying.
        if (source.RecommendationLoadKg is <= 0 && code is ("Workout_Recommendation_Hold" or "Workout_Recommendation_Reduce" or
                "Workout_Recommendation_EarnedFormat" or "Workout_Recommendation_MaintainFormat" or "Workout_Recommendation_ReduceFormat"))
        {
            text = string.Empty;
        }
        else if (IsSetChangeCode(code))
        {
            var before = source.RecommendationBeforeSets ?? detail.DoseAdjustmentBeforeWorkingSets;
            var after = source.RecommendationAfterSets ?? source.RecommendationSets ?? detail.DoseAdjustmentAfterWorkingSets;
            if (before is not { } prior || after is not { } next)
                return source.RecommendationText;
            text = UiTextCatalog.Format(code, prior, next);
        }
        else if (code is "Workout_Recommendation_Earned" or "Workout_Recommendation_Reduce")
        {
            text = UiTextCatalog.Get(code);
        }
        else if (code is "Workout_Recommendation_EarnedFormat" or "Workout_Recommendation_MaintainFormat" or
                 "Workout_Recommendation_ReduceFormat")
        {
            if (source.RecommendationLoadKg is not { } load)
                return source.RecommendationText;
            text = UiTextCatalog.Format(code, load.ToString("0.#", CultureInfo.CurrentCulture));
        }
        else
        {
            text = UiTextCatalog.Get(code);
        }

        var targetRir = source.RecommendationTargetRir;
        var maxRir = source.RecommendationMaxRir;
        if (targetRir is { } target && maxRir is { } maximum && maximum > target)
            text += " " + UiTextCatalog.Format("Workout_Recommendation_EffortRangeFormat", target, maximum);
        else if (targetRir is { } single)
            text += " " + UiTextCatalog.Format("Workout_Recommendation_EffortSingleFormat", single);
        if (source.RecommendationLoadKg is > 0 and { } policyLoad && IsPolicyCode(code))
            text += " " + UiTextCatalog.Format("Workout_Recommendation_LoadFormat",
                policyLoad.ToString("0.#", CultureInfo.CurrentCulture));
        return text.TrimStart();
    }

    private static bool IsPolicyCode(string code) => code is
        "Workout_Recommendation_Calibration" or "Workout_Recommendation_Hold" or
        "Workout_Recommendation_Earned" or "Workout_Recommendation_Reduce" or
        "Workout_Recommendation_AddSet" or "Workout_Recommendation_ReturnReduce" or
        "Workout_Recommendation_Restore" or "Workout_Recommendation_RecoveryReduce" or
        "Workout_Recommendation_SystemicRecovery" or "Workout_Recommendation_OptionalPersonalSuggestion";

    private static bool IsSetChangeCode(string code) => code is
        "Workout_Recommendation_AddSet" or "Workout_Recommendation_ReturnReduce" or
        "Workout_Recommendation_Restore" or "Workout_Recommendation_RecoveryReduce" or
        "Workout_Recommendation_SystemicRecovery";
}

/// <summary>Reads the tapped prescription without borrowing any mutable state from the session screen.</summary>
internal static class RollingWorkoutInspection
{
    public static async Task<string> ReadAsync(int dayId, Guid plan, Guid revision,
        Func<int, Guid, Guid, CancellationToken, Task<WorkoutSessionDetailDto>> detailRead,
        CancellationToken ct = default)
    {
        if (dayId <= 0 || plan == Guid.Empty || revision == Guid.Empty)
            throw new ArgumentException("An accepted day and revision are required.");
        var detail = await detailRead(dayId, plan, revision, ct);
        if (detail.WorkoutDayId != dayId) throw new InvalidDataException("Workout changed.");
        ct.ThrowIfCancellationRequested();
        // The legacy session lookup only knows the projected integer, not this accepted plan and revision.
        // Inspection therefore never derives session status from it. Resume owns its own workflow.
        var sections = new List<string>();
        foreach (var (exercise, index) in detail.Exercises.Select((e, i) => (e, i + 1)))
        {
            var lines = new List<string> { $"{index}. {UiTextCatalog.TranslateRuntimeText(exercise.Name)}" };
            if (exercise.InspectionMuscle is { Length: > 0 } muscle)
                lines.Add(UiTextCatalog.Format("Workout_Inspection_Muscle", InspectionLabel("Muscle", muscle)));
            if (exercise.InspectionEquipment is { Length: > 0 } equipment)
                lines.Add(UiTextCatalog.Format("Workout_Inspection_Equipment", string.Join(", ", equipment.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(key => InspectionLabel("Kit", key)))));
            var target = WorkoutSessionPresentationMapper.FormatTarget(exercise,
                exercise.RecommendationSets is > 0 ? exercise.RecommendationSets.Value : exercise.PlannedSets)
                ?? UiTextCatalog.TranslateRuntimeText(exercise.TargetText);
            if (!string.IsNullOrWhiteSpace(target))
                lines.Add(target);
            if (exercise.RestSeconds > 0 && !exercise.UsesEnduranceMetrics)
                lines.Add(UiTextCatalog.Format("Workout_Inspection_Rest", exercise.RestSeconds));
            lines.AddRange(ExerciseCues.For(exercise.ExerciseId, exercise.TechniqueNotes).Select(cue => $"• {cue}"));
            if (exercise.UsesWeight && (exercise.RequiresInitialCalibration ||
                    exercise.RecommendationCode is "Workout_Recommendation_StartingWeight" or "Workout_Recommendation_Calibration"))
                lines.Add(UiTextCatalog.Get("Workout_Recommendation_Calibration"));
            else if (exercise.InspectionHasComparableProgression && UiTextCatalog.HasKey(exercise.RecommendationCode))
                lines.Add(WorkoutSessionPresentationMapper.FormatRecommendation(exercise, detail));
            sections.Add(string.Join("\n", lines));
        }
        if (detail.Exercises.Count == 0)
        {
            foreach (var activity in detail.Activities.OrderBy(a => a.OrderIndex))
                sections.Add(string.Join("\n", new[] { activity.Title, activity.MetricText, activity.SummaryText }
                    .Where(s => !string.IsNullOrWhiteSpace(s)).Select(UiTextCatalog.TranslateRuntimeText)));
            if (detail.Activities.Count == 0)
                sections.Add(UiTextCatalog.Get("Workout_Inspection_NoMovements"));
        }
        return string.Join("\n\n", sections);
    }

    /// <summary>The catalog label for one inspection value, or its runtime translation when there is none.</summary>
    /// <summary>Muscle text for a swap row: each comma-separated group name through its muscle label.</summary>
    internal static string FormatMuscleList(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? string.Empty
            : string.Join(", ", raw.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => InspectionLabel("Muscle", part))
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Distinct(StringComparer.OrdinalIgnoreCase));

    /// <summary>Equipment text for a swap row: each comma-separated flag name through its kit label.</summary>
    internal static string FormatEquipment(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? string.Empty
            : string.Join(", ", raw.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => InspectionLabel("Kit", part))
                .Distinct(StringComparer.OrdinalIgnoreCase));

    internal static string InspectionLabel(string kind, string value)
    {
        var key = $"Workout_Inspection_{kind}_{value}";
        return UiTextCatalog.HasKey(key) ? UiTextCatalog.Get(key) : UiTextCatalog.TranslateRuntimeText(value);
    }
}
