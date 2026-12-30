using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout.Planning.V2;

/// <summary>
/// Canonical deterministic Workout Engine 2.0 planner.
/// Pure function over explicit, validated inputs (no DB, no clock, no randomness).
/// </summary>
public static class WorkoutGenerationEngineV2
{
    public const string UnsupportedInputContractVersionCode = "UnsupportedInputContractVersion";
    public const string UnsupportedPolicyVersionCode = "UnsupportedPolicyVersion";
    public const string HiitDeferredInV2Code = "HiitDeferredInWorkoutEngineV2";
    public const string SystemicRedFlagSafetyStopCode = "SystemicRedFlagRequiresMedicalAdvice";
    public const string NoSafeStrengthContentCode = "NoSafeStrengthContentRemaining";
    public const string PartialCoverageTimeLimitedCode = "PartialCoverageDueToSessionDuration";
    public const string PartialCoverageEquipmentLimitedCode = "PartialCoverageDueToEquipmentOrCatalog";
    public const string OneDayFullBodyAdvisoryCode = "OneDayFullBodyHasLimitedWeeklyCoverage";
    public const string StrengthDaysReducedAdvisoryCode = "StrengthDaysReduced";
    public const string UnselectedCardioIgnoredCode = "UnselectedActivitiesNotScheduled";
    public const string ContinuityAnchorReusedCode = "ContinuityAnchorReused";
    public const string CompatibleAlternativeSelectedCode = "CompatibleAlternativeSelected";
    public const string SelectionRestrictionExcludedCode = "SelectionRestrictionExcluded";
    public const string NoEquivalentMovementCode = "NoEquivalentMovement";
    public const string DurationTrimmedForBudgetCode = "DurationTrimmedForBudget";
    public const string SupersetAppliedForBudgetCode = "SupersetAppliedForBudget";
    public const string SetReducedForBudgetCode = "SetReducedForBudget";
    public const string SingleSetFallbackCode = "SingleSetFallback";
    public const string ObservedTimingAppliedCode = "ObservedTimingApplied";
    public const string NoFitWithinTimeBudgetCode = "NoFitWithinTimeBudget";
    public const string InvalidSessionDurationCode = "InvalidSessionDuration";
    public const string RecoveryAwareSelectionCode = "RecoveryAwareExerciseSelection";
    public const string ReadinessOptionalSetReducedExplanation =
        "Today's optional volume was reduced because of reported fatigue. Main exercises and working weights are unchanged.";

    private const decimal SecondsPerMinute = 60m;

