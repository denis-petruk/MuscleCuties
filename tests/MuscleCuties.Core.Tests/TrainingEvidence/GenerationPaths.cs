using System.Text.Json;
using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.Core.Tests.TrainingEvidence;

internal static class GenerationPaths
{
    private const WorkoutActivityType Strength = WorkoutActivityType.GeneralStrength;
    private static readonly DateOnly Date = ScenarioSet.LocalDate;
    private static readonly StrengthExerciseCatalogEntry[] Catalog = TinyCatalogCases.Catalog.Select(m =>
    {
        var (pattern, gear) = m.Id switch
        {
            TinyCatalogCases.SitToStand => (MovementPattern.SquatPattern, ExerciseEquipmentKind.Bodyweight),
            TinyCatalogCases.BandRow => (MovementPattern.HorizontalPull, ExerciseEquipmentKind.ResistanceBand),
            TinyCatalogCases.WallPress => (MovementPattern.HorizontalPush, ExerciseEquipmentKind.Bodyweight),
            TinyCatalogCases.MachinePress => (MovementPattern.HorizontalPush, ExerciseEquipmentKind.Machine),
            _ => throw new InvalidOperationException("Unknown fixture movement")
        };
        return new StrengthExerciseCatalogEntry(m.Name,
            new(m.Id, TinyCatalogCases.Version, pattern, new HashSet<ExerciseEquipmentKind> { gear },
                new HashSet<ActivityExperience> { ActivityExperience.Beginner, ActivityExperience.Established },
                new HashSet<ActivityDemandTag>(), true, true, new HashSet<ActivityDemandTag>(),
                new HashSet<ExerciseTimingMethod> { ExerciseTimingMethod.StraightSets }, 1m, new HashSet<int>(),
                // Invented exclusion marker for the experiment, not a contraindication for this exercise.
                m.Id == TinyCatalogCases.MachinePress ? InjuryFlag.Shoulder : InjuryFlag.None), []);
    }).ToArray();

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<int>> SlotReview = Enumerable.Range(1, 4)
        .SelectMany(n => StrengthTemplateCatalog.ForSchedule(n)).SelectMany(t => t.Slots.Select(s => new
        {
            Key = t.TemplateId + "|" + s.SlotId,
            Ids = (IReadOnlySet<int>)Catalog
                .Where(m => s.AcceptedPatterns.Contains(m.Candidate.Pattern)).Select(m => m.Candidate.ExerciseId).ToHashSet()
        })).DistinctBy(x => x.Key).ToDictionary(x => x.Key, x => x.Ids);

    public static HashSet<int>? Exclusions(Scenario r) => r.Exclusions switch
    {
        ExclusionAnswer.Omitted => null,
        ExclusionAnswer.Empty => [],
        ExclusionAnswer.One => [TinyCatalogCases.WallPress],
        ExclusionAnswer.All => TinyCatalogCases.Catalog.Select(m => m.Id).ToHashSet(),
        _ => throw new ArgumentOutOfRangeException()
    };

    private sealed record Input(StrengthPlanPreviewRequestV020 Request, StrengthPlanPreviewSourceV020 Source,
        StrengthPlanPreviewChoices Choices, StrengthPlanPreviewData Data);

    private static Input Inputs(Scenario r, bool walking)
    {
        var days = r.DayMask.HasValue ? Enumerable.Range(0, 7).Where(i => (r.DayMask.Value & (1 << i)) != 0)
            .Select(i => (DayOfWeek)((i + 1) % 7)).ToHashSet() : null;
        var durations = new Dictionary<WorkoutActivityType, int>();
        if (r.Minutes.HasValue) durations.Add(Strength, r.Minutes.Value);
        HashSet<WorkoutActivityType> activities = [Strength];
        if (walking) { activities.Add(WorkoutActivityType.Walking); durations.Add(WorkoutActivityType.Walking, 20); }
        ActivityTrainingHistory? history = r.History switch
        {
            HistoryAnswer.Omitted => null,
            HistoryAnswer.Empty => new(Strength.ToString(), 0, 0, null, true),
            HistoryAnswer.Beginner => new(Strength.ToString(), 1, 1, Date.AddDays(-3), true),
            HistoryAnswer.Established => new(Strength.ToString(), 12, 3, Date.AddDays(-2), true),
            HistoryAnswer.Returning => new(Strength.ToString(), 12, 1, Date.AddDays(-70), true),
            _ => throw new ArgumentOutOfRangeException()
        };
        var exclusions = Exclusions(r);
        var equipment = r.Equipment == EquipmentAnswer.RestrictedBand ? Equipment.HomeDumbbellsBands : Equipment.Bodyweight;
        var capabilities = r.Equipment == EquipmentAnswer.RestrictedBand ? new EquipmentCapabilities(
            HasDumbbells: false, HasBands: true) : null;
        var injury = r.Pain == PainAnswer.Present ? InjuryFlag.Shoulder : InjuryFlag.None;
        var symptomatic = r.Pain is PainAnswer.Present or PainAnswer.RedFlag;
        var data = new StrengthPlanPreviewData(r.Goal, equipment, injury, symptomatic, activities, days, durations,
            r.Experience, Catalog, new Dictionary<int, int>(), new HashSet<int>(), new Dictionary<int, int>(), new HashSet<int>(),
            Catalog.ToDictionary(x => x.Candidate.ExerciseId, _ => 3), Catalog.ToDictionary(x => x.Candidate.ExerciseId, x => x.Candidate.Pattern.ToString()),
            SlotReview, SlotReview.Keys.ToDictionary(k => k, _ => "Synthetic slot review"))
        { EquipmentCapabilities = capabilities };
        var source = new StrengthPlanPreviewSourceV020(r.Goal, equipment, injury, symptomatic, Catalog,
            data.PreferredExerciseByOriginalId!, data.AcceptedExerciseIds!, data.CompletedExerciseExposureCounts!,
            data.KnownManageableLoadExerciseIds!, data.SecondsPerRepByExerciseId!, data.PrimaryMuscleByExerciseId!,
            SlotReview, data.TemplateSlotReviewConditions!)
        {
            BirthDate = new(1996, 1, 5),
            CurrentAccountLocalDate = Date,
            EquipmentAnswerMissing = r.Equipment == EquipmentAnswer.Omitted,
            ProfileTrainingExperience = r.Experience,
            IsReturningAfterDetraining = r.History == HistoryAnswer.Returning,
            SelectedActivityTypes = activities.Select(x => (int)x).ToHashSet(),
            AvailableWeekdays = days,
            ActivitySessionDurationsMinutes = durations.ToDictionary(k => (int)k.Key, k => k.Value),
            DraftEquipmentCapabilities = capabilities,
            ExcludedExerciseIds = exclusions,
            DailyReadiness = r.Pain == PainAnswer.RedFlag ? new(null, null, null, null, HasSystemicRedFlagSymptoms: true) : null
        };
        var request = new StrengthPlanPreviewRequestV020((WorkoutActivityDto)Strength, Date,
            history is null ? null : new(history.ActivityId, history.ConsistentParticipationWeeks,
                history.AverageSessionsPerWeekInRecentFourWeeks, history.LastCompletedSessionDate, true), exclusions)
        { AvailableWeekdays = days };
        return new(request, source, new(Strength, Date, history, exclusions, RequestedAvailableWeekdays: days), data);
    }

    internal static WorkoutGenerationResultV2 GenerateV2(Scenario row)
    {
        var input = Inputs(row, false);
        return WorkoutGenerationV2Service.GenerateFromPreviewSource(input.Request, input.Source);
    }