    /// <summary>Enumerates the catalog's reviewed straight-set choices for a ready strength preview.
    /// This does not select, activate, or use the saved-plan generator's rounded session estimates.
    /// The caller supplies only activities already cleared for this account and variant-specific mandatory overhead.</summary>
    public static IEnumerable<ReadyTemplate> ReadyStrengthTemplates(WorkoutGenerationInputV2 input,
        IReadOnlyDictionary<string, TemplateVolumeFloor> floors, IReadOnlyDictionary<string, IReadOnlySet<int>> slotMembership,
        decimal? cooldownSeconds, decimal? requiredFinisherSeconds, ActivitySessionPrescription? reviewedStyleDose = null,
        int? directSetCeiling = null, IReadOnlyDictionary<int,string>? primaryMuscles = null, bool shortTime = false)
    {
        if (input.InputContractVersion != WorkoutPolicyV2.InputContractVersion || input.PolicyVersion != WorkoutPolicyV2.Version)
            throw new InvalidOperationException("UnsupportedReadyPolicy");
        if (input.DailyReadiness?.HasSystemicRedFlagSymptoms == true ||
            WorkoutPopulationScopeRule.Limitation(input.BirthDate, input.AccountLocalDate, input.PregnancyStatus) is not null)
            throw new InvalidOperationException("InconsistentResolvedSafety");
        var activity = StrengthActivityFor(input.StrengthStyle);
        if (!input.SelectedActivities.Contains(activity)) yield break;
        if (activity == WorkoutActivityType.StrengthHighIntensity ||
            activity == WorkoutActivityType.HighVolumeStrength && (reviewedStyleDose?.Activity != activity ||
                reviewedStyleDose.RequiresUserConfirmation || directSetCeiling is not > 0 || primaryMuscles is null)) yield break;
        var exclusions = input.PermanentlyExcludedExerciseIds ?? new HashSet<int>();
        var restrictions = (input.ActivePainRestrictions ?? []).Where(x => !x.IsResolved).ToArray();
        var spec = WorkoutPolicyV2.GetStyleSpec(input.StrengthStyle);
        var now = new DateTimeOffset(input.AccountLocalDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var experience = ResolveEffectiveExperience(input);
        var duplicates = input.Catalog.GroupBy(item => item.ExerciseId).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet();
        // Stream raw slot rows; the weekly search charges rejected memberships and doses before
        // filtering or materializing them. Never construct a cross-product of dose combinations.
        IEnumerable<ReadyDose?> Options(StrengthTemplateSlot slot, IReadOnlySet<int>? allowed)
        {
            if (allowed is null) yield break;
            foreach (var item in input.Catalog)
            {
                if (!allowed.Contains(item.ExerciseId)) continue;
                if (duplicates.Contains(item.ExerciseId) || !slot.AcceptedPatterns.Contains(item.Pattern) ||
                    item.SecondsPerRep <= 0 || item.SetupMinutes < 0 ||
                    item.SupportedTimingMethods?.Contains(ExerciseTimingMethod.StraightSets) != true ||
                    !IsExerciseEligible(item, input, experience, exclusions, restrictions))
                { yield return null; continue; }
                foreach (var dose in Doses(item, slot)) yield return dose;
            }
        }
        IEnumerable<ReadyDose?> Doses(ExerciseCatalogItemV2 item, StrengthTemplateSlot slot)
        {
            var doseSpec = spec;
            if (reviewedStyleDose is not null)
            {
                var dose = StrengthTemplateResolver.SlotPrescription(reviewedStyleDose, slot, activity);
                if (dose is not { Sets: > 0, MinimumRepetitions: > 0, MaximumRepetitions: > 0,
                    RepetitionsInReserve: >= 0, RestSeconds: >= 0 }) { yield return null; yield break; }
                doseSpec = new(input.StrengthStyle, dose.RepetitionsInReserve.Value, dose.Sets.Value,
                    dose.MinimumRepetitions.Value,dose.MaximumRepetitions.Value,dose.RestSeconds.Value,
                    dose.MinimumRepetitions.Value,dose.MaximumRepetitions.Value,dose.RestSeconds.Value);
            }
            var rx = BuildExercisePrescriptions([item], doseSpec, input, now, []).Single();
            var preferred = input.StrengthStyle == StrengthStyleV2.GeneralStrength && reviewedStyleDose is null
                ? BuildExercisePrescriptions([item], doseSpec, input, now, [], experience).Single() : null;
            if (preferred is not null)
                yield return ToDose(preferred, preferred.WorkingSets, $"goal-{preferred.WorkingSets}", false);
            // A conservative return or progression changes the permitted dose before search, not afterwards.
            var upper = reviewedStyleDose is null ? rx.WorkingSets : Math.Min(rx.WorkingSets,doseSpec.DefaultWorkingSets);
            var lower = Math.Min(upper, WorkoutPolicyV2.MinimumRoutineWorkingSetsPerExercise);
            foreach (var sets in Enumerable.Range(lower,upper-lower+1))
            {
                var fallback = ToDose(rx, sets, $"straight-{sets}", preferred is not null);
                if (preferred is null || (fallback with { DoseId = "compare", GoalFallback = false }) !=
                    ToDose(preferred, preferred.WorkingSets, "compare", false)) yield return fallback;
            }
            // Marked as a fallback so the search keeps two sets on every movement that still fits.
            if (shortTime && slot.IsRequired && lower > TemplateVolumeFloorRule.ShortTimeSlotMinimumSets &&
                preferred?.WorkingSets != TemplateVolumeFloorRule.ShortTimeSlotMinimumSets)
                yield return ToDose(rx, TemplateVolumeFloorRule.ShortTimeSlotMinimumSets, "short-1", true);
            ReadyDose ToDose(PlannedExercisePrescriptionV2 p, int sets, string id, bool fallback) =>
                new(item.ExerciseId, id, ExerciseTimingMethod.StraightSets, sets, p.MinRepetitions, p.MaxRepetitions,
                    item.SecondsPerRep, null, p.RestSeconds, p.WarmUpSets,
                    (int)Math.Ceiling(WorkoutTimingEstimatorV2.WarmupSetSeconds(item, input.StrengthStyle, input.EffectiveExperience)),
                    p.TargetRir, p.LoadStatus, p.PrescribedLoadKg, fallback);
        }
        foreach (var template in StrengthTemplateCatalog.Templates)
        {
            // A template without a reviewed floor is planned with no minimum claim, not dropped.
            var floor = TemplateVolumeFloorRule.FloorOrNoClaim(template.TemplateId,
                template.Slots.Select(slot => (slot.SlotId, slot.IsRequired)).ToArray(), floors);
            if (shortTime) floor = TemplateVolumeFloorRule.ForShortTime(floor);
            var slots = template.Slots.Select(slot =>
            {
                var allowed = slotMembership.GetValueOrDefault($"{template.TemplateId}|{slot.SlotId}");
                return new ReadySlot(slot.SlotId, Options(slot, allowed))
                {
                    MemberIds = allowed is null ? new HashSet<int>() : input.Catalog
                        .Where(item => allowed.Contains(item.ExerciseId) && slot.AcceptedPatterns.Contains(item.Pattern))
                        .Select(item => item.ExerciseId).ToHashSet()
                };
            }).ToArray();
            yield return new ReadyTemplate(floor,activity,WorkoutPolicyV2.GeneralWarmupMinimumMinutes * 60m,
                cooldownSeconds,requiredFinisherSeconds,slots, DirectSetCeiling: directSetCeiling, PrimaryMuscles: primaryMuscles,
                MaximumExercises: activity switch
                {
                    WorkoutActivityType.HighVolumeStrength => ActivityPrescriptionRule.HighVolumeMaximumWorkingExercisesPerSession,
                    WorkoutActivityType.StrengthHighIntensity => ActivityPrescriptionRule.StrengthHighIntensityMaximumWorkingExercisesPerSession,
                    _ => null
                });
        }
    }

    /// <summary>Builds the week from her inputs, reducing load only where a recorded restriction or poor readiness justifies it.</summary>
    public static WorkoutGenerationResultV2 Generate(WorkoutGenerationInputV2? input)
    {
        if (input is null)
            return InvalidResult(WorkoutGenerationStatusV2.InvalidInput, ["InvalidGenerationInput"],
                WorkoutPolicyV2.Version, string.Empty);

        var trace = new List<string>();
        var limitations = new List<string>();
        var advisories = new List<string>();

        if (!string.Equals(input.InputContractVersion, WorkoutPolicyV2.InputContractVersion, StringComparison.Ordinal))
            return InvalidResult(WorkoutGenerationStatusV2.InvalidInput, [UnsupportedInputContractVersionCode],
                input.PolicyVersion, input.CatalogVersion);

        if (!string.Equals(input.PolicyVersion, WorkoutPolicyV2.Version, StringComparison.Ordinal))
            return InvalidResult(WorkoutGenerationStatusV2.InvalidInput, [UnsupportedPolicyVersionCode],
                input.PolicyVersion, input.CatalogVersion);

        // Gate 85 (1): Safety & Population Scope
        if (input.DailyReadiness?.HasSystemicRedFlagSymptoms == true)
        {
            trace.Add("SafetyStop:SystemicRedFlag");
            return InvalidResult(WorkoutGenerationStatusV2.SafetyBlocked, [SystemicRedFlagSafetyStopCode],
                input.PolicyVersion, input.CatalogVersion);
        }

        var popLimitation = WorkoutPopulationScopeRule.Limitation(
            input.BirthDate, input.AccountLocalDate, input.PregnancyStatus);
        if (popLimitation is not null)
        {
            trace.Add($"PopulationScopeBlocked:{popLimitation}");
            return InvalidResult(WorkoutGenerationStatusV2.SafetyBlocked, [popLimitation],
                input.PolicyVersion, input.CatalogVersion);
        }

        if (input.AvailableWeekdays is null || input.AvailableWeekdays.Count is < 1 or > 7 ||
            input.AvailableWeekdays.Any(d => !Enum.IsDefined(d)))
            return InvalidResult(WorkoutGenerationStatusV2.InvalidInput, ["AvailableWeekdaysMissingOrInvalid"],
                input.PolicyVersion, input.CatalogVersion);

        if (input.Catalog is null || input.Catalog.Select(c => c.ExerciseId).Distinct().Count() != input.Catalog.Count)
            return InvalidResult(WorkoutGenerationStatusV2.InvalidInput, ["InvalidOrDuplicateCatalog"],
                input.PolicyVersion, input.CatalogVersion);

        // An explicit session length is a cap, so zero or a negative value is invalid input rather than
        // an absent preference that silently falls back to the equipment default.
        if (input.SessionDurationMinutesByActivity is not null &&
            input.SessionDurationMinutesByActivity.Any(pair => !Enum.IsDefined(pair.Key) || pair.Value <= 0))
            return InvalidResult(WorkoutGenerationStatusV2.InvalidInput, [InvalidSessionDurationCode],
                input.PolicyVersion, input.CatalogVersion);

        // Gate 80: HIIT deferred from Engine 2.0 active generation
        if (input.SelectedActivities.Contains(WorkoutActivityType.Hiit))
            advisories.Add(HiitDeferredInV2Code);

        if (!Enum.IsDefined(input.Goal))
            return InvalidResult(WorkoutGenerationStatusV2.InvalidInput, ["UnsupportedGoal"], input.PolicyVersion, input.CatalogVersion);
        var styleSpec = WorkoutPolicyV2.GetStyleSpec(input.StrengthStyle);
        var effectiveExperience = ResolveEffectiveExperience(input);
        trace.Add($"Experience:{effectiveExperience};Focus:{input.Focus};Style:{input.StrengthStyle}");

        // Filter safe & eligible exercises (no unreviewed, no neck by default, no pain-restricted)
        var nowUtc = new DateTimeOffset(input.AccountLocalDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var activeRestrictions = (input.ActivePainRestrictions ?? [])
            .Where(r => !r.IsResolved)
            .ToArray();
        var excludedIds = input.PermanentlyExcludedExerciseIds ?? new HashSet<int>();

        var eligibleCatalog = input.Catalog
            .Where(item => IsExerciseEligible(item, input, effectiveExperience, excludedIds, activeRestrictions))
            .OrderBy(item => item.ExerciseId)
            .ToArray();

        if (eligibleCatalog.Length == 0)
        {
            limitations.Add(NoSafeStrengthContentCode);
            return new WorkoutGenerationResultV2(
                WorkoutGenerationStatusV2.Limited,
                [],
                [],
                null,
                limitations.ToArray(),
                advisories.ToArray(),
                trace.ToArray(),
                input.PolicyVersion,
                input.CatalogVersion,
                ComputeHash([], limitations, advisories));
        }

        if (input.RequestedStrengthDaysPerWeek is < 1 or > 7)
            return InvalidResult(WorkoutGenerationStatusV2.InvalidInput, ["InvalidStrengthDayCount"],
                input.PolicyVersion, input.CatalogVersion);

        var orderedWeekdays = OrderWeekdays(input.AvailableWeekdays);
        // Missing count keeps the established tier default; explicit counts are a ceiling,
        // not a tier clamp, while a return still starts with at most two sessions.
        var requested = input.RequestedStrengthDaysPerWeek ?? effectiveExperience switch
        {
            TrainingExperienceLevel.Intermediate => 4,
            TrainingExperienceLevel.Advanced => 5,
            _ => 3
        };
        var ceiling = input.IsReturningAfterDetraining ? Math.Min(2, requested) : requested;
        var desiredCount = Math.Min(ceiling, orderedWeekdays.Length);
        var durationResolution = WorkoutTimingEstimatorV2.ResolveDuration(input);
        var minutes = durationResolution.Minutes;
        if (durationResolution.Source == DurationSourceV2.ObservedCompletion ||
            (input.PriorExerciseTimings ?? []).Any(timing => timing.Style == input.StrengthStyle &&
                timing.LocalDate < input.AccountLocalDate && timing.InterruptionExcluded &&
                timing.PrescriptionComplete && timing.ObservedSetupSeconds >= 0m &&
                timing.ObservedExecutionSeconds > 0m))
            trace.Add(ObservedTimingAppliedCode);
        var catalogById = input.Catalog.ToDictionary(c => c.ExerciseId);
        var demand = Enum.GetValues<MuscleGroupV2>().ToDictionary(m => m, m =>
            WeeklyObservedDemandV2.Resolve(input, m, IsPriorityMuscle(m, input.Focus)));
        var recoveryGroups = eligibleCatalog.ToDictionary(c => c.ExerciseId,
            c => c.HasReviewedMuscleContributions ? c.MuscleContributions.Where(a => a.CreditPerWorkingSet > 0m)
                .Select(a => a.Muscle.ToString()).Distinct().ToArray() : []);
        var candidates = WeeklyCalendarCandidatesV2.Dated(input.AccountLocalDate, orderedWeekdays, ceiling)
            .OrderByDescending(c => c.Slots.Count).ThenBy(c => string.Concat(c.Slots
                .Select(d => DayOrder(d.LocalDate!.Value.DayOfWeek)).Order()), StringComparer.Ordinal)
            .ThenBy(c => c.Family);
        // Within one Generate call all inputs are fixed. Only count, family, FIRST date (via rolling
        // history) and the alternation restart influence prescriptions; the remaining dates label immutable rows.
        var templates = new Dictionary<(WeeklySplitFamilyV2, int, DateOnly, int), StrengthTemplate>();
        WorkoutGenerationResultV2? best = null;
        (int Count, int Exposures, decimal Priority, decimal Demand, long Gap) bestScore = default;
        var rejected = new HashSet<string>(StringComparer.Ordinal);
        var tried = 0;
        foreach (var calendar in candidates)
        {
            int count = calendar.Slots.Count;
            if (best is not null && bestScore.Count > count) break;
            tried++;
            var dates = calendar.Slots.Select(s => s.LocalDate!.Value).ToArray();
            var key = (calendar.Family, count, dates[0],
                AlternationRestartIndex(calendar.Family, dates.Select(d => d.DayOfWeek).ToArray()));
            if (!templates.TryGetValue(key, out var template))
            {
                List<string> limits = [], notes = [], log = [];
                var built = BuildStrengthSessions(input, effectiveExperience, styleSpec, eligibleCatalog,
                    dates.Select(d => d.DayOfWeek).ToArray(), calendar.Family, minutes, activeRestrictions,
                    nowUtc, limits, notes, log, demand);
                templates[key] = template = new(built, limits, notes, log);
            }
            if (template.Sessions.Count != count)
            {
                rejected.UnionWith(template.Limits);
                rejected.Add(PartialCoverageTimeLimitedCode);
                continue;
            }
            var week = Deliver(template);
            // The greedy slot winners can clash on adjacent days although lower-ranked legal
            // alternatives recover. Rebuild this dated week a bounded number of times, letting
            // each clashing session prefer the ranked option sharing the fewest groups with a
            // neighbour (unknown credit counts as worst); the unchanged guard still decides legality.
            var avoid = new Dictionary<int, HashSet<string>>();
            for (var round = 0; week.Invalid == WorkoutScheduleValidationRule.ConsecutiveStrengthMuscleGroups &&
                 round < MaxRecoveryRebuildRounds && AddRecoveryClashes(week.Delivered, recoveryGroups, avoid); round++)
            {
                List<string> limits = [], notes = [], log = [];
                var rebuilt = BuildStrengthSessions(input, effectiveExperience, styleSpec, eligibleCatalog,
                    dates.Select(d => d.DayOfWeek).ToArray(), calendar.Family, minutes, activeRestrictions,
                    nowUtc, limits, notes, log, demand, (session, item) => !avoid.TryGetValue(session, out var shared) ? 0
                        : recoveryGroups[item.ExerciseId] is { Length: > 0 } groups ? groups.Count(shared.Contains) : int.MaxValue);
                if (rebuilt.Count != count) break;
                var candidate = Deliver(new(rebuilt, limits, notes, [.. log, RecoveryAwareSelectionCode]));
                if (candidate.Invalid is null || candidate.Invalid == WorkoutScheduleValidationRule.ConsecutiveStrengthMuscleGroups)
                    week = candidate;
            }
            var (original, delivered, changed, explanation, invalid, limitsForWeek, notesForWeek, logForWeek) = week;
            if (invalid is not null)
            {
                rejected.Add(invalid);
                continue;
            }
            var ledger = MuscleAccountingRuleV2.Evaluate(delivered, catalogById, effectiveExperience, input.Focus);
            var score = ScoreWeek(calendar, ledger, demand, input.Focus);
            if (best is not null && score.CompareTo(bestScore) <= 0) continue;
            if (count == 1) notesForWeek.Add(OneDayFullBodyAdvisoryCode);
            if (count < desiredCount)
                notesForWeek.Add(rejected.Contains(WorkoutScheduleValidationRule.ConsecutiveStrengthMuscleGroups)
                    ? StrengthScheduleAssignmentRule.SessionsReducedForMuscleRecovery
                    : StrengthDaysReducedAdvisoryCode);
            logForWeek.Add($"WeeklySplit:{calendar.Family}");
            CheckCoverageGaps(ledger, input, delivered, limitsForWeek, notesForWeek);
            var reasons = SortedCodes(limitsForWeek);
            var notesSorted = SortedCodes(notesForWeek);
            bestScore = score;
            best = new(reasons.Length == 0 ? WorkoutGenerationStatusV2.Feasible : WorkoutGenerationStatusV2.Limited,
                original, delivered, ledger, reasons, notesSorted, logForWeek, input.PolicyVersion,
                input.CatalogVersion, ComputeHash(delivered, reasons, notesSorted), changed, explanation);

            DeliveredWeek Deliver(StrengthTemplate built)
            {
                var strength = built.Sessions.Select((s, i) =>
                    s with { Weekday = dates[i].DayOfWeek, LocalDate = dates[i] }).ToList();
                var weekLimits = limitations.Concat(built.Limits).ToList();
                var weekNotes = advisories.Concat(built.Notes).ToList();
                var weekLog = trace.Concat(built.Trace).ToList();
                var scheduled = ScheduleSelectedCardio(input, strength, orderedWeekdays, weekNotes, weekLog);
                var (adapted, applied, why) = ApplyReadinessAdaptation(scheduled, input, weekLog);
                return new(scheduled, adapted, applied, why,
                    WeekInvalidReason(adapted, recoveryGroups, minutes, input.CompanionSessions ?? []),
                    weekLimits, weekNotes, weekLog);
            }
        }
        if (best is not null)
            return best with { RuleTrace = [..best.RuleTrace, $"WeekCandidates:{tried};Templates:{templates.Count}"] };
        var rejectedCodes = SortedCodes(rejected);
        var distinctAdvisories = SortedCodes(advisories);
        return new(WorkoutGenerationStatusV2.Limited, [], [], null, rejectedCodes, distinctAdvisories,
            [.. trace, $"WeekCandidates:{tried};Templates:{templates.Count}"],
            input.PolicyVersion, input.CatalogVersion, ComputeHash([], rejectedCodes, distinctAdvisories));
    }

    private sealed record StrengthTemplate(List<PlannedSessionV2> Sessions, List<string> Limits,
        List<string> Notes, List<string> Trace);

    private sealed record DeliveredWeek(List<PlannedSessionV2> Original, List<PlannedSessionV2> Delivered,
        bool Changed, string? Explanation, string? Invalid, List<string> Limits, List<string> Notes, List<string> Trace);

    private const int MaxRecoveryRebuildRounds = 4;

    /// <summary>
    /// Adds the credited groups each pair of strength sessions on consecutive days shares to both
    /// sessions' avoid sets (Sunday to Monday included). False when nothing new was learned.
    /// </summary>
    private static bool AddRecoveryClashes(IReadOnlyList<PlannedSessionV2> week,
        Dictionary<int, string[]> recoveryGroups, Dictionary<int, HashSet<string>> avoid)
    {
        var strength = week.Where(s => s.SplitKind.HasValue).Select(s => (s.SessionIndex, s.Weekday,
            Groups: s.Exercises.SelectMany(e => recoveryGroups[e.ExerciseId]).ToHashSet(StringComparer.Ordinal))).ToArray();
        var learned = false;
        foreach (var first in strength)
        foreach (var second in strength.Where(s => ((int)first.Weekday + 1) % 7 == (int)s.Weekday))
        foreach (var group in first.Groups.Intersect(second.Groups, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            learned |= Avoid(first.SessionIndex).Add(group);
            learned |= Avoid(second.SessionIndex).Add(group);
        }
        return learned;

        HashSet<string> Avoid(int session) => avoid.TryGetValue(session, out var set)
            ? set : avoid[session] = new HashSet<string>(StringComparer.Ordinal);
    }

    private static (int Count, int Exposures, decimal Priority, decimal Demand, long Gap) ScoreWeek(
        WeeklyCalendarCandidateV2 calendar, MuscleAccountingSummaryV2 ledger,
        Dictionary<MuscleGroupV2, WeeklyDemandPreference> demand, TrainingFocus focus)
    {
        var priorities = Enum.GetValues<MuscleGroupV2>().Where(muscle => IsPriorityMuscle(muscle, focus)).ToArray();
        var priority = priorities.Sum(muscle =>
        {
            var entry = ledger.Muscles.FirstOrDefault(candidate => candidate.Muscle == muscle);
            return entry is null ? 0m : Math.Min(entry.DirectSets,
                demand[muscle].PreferredDirectSets ?? entry.DirectSets);
        });
        var matchedDemand = ledger.Muscles.Sum(entry => demand[entry.Muscle].PreferredDirectSets is int target
            ? -Math.Abs(entry.DirectSets - target) : 0m);
        return (calendar.Slots.Count, ledger.Muscles.Count(entry => entry.MeaningfulDirectDays >= 2),
            priority, matchedDemand, -calendar.CircularGapPenalty!.Value);
    }

    private static bool IsPriorityMuscle(MuscleGroupV2 muscle, TrainingFocus focus) =>
        focus == TrainingFocus.GluteSpecialization && muscle == MuscleGroupV2.GluteusMaximus;

    private static string[] SortedCodes(IEnumerable<string> values) =>
        values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static string? WeekInvalidReason(IReadOnlyList<PlannedSessionV2> sessions,
        Dictionary<int, string[]> recoveryGroups, int budget, IReadOnlyList<WeeklyCompanionSlotV2> companions)
    {
        var rows = new List<WorkoutScheduleValidationSession>();
        var unknown = new HashSet<DayOfWeek>();
        var companionMinutes = companions.GroupBy(c => c.Weekday)
            .ToDictionary(group => group.Key, group => group.Sum(c => c.DurationMinutes));
        foreach (var session in sessions)
        {
            var groups = new HashSet<string>(StringComparer.Ordinal);
            if (session.SplitKind.HasValue)
            {
                var extra = session.AttachedFinisher is { Activity: WorkoutActivityType.Walking } walk
                    ? walk.DurationMinutes : 0;
                if (session.Exercises.Count == 0 ||
                    session.EstimatedTotalMinutes - extra + companionMinutes.GetValueOrDefault(session.Weekday) > budget)
                    return PartialCoverageTimeLimitedCode;
                foreach (var e in session.Exercises)
                {
                    var muscles = recoveryGroups[e.ExerciseId];
                    if (muscles.Length == 0) unknown.Add(session.Weekday);
                    groups.UnionWith(muscles);
                }
            }
            rows.Add(new(session.Weekday, session.Activity, MixedActivityWeekScheduleRule.IsHardActivity(session.Activity),
                groups, session.EstimatedTotalMinutes));
        }
        // Saved companions occupy real slots in the week and carry their own demand and duration,
        // so schedule validation sees them alongside generated sessions before any candidate wins.
        rows.AddRange(companions.Select(companion => new WorkoutScheduleValidationSession(
            companion.Weekday, companion.Activity, companion.IsHard, null, companion.DurationMinutes)));
        // A missing credit is not evidence of no overlap. Only adjacency actually needs that proof.
        if (unknown.Any(d => sessions.Any(s => s.SplitKind.HasValue &&
            ((int)s.Weekday - (int)d + 7) % 7 is 1 or 6)))
            return WorkoutScheduleValidationRule.StrengthMuscleMetadataMissing;
        var reasons = WorkoutScheduleValidationRule.Validate(rows, requireStrengthMuscles: false);
        return reasons.Count > 0 ? reasons[0] : null;
    }

    /// <summary>Caps her stated experience at what the catalogue can actually support.</summary>
    private static TrainingExperienceLevel ResolveEffectiveExperience(WorkoutGenerationInputV2 input)
    {
        var promoted = WorkoutExperiencePromotionRule.Resolve(
            input.EffectiveExperience, input.DistinctCompletedWorkoutDays);
        return promoted == TrainingExperienceLevel.Unknown ? TrainingExperienceLevel.Beginner : promoted;
    }

    /// <summary>True when the exercise passes the version-2 eligibility checks.</summary>
    private static bool IsExerciseEligible(
        ExerciseCatalogItemV2 item,
        WorkoutGenerationInputV2 input,
        TrainingExperienceLevel effectiveExperience,
        IReadOnlySet<int> excludedIds,
        PainRestrictionV2[] activeRestrictions)
    {
        if (item.ReviewStatus != CatalogReviewStatusV2.ApprovedWithConditions)
            return false;

        // Timed-only core holds / isometric holds remain optional outside repetition straight-set slots.
        if (item.SupportedTimingMethods is { Count: > 0 } timingMethods &&
            !timingMethods.Contains(ExerciseTimingMethod.StraightSets))
            return false;

        // Gate 53: No routine automatic neck prescription
        if (item.VarietyTag == ExerciseVarietyTag.Neck)
            return false;

        if (excludedIds.Contains(item.ExerciseId))
            return false;

        if (!item.RequiredEquipment.IsSubsetOf(input.AvailableEquipment))
            return false;

        if (item.SupportedExperiences.Count > 0 && !item.SupportedExperiences.Contains(effectiveExperience))
            return false;

        // A novice gets a pulldown until a logged pull-up shows they can do one.
        if (item.Pattern == MovementPattern.VerticalPull &&
            item.RequiredEquipment.Contains(ExerciseEquipmentKind.PullUpBar) &&
            item.RequiredEquipment.All(kind => kind is ExerciseEquipmentKind.PullUpBar or ExerciseEquipmentKind.Bodyweight) &&
            input.EffectiveExperience is not (TrainingExperienceLevel.Intermediate or TrainingExperienceLevel.Advanced) &&
            input.PriorObservedSets?.Any(set => set.ExerciseId == item.ExerciseId && set.RepsCompleted > 0) != true)
            return false;

        foreach (var restriction in activeRestrictions)
        {
            if (restriction.ExerciseId == item.ExerciseId)
                return false;
            if (restriction.BlockedPattern == item.Pattern)
                return false;
            if (restriction.SiteFlag != InjuryFlag.None && (item.Contraindications & restriction.SiteFlag) != InjuryFlag.None)
                return false;
        }

        return true;
    }

    /// <summary>The chosen weekdays in training order.</summary>
    private static DayOfWeek[] OrderWeekdays(IReadOnlySet<DayOfWeek> weekdays) =>
        weekdays.OrderBy(DayOrder).ToArray();

    /// <summary>Position of the day in the week, Sunday last.</summary>
    private static int DayOrder(DayOfWeek day) => day == DayOfWeek.Sunday ? 7 : (int)day;

    /// <summary>The activity a strength style prescribes, defaulting to general strength.</summary>
    private static WorkoutActivityType StrengthActivityFor(StrengthStyleV2 style) => style switch
    {
        StrengthStyleV2.HighVolumeStrength => WorkoutActivityType.HighVolumeStrength,
        StrengthStyleV2.StrengthHighIntensity => WorkoutActivityType.StrengthHighIntensity,
        _ => WorkoutActivityType.GeneralStrength
    };

    /// <summary>Picks the session length through the shared explicit/observed/default resolver.</summary>
    private static int ResolveStrengthSessionDurationMinutes(WorkoutGenerationInputV2 input) =>
        WorkoutTimingEstimatorV2.ResolveDuration(input).Minutes;

    /// <summary>Builds the week's strength sessions from the profile and the split.</summary>
    private static List<PlannedSessionV2> BuildStrengthSessions(
        WorkoutGenerationInputV2 input,
        TrainingExperienceLevel experience,
        StrengthStylePrescriptionSpec styleSpec,
        ExerciseCatalogItemV2[] eligibleCatalog,
        DayOfWeek[] strengthWeekdays,
        WeeklySplitFamilyV2 family,
        int budgetMinutes,
        PainRestrictionV2[] activeRestrictions,
        DateTimeOffset nowUtc,
        List<string> limitations,
        List<string> advisories,
        List<string> trace, IReadOnlyDictionary<MuscleGroupV2, WeeklyDemandPreference> demand,
        Func<int, ExerciseCatalogItemV2, int>? recoveryClash = null)
    {
        var splitKind = family switch
        {
            WeeklySplitFamilyV2.RotatingFullBody or WeeklySplitFamilyV2.ShortMixed => SplitKindV2.FullBody,
            WeeklySplitFamilyV2.UpperLower => SplitKindV2.UpperLower,
            _ => SplitKindV2.Hybrid
        };
        var existingIds = input.ExistingAcceptedPlan?.Exercises.Select(e => e.ExerciseId).ToHashSet() ?? [];
        var priorWeekIds = input.PriorWeekExerciseIds?.ToHashSet() ?? [];
        var isGluteFocus = input.Focus == TrainingFocus.GluteSpecialization;
        var sessionCount = strengthWeekdays.Length;
        var directGluteIds = eligibleCatalog.Where(item => item.MuscleContributions.Any(contribution =>
            contribution.Muscle == MuscleGroupV2.GluteusMaximus && contribution.Kind == MuscleContributionKind.Direct && contribution.CreditPerWorkingSet > 0m))
            .Select(item => item.ExerciseId).ToHashSet();
        var meaningfulGluteDays = 0;

        var sessions = new List<PlannedSessionV2>(sessionCount);
        var usedCounts = new Dictionary<int, int>();
        var usedVarietyTagsThisWeek = new HashSet<ExerciseVarietyTag>();
        var familiarIds = (input.PriorObservedSets ?? [])
            .Where(set => set.SetKind == SetKindV2.Working && set.RepsCompleted > 0 && set.LoadKg >= 0m &&
                set.TechniqueAcceptable && !set.IsDeloadSession && set.LocalDate < input.AccountLocalDate)
            .Select(set => set.ExerciseId).ToHashSet();
        var priorSets = (input.PriorObservedSets ?? []).Where(set => set.SetKind == SetKindV2.Working &&
            set.RepsCompleted > 0 && set.LocalDate >= input.AccountLocalDate.AddDays(-WorkoutPolicyV2.RollingLoadWindowDays) &&
            set.LocalDate < input.AccountLocalDate).ToArray();
        var priorDays = input.PreviousWeekStrengthDays ?? priorSets.Select(set => set.LocalDate).ToHashSet();
        var firstDate = DateForWeekdayInCurrentWeek(input.AccountLocalDate, strengthWeekdays[0]);
        var lowerYesterday = priorSets.Any(set => set.LocalDate == firstDate.AddDays(-1) &&
            input.Catalog.Any(item => item.ExerciseId == set.ExerciseId && IsLowerPattern(item.Pattern)));
        var highRollingLoad = priorDays.Count(date => date >= firstDate.AddDays(-WorkoutPolicyV2.RollingLoadWindowDays) &&
            date < firstDate) >= WorkoutPolicyV2.HighRollingStrengthDayCount;
        if (priorDays.Count > 0 || priorSets.Length > 0)
            trace.Add("Rolling7DayLoadAccounted");
        var upperFirst = lowerYesterday || highRollingLoad;
        var restart = AlternationRestartIndex(family, strengthWeekdays);

        for (var i = 0; i < sessionCount; i++)
        {
            var weekday = strengthWeekdays[i];
            var localDate = DateForWeekdayInCurrentWeek(input.AccountLocalDate, weekday);
            var alternatingSplit = family is WeeklySplitFamilyV2.UpperLower or WeeklySplitFamilyV2.Distributed ||
                (family == WeeklySplitFamilyV2.UpperLowerFull && i < 2);
            var isUpperDay = alternatingSplit && ((i >= restart ? i + 1 : i) % 2 == (upperFirst ? 0 : 1));
            var isLowerDay = alternatingSplit && !isUpperDay;

            var slots = new List<ExerciseCatalogItemV2>();
            var selectionReasons = new Dictionary<int, string>();
            var sessionIdsUsed = new HashSet<int>();
            var remainingMinutes = Math.Max(0, budgetMinutes - WorkoutPolicyV2.DefaultGeneralWarmupMinutes);

            void AddSlot(Func<ExerciseCatalogItemV2, bool> predicate)
            {
                var eligibleIds = eligibleCatalog.Select(item => item.ExerciseId).ToHashSet();
                var removedAnchors = existingIds.Concat(priorWeekIds).Distinct()
                    .Where(id => !sessionIdsUsed.Contains(id))
                    .Select(id => input.Catalog.FirstOrDefault(item => item.ExerciseId == id))
                    .Where(item => item is not null && predicate(item!))
                    .Select(item => item!)
                    .Where(item => !eligibleIds.Contains(item.ExerciseId) || ShouldReplaceAnchor(input, item.ExerciseId))
                    .OrderBy(item => item.ExerciseId)
                    .ToArray();
                var candidates = eligibleCatalog
                    .Where(item => !sessionIdsUsed.Contains(item.ExerciseId) && predicate(item))
                    .ToArray();

                if (removedAnchors.Length > 0)
                {
                    trace.Add(SelectionRestrictionExcludedCode);
                    var primaryRegions = PrimaryRegions(removedAnchors[0]);
                    var replacementPool = candidates
                        .Where(item => !removedAnchors.Any(anchor => anchor.ExerciseId == item.ExerciseId))
                        .Where(item => primaryRegions.Count == 0 || item.MuscleContributions.Any(contribution =>
                            contribution.Kind == MuscleContributionKind.Direct && contribution.CreditPerWorkingSet > 0m &&
                            primaryRegions.Contains(contribution.Muscle)))
                        .ToArray();
                    var rankedReplacements = ExerciseSelectionRankingV2.Rank(replacementPool,
                        CreateSelectionContext(remainingMinutes));
                    bool Fits(ExerciseSelectionCandidateV2 row) =>
                        EstimateSelectionMinutes(row.Exercise, styleSpec, input, experience) <= remainingMinutes;
                    var replacement = LeastClash(rankedReplacements.Where(Fits));
                    if (replacement is null)
                    {
                        trace.Add(NoEquivalentMovementCode);
                        limitations.Add(NoEquivalentMovementCode);
                        return;
                    }
                    trace.Add(CompatibleAlternativeSelectedCode);
                    Accept(replacement);
                    return;
                }

                if (candidates.Length == 0) return;
                var ranked = ExerciseSelectionRankingV2.Rank(candidates, CreateSelectionContext(remainingMinutes));
                if (ranked.Count == 0) return;
                var winner = LeastClash(ranked)!;
                Accept(winner);
                if (existingIds.Contains(winner.Exercise.ExerciseId) || priorWeekIds.Contains(winner.Exercise.ExerciseId))
                    trace.Add(ContinuityAnchorReusedCode);
            }

            // Without a recovery rebuild this is the usual top-ranked row; during one, the
            // highest-ranked row sharing the fewest groups with this session's neighbours.
            ExerciseSelectionCandidateV2? LeastClash(IEnumerable<ExerciseSelectionCandidateV2> rows) =>
                recoveryClash is null ? rows.FirstOrDefault() : rows.MinBy(row => recoveryClash(i, row.Exercise));

            ExerciseSelectionContextV2 CreateSelectionContext(int remaining) =>
                new(input.Goal, input.Focus, experience, demand,
                    familiarIds, priorWeekIds, existingIds, input.PriorObservedSets ?? [],
                    usedCounts.Keys.Concat(sessionIdsUsed).ToHashSet(), usedVarietyTagsThisWeek, remaining);

            void Accept(ExerciseSelectionCandidateV2 winner)
            {
                var item = winner.Exercise;
                slots.Add(item);
                selectionReasons[item.ExerciseId] = winner.ReasonCode;
                sessionIdsUsed.Add(item.ExerciseId);
                if (item.VarietyTag != ExerciseVarietyTag.None) usedVarietyTagsThisWeek.Add(item.VarietyTag);
                usedCounts[item.ExerciseId] = usedCounts.GetValueOrDefault(item.ExerciseId) + 1;
                remainingMinutes = Math.Max(0, remainingMinutes -
                    (int)Math.Ceiling(EstimateSelectionMinutes(item, styleSpec, input, experience)));
            }

            if (!isUpperDay)
            {
                // Gate 57: Dynamic ordering - Hip Thrust leads session 0 if glute-focused, while other sessions can lead with Squat/RDL
                var preferHipThrustFirst = isGluteFocus && (i % 2 == 0);
                if (preferHipThrustFirst)
                {
                    AddSlot(c => IsDirectGlute(c) && c.Pattern is (MovementPattern.HipThrust or MovementPattern.HipHinge));
                }

                // Knee-dominant (Gate 49)
                AddSlot(c => c.Pattern is MovementPattern.SquatPattern or MovementPattern.Lunge);

                // Knee flexion (Gate 49)
                AddSlot(c => c.Pattern == MovementPattern.KneeFlexion);

                // Hip extension (if not already covered by HipThrust/HipHinge above)
                if (!preferHipThrustFirst || !slots.Any(s => s.Pattern is MovementPattern.HipHinge or MovementPattern.HipThrust))
                {
                    var prioritizeDirect = meaningfulGluteDays < WorkoutPolicyV2.TargetDirectGluteDays &&
                        !slots.Any(item => directGluteIds.Contains(item.ExerciseId)) &&
                        eligibleCatalog.Any(item => item.Pattern is (MovementPattern.HipHinge or MovementPattern.HipThrust) &&
                            directGluteIds.Contains(item.ExerciseId));
                    AddSlot(c => c.Pattern is (MovementPattern.HipHinge or MovementPattern.HipThrust) &&
                        (!prioritizeDirect || directGluteIds.Contains(c.ExerciseId)));
                }

                // Gate 56: Direct hip abduction for glute focus
                if (isGluteFocus)
                {
                    AddSlot(c => c.Pattern == MovementPattern.HipAbduction);
                }
            }

            if (!isLowerDay)
            {
                AddSlot(c => c.Pattern is MovementPattern.HorizontalPush or MovementPattern.VerticalPush);
                AddSlot(c => c.Pattern is MovementPattern.VerticalPull or MovementPattern.HorizontalPull);

                // Gate 51: Direct rear delt (weekly mandatory when feasible)
                if (i == 0 || splitKind != SplitKindV2.UpperLower || isUpperDay)
                {
                    AddSlot(c => c.Pattern == MovementPattern.RearDelt);
                }

                // Lateral raise
                if (i > 0 || sessionCount == 1)
                {
                    AddSlot(c => c.Pattern == MovementPattern.LateralRaise);
                }

                // Direct Biceps & Triceps
                AddSlot(c => c.Pattern == MovementPattern.ElbowFlexion);
                AddSlot(c => c.Pattern == MovementPattern.ElbowExtension);
            }

            // Gate 50: Direct Calves (>= 2 sets weekly)
            if (!isUpperDay && (i == 0 || i == sessionCount - 1))
            {
                AddSlot(c => c.Pattern == MovementPattern.CalfRaise);
            }

            // Gate 52: Dynamic Core (target 2 occasions weekly). Every lower day gets its
            // own trunk slot; without it a split lower session drops to three exercises while
            // the paired upper day carries six.
            if (!isUpperDay && (alternatingSplit || i < 2 || sessionCount == 1))
            {
                AddSlot(c => (c.VarietyTag == ExerciseVarietyTag.DynamicCore ||
                          c.Pattern is MovementPattern.AntiExtension or MovementPattern.AntiRotation or MovementPattern.AntiLateralFlexion) &&
                         c.VarietyTag != ExerciseVarietyTag.StaticCore);
            }

            if (family == WeeklySplitFamilyV2.ShortMixed)
            {
                // Alternate compact mixed sessions, keeping a lower movement and a real
                // upper movement each day instead of relabelling a complete upper/lower day.
                var lower = slots.Where(c => IsLowerPattern(c.Pattern)).ToArray();
                var upper = slots.Where(c => c.Pattern is MovementPattern.HorizontalPush or MovementPattern.VerticalPush
                    or MovementPattern.HorizontalPull or MovementPattern.VerticalPull).ToArray();
                if (lower.Length > 0 && upper.Length > 0)
                    slots = [lower[i % lower.Length], upper[i % upper.Length]];
            }

            // Choose the actual work before timing it. A goal is a preference, not grounds
            // for dropping a legal session or returning its final exercise over budget.
            var selection = Fit(useGoal: true);
            if (input.StrengthStyle == StrengthStyleV2.GeneralStrength &&
                (selection.Minutes > budgetMinutes || selection.Work.Count < slots.Count))
            {
                var baseline = Fit(useGoal: false);
                if (baseline.Minutes <= budgetMinutes && (selection.Minutes > budgetMinutes ||
                    baseline.Work.Count > selection.Work.Count))
                {
                    selection = baseline;
                    advisories.Add("GoalPriorityLimited");
                }
            }
            limitations.AddRange(selection.Limits);
            trace.AddRange(selection.Trace);
            advisories.AddRange(selection.Notes);
            if (selection.Minutes > budgetMinutes || selection.Work.Count == 0)
            {
                limitations.Add(PartialCoverageTimeLimitedCode);
                continue;
            }
            advisories.Add(input.StrengthStyle == StrengthStyleV2.GeneralStrength
                ? GoalProgrammingRule.Resolve(input.Goal, input.StrengthStyle, experience, false).ReasonCode
                : "GoalPriorityLimited");
            var optimized = selection.Work;
            var totalMinutes = selection.Minutes;

            (List<PlannedExercisePrescriptionV2> Work, decimal Minutes, List<string> Limits,
                List<string> Notes, List<string> Trace) Fit(bool useGoal)
            {
                List<string> log = [], limits = [], notes = [];
                var ordered = input.Goal == UserGoal.Strength && useGoal
                    ? slots.OrderByDescending(c => c.IsCompound && FamiliarMovement(input, c.ExerciseId))
                        .ThenByDescending(c => c.IsCompound).ToList()
                    : slots;
                var rx = BuildExercisePrescriptions(ordered, styleSpec, input, nowUtc, log,
                    useGoal ? experience : null, selectionReasons);
                if (i == 0 && upperFirst && !alternatingSplit)
                {
                    rx = rx.Select(exercise => IsLowerPattern(exercise.Pattern)
                        ? exercise with { WorkingSets = 1, EstimatedMinutes = EstimateExerciseMinutesFor(
                            eligibleCatalog.Single(item => item.ExerciseId == exercise.ExerciseId), exercise.WarmUpSets,
                            1, exercise.MaxRepetitions, exercise.RestSeconds, input, styleSpec, experience) }
                        : exercise).ToList();
                    log.Add("Rolling7DayInitialLowerVolumeCapped");
                }
                var work = OptimizeSessionToFitBudget(rx, eligibleCatalog, styleSpec, budgetMinutes,
                    input.Focus, limits, notes, log, input, experience, out var minutes);
                return (work, minutes, limits, notes, log);
            }

            if (optimized.Where(exercise => directGluteIds.Contains(exercise.ExerciseId)).Sum(exercise => exercise.WorkingSets)
                >= WorkoutPolicyV2.MeaningfulExposureMinimumDirectSets)
                meaningfulGluteDays++;

            var sessionBreakdown = EstimateSessionBreakdown(optimized,
                eligibleCatalog.ToDictionary(item => item.ExerciseId), input, styleSpec.Style, experience,
                WorkoutPolicyV2.DefaultGeneralWarmupMinutes);
            sessions.Add(new PlannedSessionV2(
                SessionIndex: i,
                Weekday: weekday,
                LocalDate: localDate,
                Activity: StrengthActivityFor(input.StrengthStyle),
                SplitKind: splitKind,
                GeneralWarmupMinutes: WorkoutPolicyV2.DefaultGeneralWarmupMinutes,
                EstimatedTotalMinutes: sessionBreakdown.TotalMinutes,
                PhysicalWorkingSets: optimized.Sum(e => e.WorkingSets),
                Exercises: optimized)
            {
                DurationBreakdown = sessionBreakdown
            });
        }

        AllocateWeeklyDirectVolume(sessions, eligibleCatalog, experience, input, styleSpec, input.Focus, budgetMinutes, limitations, trace, demand,
            allowIncreases: !input.IsReturningAfterDetraining && !upperFirst && !HasPoorReadiness(input.DailyReadiness) &&
                input.Goal != UserGoal.MaintainHealth);
        return sessions;
    }

    /// <summary>
    /// An odd number of alternating days gives the first and last session the same half of the body. When those two are
    /// neighbours in the repeating week (Tuesday start, next Monday last), the alternation shifts by one after the first
    /// rest gap, so the start weekday never costs a training day. Returns the first shifted session.
    /// </summary>
    private static int AlternationRestartIndex(WeeklySplitFamilyV2 family, DayOfWeek[] weekdays)
    {
        static int DaysBetween(DayOfWeek from, DayOfWeek to) => ((int)to - (int)from + 7) % 7;
        if (family != WeeklySplitFamilyV2.Distributed || weekdays.Length % 2 == 0 ||
            DaysBetween(weekdays[^1], weekdays[0]) != 1)
            return int.MaxValue;
        for (var i = 1; i < weekdays.Length; i++)
            if (DaysBetween(weekdays[i - 1], weekdays[i]) > 1)
                return i;
        return int.MaxValue;
    }

    /// <summary>True when the movement pattern trains the lower body.</summary>
    private static bool IsLowerPattern(MovementPattern pattern) => pattern is MovementPattern.SquatPattern
        or MovementPattern.Lunge or MovementPattern.HipHinge or MovementPattern.HipThrust
        or MovementPattern.KneeFlexion or MovementPattern.HipAbduction;

    /// <summary>Distributes the weekly direct sets across the sessions.</summary>
    private static void AllocateWeeklyDirectVolume(List<PlannedSessionV2> sessions,
        ExerciseCatalogItemV2[] catalog, TrainingExperienceLevel experience,
        WorkoutGenerationInputV2 input, StrengthStylePrescriptionSpec styleSpec, TrainingFocus focus,
        int budgetMinutes, List<string> limitations, List<string> trace,
        IReadOnlyDictionary<MuscleGroupV2, WeeklyDemandPreference> demand, bool allowIncreases)
    {
        var byId = catalog.ToDictionary(item => item.ExerciseId);
        foreach (var muscle in Enum.GetValues<MuscleGroupV2>())
        {
            var target = WorkoutPolicyV2.GetWeeklyVolumeTarget(muscle, experience, focus);
            var preference = demand[muscle];
            var evidence = preference.Returning || preference.SuccessfulSetsInWindow > 0 || preference.RepeatedShortfall;
            if (experience == TrainingExperienceLevel.Beginner && !evidence) continue;
            // Stable evidence may only raise the floor inside the reviewed range. A repeated
            // shortfall or a return may bound the target, but never deletes whole exercises.
            var capped = preference.RepeatedShortfall || preference.Returning;
            if (evidence && preference.PreferredDirectSets is int desired)
            {
                if (capped)
                {
                    var bounded = Math.Min(desired, target.MaximumSets);
                    target = new(bounded, bounded);
                }
                else
                {
                    target = new(Math.Clamp(desired, target.MinimumSets, target.MaximumSets), target.MaximumSets);
                }
            }
            decimal DirectTotal() => sessions.SelectMany(session => session.Exercises).Sum(exercise =>
                exercise.WorkingSets * byId[exercise.ExerciseId].MuscleContributions.Where(contribution =>
                    contribution.Muscle == muscle && contribution.Kind == MuscleContributionKind.Direct && contribution.CreditPerWorkingSet > 0m)
                    .Sum(contribution => contribution.CreditPerWorkingSet));
            while ((target.MaximumSets > 0 || preference.RepeatedShortfall) && DirectTotal() > target.MaximumSets)
            {
                var candidate = sessions.SelectMany((session, sessionIndex) => session.Exercises
                        .Select((exercise, exerciseIndex) => (session, sessionIndex, exercise, exerciseIndex)))
                    .Where(candidate => candidate.exercise.WorkingSets > WorkoutPolicyV2.MinimumRoutineWorkingSetsPerExercise &&
                        (!capped || !candidate.exercise.IsPriorityOrCompound) &&
                        byId[candidate.exercise.ExerciseId].MuscleContributions.Any(contribution =>
                            contribution.Muscle == muscle && contribution.Kind == MuscleContributionKind.Direct && contribution.CreditPerWorkingSet > 0m))
                    .OrderByDescending(candidate => candidate.exercise.WorkingSets)
                    .ThenByDescending(candidate => candidate.sessionIndex).FirstOrDefault();
                if (candidate.exercise is null)
                {
                    if (!capped)
                    {
                        var removable = sessions.SelectMany((session, sessionIndex) => session.Exercises
                                .Select((exercise, exerciseIndex) => (session, sessionIndex, exercise, exerciseIndex)))
                            .Where(candidate => !candidate.exercise.IsPriorityOrCompound && candidate.exercise.SupersetGroupId is null &&
                                byId[candidate.exercise.ExerciseId].MuscleContributions.Any(contribution =>
                                    contribution.Muscle == muscle && contribution.Kind == MuscleContributionKind.Direct &&
                                    DirectTotal() - candidate.exercise.WorkingSets * contribution.CreditPerWorkingSet >= target.MinimumSets))
                            .OrderByDescending(candidate => candidate.sessionIndex).FirstOrDefault();
                        if (removable.exercise is not null)
                        {
                            var remaining = removable.session.Exercises.Where((_, index) => index != removable.exerciseIndex)
                                .Select((exercise, index) => exercise with { OrderIndex = index }).ToArray();
                            var remainingBreakdown = EstimateSessionBreakdown(remaining, byId, input,
                                styleSpec.Style, experience, removable.session.GeneralWarmupMinutes);
                            sessions[removable.sessionIndex] = removable.session with
                            {
                                Exercises = remaining,
                                PhysicalWorkingSets = remaining.Sum(exercise => exercise.WorkingSets),
                                EstimatedTotalMinutes = remainingBreakdown.TotalMinutes,
                                DurationBreakdown = remainingBreakdown
                            };
                            trace.Add($"WeeklyDirectAccessoryOccurrenceRemoved:{muscle}:{removable.exercise.ExerciseId}");
                            continue;
                        }
                    }
                    limitations.Add($"WeeklyDirectVolumeAboveTarget:{muscle}");
                    break;
                }
                var exercise = candidate.exercise;
                var exercises = candidate.session.Exercises.ToArray();
                var minutes = EstimateExerciseMinutesFor(byId[exercise.ExerciseId], exercise.WarmUpSets,
                    exercise.WorkingSets - 1, exercise.MaxRepetitions, exercise.RestSeconds,
                    input, styleSpec, experience);

                exercises[candidate.exerciseIndex] = exercise with
                {
                    WorkingSets = exercise.WorkingSets - 1,
                    EstimatedMinutes = minutes
                };
                var reducedBreakdown = EstimateSessionBreakdown(exercises, byId, input,
                    styleSpec.Style, experience, candidate.session.GeneralWarmupMinutes);
                sessions[candidate.sessionIndex] = candidate.session with
                {
                    Exercises = exercises,
                    PhysicalWorkingSets = exercises.Sum(item => item.WorkingSets),
                    EstimatedTotalMinutes = reducedBreakdown.TotalMinutes,
                    DurationBreakdown = reducedBreakdown
                };
                trace.Add($"WeeklyDirectVolumeCapped:{muscle}:{exercise.ExerciseId}");
            }
            if (!allowIncreases) continue;
            // Unavailable equipment coverage (e.g., upper-body pull on bodyweight-only) is disclosed honestly via
            // CheckCoverageGaps rather than blocking feasible strength plans as volume-limited.
            if (!catalog.Any(item => item.MuscleContributions.Any(contribution =>
                    contribution.Muscle == muscle && contribution.Kind == MuscleContributionKind.Direct && contribution.CreditPerWorkingSet > 0m)))
                continue;
            while (DirectTotal() < target.MinimumSets)
            {
                var candidates = sessions.SelectMany((session, sessionIndex) => session.Exercises
                    .Select((exercise, exerciseIndex) => (session, sessionIndex, exercise, exerciseIndex)))
                    .Where(candidate => candidate.exercise.WorkingSets < WorkoutPolicyV2.MaximumWorkingSetsPerExercise &&
                        byId[candidate.exercise.ExerciseId].MuscleContributions.Any(contribution =>
                            contribution.Muscle == muscle && contribution.Kind == MuscleContributionKind.Direct && contribution.CreditPerWorkingSet > 0m))
                    .OrderBy(candidate => candidate.exercise.WorkingSets).ThenBy(candidate => candidate.sessionIndex)
                    .ThenBy(candidate => candidate.exerciseIndex).ToArray();
                var added = false;
                foreach (var candidate in candidates)
                {
                    var exercise = candidate.exercise;
                    var minutes = EstimateExerciseMinutesFor(byId[exercise.ExerciseId], exercise.WarmUpSets,
                        exercise.WorkingSets + 1, exercise.MaxRepetitions, exercise.RestSeconds,
                        input, styleSpec, experience);
                    var exercises = candidate.session.Exercises.ToArray();
                    exercises[candidate.exerciseIndex] = exercise with
                    {
                        WorkingSets = exercise.WorkingSets + 1,
                        EstimatedMinutes = minutes
                    };
                    var addedBreakdown = EstimateSessionBreakdown(exercises, byId, input,
                        styleSpec.Style, experience, candidate.session.GeneralWarmupMinutes);
                    if (addedBreakdown.TotalMinutes > budgetMinutes)
                        continue;
                    sessions[candidate.sessionIndex] = candidate.session with
                    {
                        Exercises = exercises,
                        PhysicalWorkingSets = exercises.Sum(item => item.WorkingSets),
                        EstimatedTotalMinutes = addedBreakdown.TotalMinutes,
                        DurationBreakdown = addedBreakdown
                    };
                    added = true;
                    trace.Add($"WeeklyDirectSetAdded:{muscle}:{exercise.ExerciseId}");
                    break;
                }
                if (added) continue;
                limitations.Add($"WeeklyDirectVolumeBelowTarget:{muscle}");
                break;
            }
        }
    }

    /// <summary>Reviewed target order: direct before indirect, higher credit first, ties by muscle enum.</summary>
    private static string[] OrderedPrimaryTargets(ExerciseCatalogItemV2 item)
    {
        if (!item.HasReviewedMuscleContributions) return [];
        return item.MuscleContributions
            .Where(contribution => contribution.CreditPerWorkingSet > 0m &&
                contribution.Kind is MuscleContributionKind.Direct or MuscleContributionKind.Indirect)
            .GroupBy(contribution => contribution.Muscle)
            .Select(group => group
                .OrderByDescending(contribution => contribution.Kind == MuscleContributionKind.Direct)
                .ThenByDescending(contribution => contribution.CreditPerWorkingSet)
                .First())
            .OrderBy(contribution => contribution.Kind == MuscleContributionKind.Direct ? 0 : 1)
            .ThenByDescending(contribution => contribution.CreditPerWorkingSet)
            .ThenBy(contribution => contribution.Muscle)
            .Select(contribution => contribution.Muscle.ToString())
            .ToArray();
    }

    /// <summary>Reviewed equipment names in ordinal order for stable client display.</summary>
    private static string[] OrderedEquipmentCodes(ExerciseCatalogItemV2 item) =>
        item.RequiredEquipment
            .Where(kind => Enum.IsDefined(kind))
            .Select(kind => kind.ToString())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToArray();

    /// <summary>Minutes one slot is expected to use before the budget optimizer runs.</summary>
    private static decimal EstimateSelectionMinutes(ExerciseCatalogItemV2 item,
        StrengthStylePrescriptionSpec styleSpec,
        WorkoutGenerationInputV2 input,
        TrainingExperienceLevel experience) =>
        EstimateExerciseMinutesFor(item, item.IsCompound ? 1 : 0, styleSpec.DefaultWorkingSets,
            item.IsCompound ? styleSpec.CompoundMaxReps : styleSpec.IsolationMaxReps,
            item.IsCompound ? styleSpec.CompoundRestSeconds : styleSpec.IsolationRestSeconds,
            input, styleSpec, experience);

    /// <summary>The direct regions with the highest reviewed credit for one movement.</summary>
    private static HashSet<MuscleGroupV2> PrimaryRegions(ExerciseCatalogItemV2 item)
    {
        var direct = item.MuscleContributions
            .Where(contribution => contribution.Kind == MuscleContributionKind.Direct &&
                contribution.CreditPerWorkingSet > 0m)
            .ToArray();
        if (direct.Length == 0) return [];
        var highest = direct.Max(contribution => contribution.CreditPerWorkingSet);
        return direct.Where(contribution => contribution.CreditPerWorkingSet == highest)
            .Select(contribution => contribution.Muscle).ToHashSet();
    }

    /// <summary>True when repeated skips or a verified plateau justify replacing the anchor.</summary>
    private static bool ShouldReplaceAnchor(WorkoutGenerationInputV2 input, int exerciseId)
    {
        var sessions = (input.PriorObservedSets ?? [])
            .Where(set => set.ExerciseId == exerciseId && set.SetKind == SetKindV2.Working &&
                !set.IsDeloadSession && set.LocalDate < input.AccountLocalDate && set.SessionId != Guid.Empty)
            .GroupBy(set => set.SessionId)
            .Select(group => new
            {
                Date = group.Max(set => set.LocalDate),
                Sets = group.ToArray()
            })
            .OrderByDescending(session => session.Date)
            .ToArray();
        if (sessions.Length >= 2 &&
            sessions[0].Sets.All(set => set.RepsCompleted == 0) &&
            sessions[1].Sets.All(set => set.RepsCompleted == 0)) return true;
        if (sessions.Length < WorkoutPolicyV2.GlutePlateauObservationWeeks) return false;
        var recent = sessions.Take(WorkoutPolicyV2.GlutePlateauObservationWeeks).ToArray();
        var loads = recent.Select(session => session.Sets[0].LoadKg).Distinct().ToArray();
        var totals = recent.Select(session => session.Sets.Sum(set => set.RepsCompleted)).Distinct().Count();
        return loads.Length == 1 && totals == 1;
    }

    private static bool FamiliarMovement(WorkoutGenerationInputV2 input, int id) =>
        input.PriorObservedSets?.Any(s => s.ExerciseId == id && s.SetKind == SetKindV2.Working &&
            s.RepsCompleted > 0 && s.LoadKg >= 0 && s.TechniqueAcceptable && !s.IsDeloadSession &&
            s.LocalDate < input.AccountLocalDate) == true;

    private static bool IsDirectGlute(ExerciseCatalogItemV2 item) => item.MuscleContributions.Any(c =>
        c.Kind == MuscleContributionKind.Direct && c.CreditPerWorkingSet > 0 &&
        c.Muscle is MuscleGroupV2.GluteusMaximus or MuscleGroupV2.HipAbductors);

    /// <summary>Turns the chosen exercises into prescriptions with the shared response policy.</summary>
    private static List<PlannedExercisePrescriptionV2> BuildExercisePrescriptions(
        List<ExerciseCatalogItemV2> slots,
        StrengthStylePrescriptionSpec styleSpec,
        WorkoutGenerationInputV2 input,
        DateTimeOffset nowUtc,
        List<string> trace,
        TrainingExperienceLevel? goalExperience = null,
        IReadOnlyDictionary<int, string>? selectionReasons = null)
    {
        _ = trace;
        if (slots.Count == 0) return [];
        var experience = ResolveEffectiveExperience(input);
        var recoveryIsAdequate = !HasPoorReadiness(input.DailyReadiness);
        var hasBaseline = slots.Any(item =>
            input.BaselineWorkingSetsByExerciseId.TryGetValue(item.ExerciseId, out var baseline) && baseline > 0);
        var painSafetyHold = HasPainSafetyHold(input, slots);
        var responseInputs = new List<TrainingResponseExerciseInput>(slots.Count);
        var drafts = new List<ResponseDraft>(slots.Count);
        for (var idx = 0; idx < slots.Count; idx++)
        {
            var item = slots[idx];
            var dose = styleSpec;
            if (goalExperience is { } goalExperienceValue && styleSpec.Style == StrengthStyleV2.GeneralStrength)
            {
                var returning = input.IsReturningAfterDetraining || input.ActivePainRestrictions?.Any(r =>
                    r.IsResolved && r.ConservativeReturnSessionsCompleted < WorkoutPolicyV2.ConservativeReturnSessionCount &&
                    (r.ExerciseId == item.ExerciseId || r.BlockedPattern == item.Pattern)) == true;
                dose = GoalProgrammingRule.Resolve(input.Goal, styleSpec.Style, goalExperienceValue,
                    FamiliarMovement(input, item.ExerciseId), returning).PreferredDose;
            }
            var isPriority = item.IsCompound || (input.Focus == TrainingFocus.GluteSpecialization && IsDirectGlute(item));
            var currentAccepted = input.CurrentWorkingSetsByExerciseId.TryGetValue(item.ExerciseId, out var currentSets) && currentSets > 0
                ? currentSets : (int?)null;
            var workingSets = currentAccepted ?? dose.DefaultWorkingSets;
            var minReps = item.IsCompound ? dose.CompoundMinReps : dose.IsolationMinReps;
            var maxReps = item.IsCompound ? dose.CompoundMaxReps : dose.IsolationMaxReps;
            var restSeconds = item.IsCompound ? dose.CompoundRestSeconds : dose.IsolationRestSeconds;
            var warmupSets = item.IsCompound ? 1 : 0;
            var baseline = input.BaselineWorkingSetsByExerciseId.TryGetValue(item.ExerciseId, out var baselineSets) && baselineSets > 0
                ? baselineSets : (int?)null;
            if (currentAccepted is not null)
                baseline = Math.Max(baseline ?? currentAccepted.Value, dose.DefaultWorkingSets);
            var slotId = ResponseSlotId(slots, idx);
            responseInputs.Add(new TrainingResponseExerciseInput(
                new TrainingResponseExercise(item.ExerciseId, item.Pattern.ToString(), item.IsCompound, item.IsUnilateral,
                    item.IsBodyweightOnly, item.MinimumLoadIncrementKg, OrderedEquipmentCodes(item), item.IsGluteDominant),
                new TrainingResponsePrescription(workingSets, minReps, maxReps, dose.TargetRir, restSeconds,
                    idx, slotId, !isPriority, baseline),
                LatestObservedLoad(input.PriorObservedSets, item.ExerciseId),
                BuildResponseExposures(input.PriorObservedSets, item.ExerciseId)));
            drafts.Add(new ResponseDraft(item, dose, isPriority, workingSets, minReps, maxReps, restSeconds, warmupSets));
        }

        var response = TrainingResponsePolicy.EvaluateSession(new TrainingResponseSessionInput(
            responseInputs,
            ReturningAfterDetraining: hasBaseline && input.IsReturningAfterDetraining,
            RecoveryAdequate: recoveryIsAdequate,
            HasUnresolvedPainOrSafetyStop: painSafetyHold,
            IsBeginner: experience == TrainingExperienceLevel.Beginner &&
                input.StrengthStyle != StrengthStyleV2.StrengthHighIntensity));
        var transientRecovery = !recoveryIsAdequate &&
            response.SetPlan.ExplanationCode == TrainingResponsePolicy.RecoveryReduceExplanationCode;
        var list = new List<PlannedExercisePrescriptionV2>(slots.Count);
        for (var idx = 0; idx < drafts.Count; idx++)
        {
            var draft = drafts[idx];
            var item = draft.Item;
            var decision = response.Exercises[idx];
            var appliedDecision = transientRecovery && decision.Action == TrainingResponseAction.ReduceRecoveryDemand
                ? decision with
                {
                    Action = TrainingResponseAction.Hold,
                    ExplanationCode = TrainingResponsePolicy.HoldExplanationCode
                }
                : decision;
            var workingSets = transientRecovery
                ? draft.WorkingSets
                : response.SetPlan.WorkingSetsByExerciseId.TryGetValue(item.ExerciseId, out var plannedSets)
                    ? plannedSets
                    : appliedDecision.WorkingSets;
            var painOverride = ResolvePainOverride(item, input, nowUtc,
                LatestObservedLoad(input.PriorObservedSets, item.ExerciseId));
            var (loadStatus, prescribedLoad, reason) = ResolveResponseLoad(item, appliedDecision, painOverride);
            var estMinutes = EstimateExerciseMinutesFor(item, draft.WarmUpSets, workingSets, draft.MaxReps,
                draft.RestSeconds, input, styleSpec, experience);
            var setChanged = workingSets != draft.WorkingSets;
            var planExplanation = response.SetPlan.ExplanationCode;
            var explanation = planExplanation is TrainingResponsePolicy.ReturnReduceExplanationCode or
                TrainingResponsePolicy.SystemicRecoveryExplanationCode or TrainingResponsePolicy.RestoreExplanationCode
                ? planExplanation
                : setChanged ? planExplanation : appliedDecision.ExplanationCode;

            list.Add(new PlannedExercisePrescriptionV2(
                OrderIndex: idx,
                ExerciseId: item.ExerciseId,
                ExerciseName: item.Name,
                Pattern: item.Pattern,
                IsPriorityOrCompound: draft.IsPriority,
                WarmUpSets: draft.WarmUpSets,
                WorkingSets: workingSets,
                MinRepetitions: draft.MinReps,
                MaxRepetitions: draft.MaxReps,
                TargetRir: draft.Dose.TargetRir,
                RestSeconds: draft.RestSeconds,
                LoadStatus: loadStatus,
                PrescribedLoadKg: prescribedLoad,
                EstimatedMinutes: estMinutes,
                SupersetGroupId: null,
                SelectionReasonCode: selectionReasons?.GetValueOrDefault(item.ExerciseId) ?? reason)
            {
                PrimaryTargets = OrderedPrimaryTargets(item),
                EquipmentCodes = OrderedEquipmentCodes(item),
                ResponseBeforeWorkingSets = draft.WorkingSets,
                ResponseAfterWorkingSets = workingSets,
                ResponseExplanationCode = explanation,
                ResponseTargetRir = appliedDecision.TargetRir,
                ResponseMaxRir = appliedDecision.MaxRir
            });
        }

        return list;
    }

    private static bool HasPainSafetyHold(WorkoutGenerationInputV2 input, List<ExerciseCatalogItemV2> slots)
    {
        var restrictions = input.ActivePainRestrictions ?? [];
        if (restrictions.Any(restriction => !restriction.IsResolved)) return true;
        return restrictions.Any(restriction => restriction.IsResolved &&
            restriction.ConservativeReturnSessionsCompleted < WorkoutPolicyV2.ConservativeReturnSessionCount &&
            slots.Any(item => restriction.ExerciseId == item.ExerciseId || restriction.BlockedPattern == item.Pattern));
    }

    private sealed record ResponseDraft(ExerciseCatalogItemV2 Item, StrengthStylePrescriptionSpec Dose, bool IsPriority,
        int WorkingSets, int MinReps, int MaxReps, int RestSeconds, int WarmUpSets);

    private sealed record PainOverride(SessionLoadStatusV2 Status, decimal? LoadKg, string ReasonCode);

    private static (SessionLoadStatusV2 Status, decimal? LoadKg, string Reason) ResolveResponseLoad(
        ExerciseCatalogItemV2 item, TrainingResponseDecision decision, PainOverride? painOverride)
    {
        if (painOverride is { } pain) return (pain.Status, pain.LoadKg, pain.ReasonCode);
        if (item.IsBodyweightOnly)
            return (SessionLoadStatusV2.BodyweightZeroAddedLoad, 0m, WorkoutProgressionAndRecoveryV2.BodyweightZeroLoadCode);
        if (decision.Action == TrainingResponseAction.Calibrate || decision.PrescribedLoadKg is null)
            return (SessionLoadStatusV2.CalibrationRequired, null, WorkoutProgressionAndRecoveryV2.CalibrationRequiredCode);
        return (SessionLoadStatusV2.PrescribedLoad, decision.PrescribedLoadKg, decision.ExplanationCode);
    }

    private static PainOverride? ResolvePainOverride(ExerciseCatalogItemV2 item, WorkoutGenerationInputV2 input,
        DateTimeOffset nowUtc, decimal? latestLoad)
    {
        if (item.IsBodyweightOnly) return null;
        var restrictions = input.ActivePainRestrictions ?? [];
        if (restrictions.Any(restriction => restriction.IsResolved && restriction.RequiresReturnCalibration &&
            restriction.ConservativeReturnSessionsCompleted < WorkoutPolicyV2.ConservativeReturnSessionCount &&
            (restriction.ExerciseId == item.ExerciseId || restriction.BlockedPattern == item.Pattern)))
            return new(SessionLoadStatusV2.CalibrationRequired, null,
                WorkoutProgressionAndRecoveryV2.CalibrationRequiredCode);
        var resolved = restrictions.FirstOrDefault(restriction => restriction.IsResolved &&
            (restriction.ExerciseId == item.ExerciseId || restriction.BlockedPattern == item.Pattern) &&
            restriction.ConservativeReturnSessionsCompleted < WorkoutPolicyV2.ConservativeReturnSessionCount);
        if (resolved is null) return null;
        var baseline = resolved.ReturnBaselineLoadKg ?? latestLoad;
        if (baseline is null) return null;
        var painReturn = WorkoutProgressionAndRecoveryV2.EvaluatePainReturn(resolved, nowUtc, baseline,
            item.MinimumLoadIncrementKg);
        return painReturn.CanReturnWithConservativeLoad
            ? new(SessionLoadStatusV2.ConservativeReturnLoad, painReturn.ConservativeLoadKg, painReturn.ReasonCode)
            : null;
    }

    private static decimal? LatestObservedLoad(IReadOnlyList<ObservedSetRecordV2>? prior, int exerciseId)
    {
        var latest = (prior ?? [])
            .Where(set => set.ExerciseId == exerciseId && set.SetKind == SetKindV2.Working &&
                !set.IsDeloadSession && set.LoadKg > 0m && set.RepsCompleted > 0)
            .OrderByDescending(set => set.CompletedAtUtc)
            .ThenByDescending(set => set.LocalDate)
            .ThenByDescending(set => set.SessionId)
            .ThenBy(set => set.SetNumber)
            .FirstOrDefault();
        return latest?.LoadKg;
    }

    private static TrainingResponseExposure[] BuildResponseExposures(
        IReadOnlyList<ObservedSetRecordV2>? prior, int exerciseId)
    {
        if (prior is null || prior.Count == 0) return [];
        var result = new List<TrainingResponseExposure>();
        foreach (var group in prior
            .Where(set => set.ExerciseId == exerciseId && set.SetKind == SetKindV2.Working)
            .GroupBy(set => set.SessionId))
        {
            var rows = group.OrderBy(set => set.SetNumber).ToArray();
            var first = rows[0];
            var prescription = first.Prescription;
            var complete = prescription is not null && rows.All(row => row.Prescription == prescription);
            var sets = rows.Select(row => new TrainingResponseSet(row.SetNumber, row.RepsCompleted, row.LoadKg,
                row.RirActual, row.TechniqueAcceptable, row.LeftSideReps, row.RightSideReps)).ToArray();
            result.Add(new TrainingResponseExposure(first.SessionId, first.LocalDate, first.CompletedAtUtc, exerciseId,
                prescription?.RequiredWorkingSets ?? 0, prescription?.MinimumReps ?? 0,
                prescription?.MaximumReps ?? 0, prescription?.TargetRir ?? 0,
                prescription?.RestSeconds ?? 0, prescription?.OrderIndex ?? -1, prescription?.Slot,
                false, prescription?.EquipmentCodes ?? [], sets, complete, rows.Any(row => row.IsDeloadSession)));
        }
        return result.OrderByDescending(exposure => exposure.CompletedAtUtc)
            .ThenByDescending(exposure => exposure.LocalDate)
            .ThenByDescending(exposure => exposure.SessionId)
            .ToArray();
    }

    private static string ResponseSlotId(List<ExerciseCatalogItemV2> slots, int index)
    {
        var key = ResponseLogicalSlotKey(slots[index].Pattern);
        var count = 0;
        for (var prior = 0; prior < index; prior++)
            if (string.Equals(ResponseLogicalSlotKey(slots[prior].Pattern), key, StringComparison.Ordinal)) count++;
        return $"v2-{key}-{count}";
    }

    private static string ResponseLogicalSlotKey(MovementPattern pattern) => pattern switch
    {
        MovementPattern.SquatPattern or MovementPattern.Lunge => "KneeDominant",
        MovementPattern.HipHinge or MovementPattern.HipThrust => "HipDominant",
        MovementPattern.HorizontalPush or MovementPattern.VerticalPush => "UpperPush",
        MovementPattern.HorizontalPull or MovementPattern.VerticalPull => "UpperPull",
        MovementPattern.AntiExtension or MovementPattern.AntiRotation or MovementPattern.AntiLateralFlexion => "Trunk",
        _ => pattern.ToString()
    };

    /// <summary>Trims exercises and sets until the session fits, preserving one useful set when possible.</summary>
    private static List<PlannedExercisePrescriptionV2> OptimizeSessionToFitBudget(
        List<PlannedExercisePrescriptionV2> exercises,
        ExerciseCatalogItemV2[] eligibleCatalog,
        StrengthStylePrescriptionSpec styleSpec,
        int budgetMinutes,
        TrainingFocus focus,
        List<string> limitations,
        List<string> advisories,
        List<string> trace,
        WorkoutGenerationInputV2 input,
        TrainingExperienceLevel experience,
        out decimal totalMinutes)
    {
        var catalogById = eligibleCatalog.ToDictionary(c => c.ExerciseId);
        var working = exercises.ToList();
        decimal Total() => EstimateSessionBreakdown(working, catalogById, input,
            styleSpec.Style, experience, WorkoutPolicyV2.DefaultGeneralWarmupMinutes).TotalMinutes;
        totalMinutes = Total();
        if (totalMinutes <= budgetMinutes)
            return working;

        if (styleSpec.Style != StrengthStyleV2.StrengthHighIntensity)
        {
            working = ApplyCompatibleSupersets(working, catalogById, trace);
            totalMinutes = Total();
            if (totalMinutes <= budgetMinutes)
            {
                advisories.Add("CompatibleSupersetsAppliedForDuration");
                trace.Add(SupersetAppliedForBudgetCode);
                return Reindex(working);
            }
        }

        while (totalMinutes > budgetMinutes && working.Count > 1)
        {
            var removable = working.Select((ex, idx) => new { ex, idx }).Reverse()
                .FirstOrDefault(x => !x.ex.IsPriorityOrCompound &&
                    !(focus == TrainingFocus.GluteSpecialization &&
                      catalogById.TryGetValue(x.ex.ExerciseId, out var c) && c.IsGluteDominant));
            if (removable is null)
                break;
            working.RemoveAt(removable.idx);
            totalMinutes = Total();
            limitations.Add(PartialCoverageTimeLimitedCode);
            trace.Add($"TrimmedAccessory:{removable.ex.ExerciseId}");
            trace.Add($"{DurationTrimmedForBudgetCode}:{removable.ex.ExerciseId}");
        }

        var setOrder = working.Select((exercise, index) => new { exercise, index })
            .OrderBy(item => item.exercise.IsPriorityOrCompound ? 1 : 0)
            .ThenByDescending(item => item.index)
            .Select(item => item.index)
            .ToArray();
        foreach (var index in setOrder)
        {
            while (totalMinutes > budgetMinutes && working[index].WorkingSets > 1)
            {
                var exercise = working[index];
                var sets = exercise.WorkingSets - 1;
                working[index] = exercise with
                {
                    WorkingSets = sets,
                    EstimatedMinutes = EstimateExerciseMinutesFor(catalogById[exercise.ExerciseId],
                        exercise.WarmUpSets, sets, exercise.MaxRepetitions, exercise.RestSeconds,
                        input, styleSpec, experience)
                };
                totalMinutes = Total();
                limitations.Add(PartialCoverageTimeLimitedCode);
                trace.Add($"TrimmedSets:{exercise.ExerciseId}:{sets}");
                trace.Add($"{SetReducedForBudgetCode}:{exercise.ExerciseId}:{sets}");
                if (sets == 1)
                    trace.Add($"{SingleSetFallbackCode}:{exercise.ExerciseId}");
            }
            if (totalMinutes <= budgetMinutes)
                break;
        }

        while (totalMinutes > budgetMinutes && working.Count > 1)
        {
            var index = working.Select((exercise, i) => new { exercise, i })
                .Where(item => !item.exercise.IsPriorityOrCompound)
                .Select(item => item.i)
                .LastOrDefault(-1);
            if (index < 0)
                index = working.Count - 1;
            var removed = working[index];
            working.RemoveAt(index);
            totalMinutes = Total();
            limitations.Add(PartialCoverageTimeLimitedCode);
            trace.Add($"TrimmedExercise:{removed.ExerciseId}");
            trace.Add($"{DurationTrimmedForBudgetCode}:{removed.ExerciseId}");
        }

        if (totalMinutes > budgetMinutes && working.Count == 1)
        {
            var preferred = working[0];
            var alternatives = eligibleCatalog
                .Where(item => item.ExerciseId != preferred.ExerciseId &&
                    item.Pattern == preferred.Pattern)
                .OrderBy(item => item.SetupMinutes).ThenBy(item => item.ExerciseId)
                .ToArray();
            foreach (var alternative in alternatives)
            {
                var warmupSets = alternative.IsCompound ? 1 : 0;
                var replacement = preferred with
                {
                    ExerciseId = alternative.ExerciseId,
                    ExerciseName = alternative.Name,
                    Pattern = alternative.Pattern,
                    IsPriorityOrCompound = alternative.IsCompound ||
                        (focus == TrainingFocus.GluteSpecialization && IsDirectGlute(alternative)),
                    WarmUpSets = warmupSets,
                    WorkingSets = 1,
                    LoadStatus = alternative.IsBodyweightOnly
                        ? SessionLoadStatusV2.BodyweightZeroAddedLoad
                        : SessionLoadStatusV2.CalibrationRequired,
                    PrescribedLoadKg = alternative.IsBodyweightOnly ? 0m : null,
                    EstimatedMinutes = EstimateExerciseMinutesFor(alternative, warmupSets, 1,
                        preferred.MaxRepetitions, preferred.RestSeconds, input, styleSpec, experience),
                    PrimaryTargets = OrderedPrimaryTargets(alternative),
                    EquipmentCodes = OrderedEquipmentCodes(alternative)
                };
                var trial = new List<PlannedExercisePrescriptionV2> { replacement };
                var trialMinutes = EstimateSessionBreakdown(trial, catalogById, input,
                    styleSpec.Style, experience, WorkoutPolicyV2.DefaultGeneralWarmupMinutes).TotalMinutes;
                if (trialMinutes > budgetMinutes)
                    continue;
                trace.Add($"{DurationTrimmedForBudgetCode}:{preferred.ExerciseId}");
                trace.Add($"SafeAlternativeForTimeBudget:{preferred.ExerciseId}->{alternative.ExerciseId}");
                limitations.Add(PartialCoverageTimeLimitedCode);
                totalMinutes = trialMinutes;
                return Reindex(trial);
            }
        }

        if (totalMinutes > budgetMinutes)
        {
            trace.Add(NoFitWithinTimeBudgetCode);
            limitations.Add(NoFitWithinTimeBudgetCode);
            totalMinutes = Total();
            return [];
        }

        return Reindex(working);
    }

    /// <summary>Pairs compatible non-competing accessories into supersets.</summary>
    private static List<PlannedExercisePrescriptionV2> ApplyCompatibleSupersets(
        List<PlannedExercisePrescriptionV2> exercises,
        Dictionary<int, ExerciseCatalogItemV2> catalogById,
        List<string> trace)
    {
        var result = exercises.ToList();
        var nextGroupId = 1;
        var paired = new HashSet<int>();
        for (var i = 0; i < result.Count; i++)
        {
            if (paired.Contains(i) || result[i].IsPriorityOrCompound)
                continue;
            var first = result[i];
            for (var j = i + 1; j < result.Count; j++)
            {
                if (paired.Contains(j) || result[j].IsPriorityOrCompound)
                    continue;
                var second = result[j];
                if (!AreSupersetCompatible(first, second, catalogById))
                    continue;
                var groupId = nextGroupId++;
                paired.Add(i);
                paired.Add(j);
                result[i] = first with { SupersetGroupId = groupId };
                result[j] = second with { SupersetGroupId = groupId };
                trace.Add($"SupersetPaired:{first.ExerciseId}+{second.ExerciseId}");
                break;
            }
        }
        return result;
    }

    /// <summary>True when two exercises may share a non-competing superset.</summary>
    private static bool AreSupersetCompatible(
        PlannedExercisePrescriptionV2 a,
        PlannedExercisePrescriptionV2 b,
        Dictionary<int, ExerciseCatalogItemV2> catalogById)
    {
        if (!catalogById.TryGetValue(a.ExerciseId, out var itemA) ||
            !catalogById.TryGetValue(b.ExerciseId, out var itemB))
            return false;
        if (a.IsPriorityOrCompound || b.IsPriorityOrCompound || itemA.IsCompound || itemB.IsCompound)
            return false;
        if (itemA.Pattern == itemB.Pattern)
            return false;
        var directA = itemA.MuscleContributions.Where(c => c.Kind == MuscleContributionKind.Direct && c.CreditPerWorkingSet > 0m)
            .Select(c => c.Muscle).ToHashSet();
        var directB = itemB.MuscleContributions.Where(c => c.Kind == MuscleContributionKind.Direct && c.CreditPerWorkingSet > 0m)
            .Select(c => c.Muscle).ToHashSet();
        if (directA.Overlaps(directB))
            return false;
        if (itemA.SupersetCompatibilityGroup is { Length: > 0 } groupA ||
            itemB.SupersetCompatibilityGroup is { Length: > 0 })
        {
            if (string.IsNullOrWhiteSpace(itemA.SupersetCompatibilityGroup) ||
                string.IsNullOrWhiteSpace(itemB.SupersetCompatibilityGroup) ||
                !string.Equals(itemA.SupersetCompatibilityGroup, itemB.SupersetCompatibilityGroup, StringComparison.Ordinal))
                return false;
        }
        var stationA = itemA.RequiredEquipment.Where(kind => kind != ExerciseEquipmentKind.Bodyweight).ToHashSet();
        var stationB = itemB.RequiredEquipment.Where(kind => kind != ExerciseEquipmentKind.Bodyweight).ToHashSet();
        if (stationA.Overlaps(stationB))
            return false;
        return true;
    }

    /// <summary>Session minutes from the shared estimator, including transitions and shared rest.</summary>
    private static WorkoutTimingBreakdownV2 EstimateSessionBreakdown(
        IReadOnlyList<PlannedExercisePrescriptionV2> exercises,
        Dictionary<int, ExerciseCatalogItemV2> catalogById,
        WorkoutGenerationInputV2 input,
        StrengthStyleV2 style,
        TrainingExperienceLevel experience,
        int preparationMinutes) =>
        WorkoutTimingEstimatorV2.EstimateSession(exercises.Select(exercise =>
            new WorkoutTimingExerciseV2(catalogById[exercise.ExerciseId], exercise,
                exercise.IsPriorityOrCompound, exercise.OrderIndex, exercise.SupersetGroupId ?? 0)
            {
                Style = style,
                Experience = experience,
                ObservedSetupSeconds = ObservedSetupSecondsFor(input, exercise.ExerciseId)
            }), preparationMinutes);

    /// <summary>One exercise's share of timing from the shared estimator.</summary>
    private static decimal EstimateExerciseMinutesFor(
        ExerciseCatalogItemV2 item,
        int warmupSets,
        int workingSets,
        int maxReps,
        int restSeconds,
        WorkoutGenerationInputV2 input,
        StrengthStylePrescriptionSpec styleSpec,
        TrainingExperienceLevel experience) =>
        WorkoutTimingEstimatorV2.EstimateExercise(item, styleSpec, experience, workingSets, maxReps,
            restSeconds, warmupSets, ObservedSetupSecondsFor(input, item.ExerciseId), isSupersetMember: false)
            .TotalMinutes;

    private static decimal? ObservedSetupSecondsFor(WorkoutGenerationInputV2 input, int exerciseId) =>
        (input.PriorExerciseTimings ?? [])
            .Where(timing => timing.ExerciseId == exerciseId && timing.Style == input.StrengthStyle &&
                timing.LocalDate < input.AccountLocalDate && timing.InterruptionExcluded &&
                timing.PrescriptionComplete && timing.ObservedSetupSeconds >= 0m &&
                timing.ObservedExecutionSeconds > 0m)
            .OrderByDescending(timing => timing.LocalDate)
            .ThenByDescending(timing => timing.SessionId)
            .Select(timing => (decimal?)timing.ObservedSetupSeconds)
            .FirstOrDefault();

    private static List<PlannedExercisePrescriptionV2> Reindex(List<PlannedExercisePrescriptionV2> exercises)
    {
        for (var i = 0; i < exercises.Count; i++)
            exercises[i] = exercises[i] with { OrderIndex = i };
        return exercises;
    }

    /// <summary>Places the chosen cardio activities on the week.</summary>
    private static List<PlannedSessionV2> ScheduleSelectedCardio(
        WorkoutGenerationInputV2 input,
        List<PlannedSessionV2> strengthSessions,
        DayOfWeek[] orderedAvailableWeekdays,
        List<string> advisories,
        List<string> trace)
    {
        var selectedCardio = input.SelectedActivities
            .Where(WorkoutPolicyV2.IsCardioActivitySupportedInV2)
            .OrderBy(a => (int)a)
            .ToArray();

        if (selectedCardio.Length == 0)
            return strengthSessions;

        var result = strengthSessions.ToList();
        var companions = input.CompanionSessions ?? [];
        var strengthDays = result.Select(s => s.Weekday).ToHashSet();
        var nonStrengthDays = orderedAvailableWeekdays.Where(d => !strengthDays.Contains(d)).ToArray();

        foreach (var cardio in selectedCardio)
        {
            var adequateRecovery = !HasPoorReadiness(input.DailyReadiness);
            var cardioProgression = WorkoutProgressionAndRecoveryV2.EvaluateCardioProgression(cardio,
                input.PriorCardioActuals?.Where(row => row.LocalDate <= input.AccountLocalDate).ToArray(), allowProgression: adequateRecovery);
            var hasExplicitDuration = input.SessionDurationMinutesByActivity.TryGetValue(cardio, out var m) && m > 0;
            var requestedMinutes = hasExplicitDuration
                ? (cardioProgression.ReasonCode == "SingleVariableDurationStepRecommended" &&
                   cardioProgression.RecommendedDurationMinutes is { } stepMin && stepMin > 0
                    ? Math.Min(m, stepMin)
                    : m)
                : (cardioProgression.RecommendedDurationMinutes ?? 25);
            if (!adequateRecovery && cardioProgression.RecommendedDurationMinutes is > 0)
                requestedMinutes = Math.Min(requestedMinutes, cardioProgression.RecommendedDurationMinutes.Value);
            if (cardioProgression.ReasonCode == "SingleVariableDurationStepRecommended")
                trace.Add($"CardioProgression:{cardio}:{cardioProgression.ReasonCode}:{requestedMinutes}m");

            DayOfWeek? standaloneDay = nonStrengthDays.Cast<DayOfWeek?>().FirstOrDefault(d =>
                result.Count(s => s.Weekday == d) + companions.Count(c => c.Weekday == d) <
                    WorkoutPolicyV2.MaximumIndependentSessionsPerDay &&
                companions.All(c => c.Weekday != d || c.Activity != cardio));
            var standalone = standaloneDay is not null;
            if (!standalone)
            {
                if (strengthSessions.Count == 0 || result[0].Exercises.Count == 0 || result[0].AttachedFinisher is not null) continue;
                requestedMinutes = Math.Min(requestedMinutes, WorkoutPolicyV2.MaximumPostStrengthFinisherMinutes);
                // Only the explicitly selected post-strength walk has a separate time allowance.
                if (cardio != WorkoutActivityType.Walking)
                {
                    var remaining = ResolveStrengthSessionDurationMinutes(input) - strengthSessions[0].EstimatedTotalMinutes;
                    requestedMinutes = Math.Min(requestedMinutes, (int)Math.Max(0m, remaining));
                }
                if (requestedMinutes == 0) continue;
            }

            // Offset only this optional activity in the actual placement week. This is
            // not a clinical target, and never converts past work into a new preference.
            if (input.Goal == UserGoal.MaintainHealth)
            {
                if (!adequateRecovery) continue;
                var date = standalone ? DateForWeekdayInCurrentWeek(input.AccountLocalDate, standaloneDay!.Value)
                    : strengthSessions[0].LocalDate;
                var completed = WorkoutProgressionAndRecoveryV2.CompletedMinutesThisWeek(cardio, input.AccountLocalDate,
                    date, input.PriorCardioActuals);
                // A reviewed standalone protocol is one bout, not a freely divisible
                // finisher. Do not invent a shorter protocol to use residual minutes.
                if (standalone && completed is > 0) continue;
                requestedMinutes = (int)Math.Max(0L, requestedMinutes - completed.GetValueOrDefault());
                if (requestedMinutes == 0) continue;
            }

            if (standalone)
            {
                var targetDay = standaloneDay!.Value;
                result.Add(new PlannedSessionV2(
                    SessionIndex: result.Count,
                    Weekday: targetDay,
                    LocalDate: DateForWeekdayInCurrentWeek(input.AccountLocalDate, targetDay),
                    Activity: cardio,
                    SplitKind: null,
                    GeneralWarmupMinutes: 5,
                    EstimatedTotalMinutes: requestedMinutes,
                    PhysicalWorkingSets: 0,
                    Exercises: [],
                    CardioIntensity: CardioIntensityBandV2.Moderate));
                trace.Add($"CardioScheduledStandalone:{cardio}:{targetDay}");
            }
            else
            {
                var host = result[0];
                result[0] = host with
                {
                    EstimatedTotalMinutes = host.EstimatedTotalMinutes + requestedMinutes,
                    AttachedFinisher = new CardioFinisherPrescriptionV2(
                        cardio, requestedMinutes, CardioIntensityBandV2.Light, 2, 3)
                };
                advisories.Add("CardioAttachedAsPostStrengthFinisher");
                trace.Add($"CardioFinisherAttached:{cardio}:{requestedMinutes}m");
            }
        }

        return result;
    }

    /// <summary>Whether the day's signals are poor enough that a hard session must not be generated.</summary>
    private static bool HasPoorReadiness(DailyReadinessInputV2? readiness)
    {
        if (readiness is null)
            return false;

        // Gate 84: CycleContext phase alone NEVER affects readiness dosing.
        var lowEnergy = readiness.EnergyLevel is <= 1;
        var highFatigue = readiness.FatigueLevel is >= 3;
        var poorSleep = readiness.SleepQuality is <= 1 || readiness.SleepHours is < 6.5m;
        var significantCycleSymptoms = readiness.HasSignificantMenstrualSymptoms;

        return lowEnergy || highFatigue || poorSleep || significantCycleSymptoms;
    }

    /// <summary>Applies today's readiness to the plan, reporting whether it changed anything.</summary>
    private static (List<PlannedSessionV2> Adapted, bool Applied, string? Explanation) ApplyReadinessAdaptation(
        List<PlannedSessionV2> originalSessions,
        WorkoutGenerationInputV2 input,
        List<string> trace)
    {
        if (!HasPoorReadiness(input.DailyReadiness))
            return (originalSessions, false, null);

        // Gate 90: Reduce 1 optional accessory working set on the first strength session; keep main exercises & weights intact
        var adapted = new List<PlannedSessionV2>(originalSessions.Count);
        var reducedAny = false;
        var catalogById = input.Catalog.ToDictionary(item => item.ExerciseId);
        var styleSpec = WorkoutPolicyV2.GetStyleSpec(input.StrengthStyle);
        var experience = ResolveEffectiveExperience(input);

        foreach (var session in originalSessions)
        {
            if (!reducedAny && session.Exercises.Count > 0)
            {
                var exList = session.Exercises.ToList();
                var targetIdx = exList.FindLastIndex(e => !e.IsPriorityOrCompound && e.WorkingSets > 1);
                if (targetIdx >= 0)
                {
                    var target = exList[targetIdx];
                    var reducedSets = target.WorkingSets - 1;
                    var item = catalogById[target.ExerciseId];
                    exList[targetIdx] = target with
                    {
                        WorkingSets = reducedSets,
                        EstimatedMinutes = EstimateExerciseMinutesFor(item, target.WarmUpSets, reducedSets,
                            target.MaxRepetitions, target.RestSeconds, input, styleSpec, experience)
                    };
                    var breakdown = EstimateSessionBreakdown(exList, catalogById, input,
                        styleSpec.Style, experience, session.GeneralWarmupMinutes);
                    reducedAny = true;
                    trace.Add($"ReadinessReducedOptionalSet:{target.ExerciseId}");
                    adapted.Add(session with
                    {
                        Exercises = exList,
                        PhysicalWorkingSets = exList.Sum(e => e.WorkingSets),
                        EstimatedTotalMinutes = breakdown.TotalMinutes + (session.AttachedFinisher?.DurationMinutes ?? 0),
                        DurationBreakdown = breakdown
                    });
                    continue;
                }
            }

            adapted.Add(session);
        }

        return reducedAny
            ? (adapted, true, ReadinessOptionalSetReducedExplanation)
            : (originalSessions, false, null);
    }

    /// <summary>Records the muscles the plan leaves under-covered.</summary>
    private static void CheckCoverageGaps(
        MuscleAccountingSummaryV2 summary,
        WorkoutGenerationInputV2 input,
        IReadOnlyList<PlannedSessionV2> sessions,
        List<string> limitations,
        List<string> advisories)
    {
        if (!summary.CoversKneeDominant) advisories.Add(WeeklyMovementCoverageRule.MissingKneeExtension);
        if (!summary.CoversKneeFlexion) advisories.Add(WeeklyMovementCoverageRule.MissingKneeFlexion);
        if (!summary.CoversHipExtension) advisories.Add(WeeklyMovementCoverageRule.MissingHipExtension);
        if (!sessions.SelectMany(session => session.Exercises).Any(exercise =>
                exercise.Pattern is MovementPattern.HorizontalPull or MovementPattern.VerticalPull))
        {
            var hasBandsWithoutAnchor = input.AvailableEquipment.Contains(ExerciseEquipmentKind.ResistanceBand) &&
                !input.AvailableEquipment.Contains(ExerciseEquipmentKind.BandAnchor);
            advisories.Add(hasBandsWithoutAnchor
                ? "WeeklyCoverageMissing_UpperPull_BandAnchorRequired"
                : "WeeklyCoverageMissing_UpperPull_Equipment");
        }
        if (summary.Muscles.Any(muscle => muscle.Muscle == MuscleGroupV2.GluteusMaximus &&
                muscle.MeaningfulDirectDays < WorkoutPolicyV2.TargetDirectGluteDays))
            advisories.Add("WeeklyCoverageBelowTarget_DirectGluteDays");
        if (!summary.CoversDirectCalves) advisories.Add("WeeklyCoverageMissing_DirectCalves");
        if (!summary.CoversDirectRearDelts) advisories.Add("WeeklyCoverageMissing_DirectRearDelts");
        if (summary.DynamicCoreOccasions < 2) advisories.Add("WeeklyCoverageBelowTarget_DynamicCore");
        if (input.Focus == TrainingFocus.GluteSpecialization && !summary.CoversDirectHipAbduction)
            advisories.Add("WeeklyCoverageMissing_GluteFocusHipAbduction");
    }

    /// <summary>The calendar date of a weekday in the week being planned, so sessions land on real days.</summary>
    private static DateOnly DateForWeekdayInCurrentWeek(DateOnly referenceDate, DayOfWeek targetWeekday)
    {
        var currentOrder = DayOrder(referenceDate.DayOfWeek);
        var targetOrder = DayOrder(targetWeekday);
        var delta = (targetOrder - currentOrder + 7) % 7;
        return referenceDate.AddDays(delta);
    }

    /// <summary>Stable hash of the inputs and the plan, used to detect a changed plan.</summary>
    private static string ComputeHash(
        IReadOnlyList<PlannedSessionV2> sessions,
        IReadOnlyList<string> limitations,
        IReadOnlyList<string> advisories)
    {
        var sb = new StringBuilder();
        foreach (var s in sessions.OrderBy(x => x.SessionIndex))
        {
            sb.Append(CultureInfo.InvariantCulture, $"S:{s.SessionIndex}:{s.Weekday}:{s.Activity}:{s.SplitKind}|");
            foreach (var e in s.Exercises.OrderBy(x => x.OrderIndex))
            {
                sb.Append(CultureInfo.InvariantCulture,
                    $"E:{e.OrderIndex}:{e.ExerciseId}:{e.WarmUpSets}:{e.WorkingSets}:{e.MinRepetitions}-{e.MaxRepetitions}:{e.TargetRir}:{e.RestSeconds}:{e.LoadStatus}:{e.PrescribedLoadKg}:{e.SupersetGroupId}|");
            }
            if (s.AttachedFinisher is { } f)
                sb.Append(CultureInfo.InvariantCulture, $"F:{f.Activity}:{f.DurationMinutes}:{f.IntensityBand}|");
        }
        foreach (var l in limitations) sb.Append("L:").Append(l).Append('|');
        foreach (var a in advisories) sb.Append("A:").Append(a).Append('|');

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(bytes);
    }

    /// <summary>No permitted strength style was selected; no catalog was evaluated.</summary>
    public static WorkoutGenerationResultV2 NoSelectedStrengthFit() =>
        InvalidResult(WorkoutGenerationStatusV2.Limited, [StrengthStyleSelectionRule.NoSafeStrengthStyleFitCode],
            WorkoutPolicyV2.Version, string.Empty);

    /// <summary>A result that reports why the inputs could not produce a plan.</summary>
    private static WorkoutGenerationResultV2 InvalidResult(
        WorkoutGenerationStatusV2 status,
        string[] limitations,
        string policyVersion,
        string catalogVersion) =>
        new(status, [], [], null, limitations, [], limitations, policyVersion, catalogVersion,
            ComputeHash([], limitations, []));
}