    public static (string Path, Observation Result)[] Run(Scenario row, bool mixedControl = false)
    {
        var i = Inputs(row, mixedControl);
        return [("legacy",Capture(() => Legacy(StrengthPlanPreviewRule.Evaluate(i.Choices,i.Data)))),
            ("v2",Capture(() => V2(WorkoutGenerationV2Service.GenerateFromPreviewSource(i.Request,i.Source)))),
            ("canonical",Capture(() => {
                // The mapper must receive the same application's actual preview, not a synthesized Feasible envelope.
                var id = new Guid(Convert.FromHexString(row.Id[3..]+"00000000"));
                var preview = PreviewStrengthPlanV020UseCase.EvaluateLoadedSource(id,i.Request,i.Source);
                var result = GenerationPlanV2Mapper.ForCanonicalUse(preview);
                return Canonical(result, ReferenceEquals(result,preview) ? "unchanged:"+preview.Status : "projected");
            }))];
    }

    internal static Observation Capture(Func<Observation> observe)
    {
        try { return observe(); }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        { return new("Fault", "exception", [ex.GetType().Name], [], false, false); }
    }

    private static string Digest<T>(T value) => ScenarioSet.Digest(JsonSerializer.Serialize(value));
    private static string[] Codes(IEnumerable<string> a, IEnumerable<string> b) =>
        a.Concat(b).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static Observation Legacy(StrengthPlanPreviewResult p) => new(p.Status.ToString(), "Core.Evaluate",
        Codes(p.LimitationCodes, p.AdvisoryCodes), p.Sessions.Select(s => new ObservedSession(Strength.ToString(),
            s.PlannedWeekday, s.EstimatedMinutes, s.Slots.Where(x => x.ExerciseId.HasValue).Select(x => x.ExerciseId!.Value).ToArray())).ToArray(),
        p.Status == StrengthPlanPreviewStatus.Feasible, p.RequiresReducedVolumeAcknowledgment,
        p.RequiresReducedVolumeAcknowledgment ? 1 : null, null, Digest(p.Sessions.Select(s => s.Slots)));

    private static Observation V2(WorkoutGenerationResultV2 p) => new(p.Status.ToString(), "Core.Generate via public source adapter",
        Codes(p.LimitationCodes, p.AdvisoryCodes), p.AdaptedSessions.Select(s => new ObservedSession(s.Activity.ToString(), s.Weekday,
            s.EstimatedTotalMinutes + (s.AttachedFinisher?.DurationMinutes ?? 0), s.Exercises.Select(e => e.ExerciseId).ToArray())).ToArray(),
        p.AdaptedSessions.Any(s => s.Exercises.Count > 0), p.Status == WorkoutGenerationStatusV2.Limited,
        null, null, p.NormalizedPrescriptionHash);

    internal static Observation Canonical(StrengthPlanPreviewResponseV020 p, string source)
    {
        var strength = p.Sessions.Select(s => new ObservedSession(Strength.ToString(), s.PlannedWeekday, s.EstimatedMinutes,
            s.Slots.Where(x => x.ExerciseId.HasValue).Select(x => x.ExerciseId!.Value).ToArray()));
        var companions = (p.MixedActivitySchedule?.Sessions ?? []).Where(s => !StrengthStyleSelectionRule.IsStrengthStyle(
            (WorkoutActivityType)s.ActivityTypeId)).Select(s => new ObservedSession(((WorkoutActivityType)s.ActivityTypeId).ToString(),
                s.Weekday, s.DurationMinutes, []));
        return new(p.Status, source, Codes(p.LimitationCodes, p.AdvisoryCodes), strength.Concat(companions).ToArray(),
            p.Status == "Feasible", p.RequiresReducedVolumeAcknowledgment, (p.StrengthStyleChoiceRequired ? 1 : 0) + (p.RequiresReducedVolumeAcknowledgment ? 1 : 0),
            null, Digest(p.Sessions.Select(s => s.Slots)));
    }
}
