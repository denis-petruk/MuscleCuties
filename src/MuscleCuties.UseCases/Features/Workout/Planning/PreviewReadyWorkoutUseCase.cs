using System.Data.Common;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.UseCases.Features.Workout.Planning;

/// <summary>One tenant-scoped snapshot, one pure decision. No plan or proposal writer is reachable here.</summary>
public sealed class PreviewReadyWorkoutUseCase(IStrengthPlanPreviewSourceV020 source)
{
    private const string CatalogVersion = "MC-CATALOG-V2.0";
    public static ReadyWorkoutPreview Unavailable() => Failure("ServiceUnavailable", "Retry", "PreviewSourceUnavailable");
    public static ReadyWorkoutPreview InvalidRequest() => Failure("InvalidData", "ReviewInvalidData", "RequestInvalid");
    private static ReadyWorkoutPreview Failure(string outcome, string action, string reason) =>
        new(outcome, action, [reason], null, []);

    public async Task<ReadyWorkoutPreview> ExecuteAsync(Guid owner, ReadyWorkoutRequest request, CancellationToken ct, bool supportsTimed = false)
    {
        ct.ThrowIfCancellationRequested();
        if (owner == Guid.Empty || !Choice<UserGoal>(request.Goal, out var goal) ||
            !Choice<Equipment>(request.Equipment, out var gear)) return InvalidRequest();
        StrengthPlanPreviewSourceV020? snapshot;
        try { snapshot = await source.LoadReadyAsync(owner, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ct.ThrowIfCancellationRequested();
            if (IsUnavailable(ex)) return Unavailable();
            if (ex is OperationCanceledException) throw;
            return Failure("SearchFailure", "Retry", "PreviewEvaluationFailed");
        }
        ct.ThrowIfCancellationRequested();
        try
        {
            var preview = Evaluate(snapshot, request, goal, gear, supportsTimed, ct);
            if (snapshot?.RollingPlanInput is { } rollingInput)
                preview = ApplyRollingDecision(WorkoutRollingPlanRule.Evaluate(rollingInput), preview);
            return snapshot is null ? preview : preview with
            {
                SourceActivePlanId = snapshot.ActivePlanId,
                SourceActiveRevisionId = snapshot.ActiveRevisionId
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return Failure("SearchFailure", "Retry", "PreviewEvaluationFailed");
        }
    }

    /// <summary>Shares rolling outcomes with preview without letting a legacy veto hide Rest or Unsolved.</summary>
    public static ReadyWorkoutPreview ApplyRollingDecision(RollingPlanDecision rolling, ReadyWorkoutPreview legacy) =>
        rolling.Outcome switch
        {
            RollingPlanOutcome.Rest => legacy with
            {
                Outcome = RollingPlanResolutionOutcome.Rest,
                NextAction = "Rest",
                Reasons = rolling.ReasonCodes,
                Sessions = []
            },
            RollingPlanOutcome.Unsolved => legacy with
            {
                Outcome = RollingPlanResolutionOutcome.Unsolved,
                NextAction = rolling.RequiresSafetyReview ? "ReviewSafety" : "ReviewConstraints",
                Reasons = rolling.ReasonCodes,
                Sessions = []
            },
            RollingPlanOutcome.Ready or RollingPlanOutcome.Adapted
                when legacy is not { Outcome: "HardStop", NextAction: "SafetyHold" } =>
                legacy with
                {
                    Outcome = rolling.Outcome.ToString(),
                    Reasons = legacy.Reasons.Concat(rolling.ReasonCodes).Distinct().ToArray()
                },
            _ => legacy
        };

    private static ReadyWorkoutPreview Evaluate(StrengthPlanPreviewSourceV020? snapshot, ReadyWorkoutRequest request,
        UserGoal? goal, Equipment? gear, bool supportsTimed, CancellationToken ct)
    {
        if (snapshot?.ReadyEvidence is not { } e)
            return Unavailable();
        var validAnswers = e.Safety.ActivityAnswers == ReadyFieldState.Present ? snapshot.SavedAnswers : null;
        var intent = new ReadyWorkoutIntent(request.LocalDate, request.Weekdays, request.MaximumMinutes, goal, gear,
            request.ActivityIds?.Select(id => (WorkoutActivityType)id).ToHashSet(), request.ExcludedExerciseIds);
        var resolved = ReadyWorkoutInputResolver.Resolve(intent, e, Facts(snapshot, e, validAnswers));
        if (resolved.Inputs is { Schedule: ReadySchedule.Undated, PreferredStrengthDays: 2 } pair &&
            pair.Activities.Value.SequenceEqual([WorkoutActivityType.GeneralStrength]))
        {
            return Weekly(pair,snapshot,e,validAnswers,supportsTimed,ct);
        }

        var decision = OneSetWhenShort(shortTime => ReadyWorkoutMinimumSearch.Decide(resolved, e, snapshot.Catalog,
            resolved.Inputs is { } input ? ReviewedFirst(Templates(input, snapshot, e, validAnswers, shortTime: shortTime)) : [],
            cancellationToken: ct), found => (found.Outcome, found.Reasons));
        var acceptedOccurrenceId = AcceptedOccurrenceId(snapshot, decision.NextPermittedDate);
        // Only a completed negative strength search can become a representation mismatch.
        // Legacy clients retain a feasible strength session, irrespective of the timed candidate's cost.
        if (resolved.Inputs is { } r && (decision.Outcome == ReadyWorkoutOutcome.NoFit ||
            supportsTimed && decision.Prescription is not null) &&
            r.Activities.Value.Contains(WorkoutActivityType.Walking))
        {
            var timed = Walking(r, snapshot, validAnswers, out var unavailable);
            if (timed is not null && (decision.Prescription is null ||
                r.Goal.Value is not (UserGoal.Strength or UserGoal.MuscleTone) && timed.EstimatedMinutes < decision.Prescription.TotalSeconds / 60m))
            {
                if (!supportsTimed) return Failure("TimedRepresentationRequired", "UseSupportedClient", "TimedRepresentationRequired");
                var defaults = r.Goal.Origin == ReadyOrigin.Default || r.Equipment.Origin == ReadyOrigin.Default;
                var action = r.Schedule switch {
                    ReadySchedule.Today => "StartSession", ReadySchedule.Future => "ViewNextDate", _ => "ViewSequence"
                };
                var reasons = new List<string>();
                if (defaults) reasons.Add("DefaultsApplied");
                if (r.Goal.Value is UserGoal.Strength or UserGoal.MuscleTone && r.Activities.Value.Any(StrengthStyleSelectionRule.IsStrengthStyle))
                    reasons.Add("GoalPriorityLimited");
                var outcome = reasons.Count > 0 ? "Adapted" : "Ready";
                if (!reasons.Contains("GoalPriorityLimited")) reasons.Add("SelectedActivityFocus");
                return new(outcome, action, reasons,
                    r.NextPermittedDate, [timed]);
            }
            if (timed is null && decision.Outcome == ReadyWorkoutOutcome.NoFit && r.Activities.Value.Count == 1)
                return Failure("NoFit", "ViewConstraints", unavailable);
        }
        if (resolved.Inputs is { } hurt && decision.Reasons.Contains(ReadyWorkoutMinimumSearch.InjuryLightDay))
            return LightDay(hurt, supportsTimed);
        return new(decision.Outcome.ToString(), decision.NextAction, GoalReasons(decision.Reasons, resolved.Inputs, decision.Prescription?.Activity), decision.NextPermittedDate,
            decision.Prescription is { } p ? [ProjectStrengthSession(p, 1, decision.NextPermittedDate, acceptedOccurrenceId)] : [])
        {
            WeeklyCoverage = decision.Prescription is { } delivered
                ? ProjectWeeklyCoverage([delivered], decision.NextPermittedDate is { } localDate ? [localDate] : [], snapshot)
                : null
        };
    }

    private static ReadyWorkoutFacts Facts(StrengthPlanPreviewSourceV020 snapshot, ReadyWorkoutEvidence e,
        SavedActivityAnswersDto? validAnswers) =>
        new()
        {
            KnownSystemicStop = snapshot.DailyReadiness?.HasSystemicRedFlagSymptoms == true,
            UnavailableDates = snapshot.ReadyRestDates,
            ProhibitedActivities = snapshot.RestrictedActivityTypes?.Select(id => (WorkoutActivityType)id).ToHashSet() ?? [],
            ActiveInjuries = snapshot.ActiveInjuryFlags,
            Pain = snapshot.PainRestrictions,
            BlockedPatterns = snapshot.BlockedMovementPatterns ?? new HashSet<MovementPattern>(),
            // Symptoms with no named site never restrict exercises or stop the day.
            HasUnmappedBodyZoneLimitation = false,
            PriorSets = snapshot.PriorObservedSets,
            PriorCardio = snapshot.PriorCardioActuals,
            // An unreadable/outdated envelope cannot assert access. In particular, passing null
            // here would let the legacy home preset silently restore dumbbells and bands.
            Capabilities = e.Safety.ActivityAnswers is ReadyFieldState.Invalid or ReadyFieldState.Stale
                ? new(HasDumbbells: false, HasBands: false) : validAnswers?.EquipmentCapabilities,
            ActivityAnswers = validAnswers is not null && e.Safety.AccountDate is { } day ?
                WorkoutActivityRequirements.MapAnswers(validAnswers.ActivityEligibilityEvidence, day) : [],
            StrengthExperience = snapshot.ProfileTrainingExperience switch
            {
                TrainingExperienceLevel.Advanced or TrainingExperienceLevel.Intermediate => ActivityExperience.Established,
                TrainingExperienceLevel.Beginner => ActivityExperience.Beginner,
                _ => null
            }
        };

    /// <summary>Evaluates one actual rolling strength date against the same evidence, floor, and dose
    /// generator as preview. It never changes the rolling occurrence's date or authorizes a different activity.</summary>
    public static ReadyWorkoutDecision DecideRollingStrength(StrengthPlanPreviewSourceV020? snapshot, DateOnly date,
        int maximumMinutes, WorkoutActivityType style, CancellationToken ct,
        Func<ReadyTemplate, ReadyTemplate?>? constrain = null, bool chosenDate = false,
        IReadOnlySet<int>? currentExercises = null)
    {
        ct.ThrowIfCancellationRequested();
        if (snapshot?.ReadyEvidence is not { } evidence)
            return new(ReadyWorkoutOutcome.ServiceUnavailable, "Retry", ["PreviewSourceUnavailable"]);
        var preference = SessionPreference(snapshot, evidence.Profile.Weekdays.Value, date);
        if (currentExercises is not null) preference = preference with { Current = currentExercises };
        // A date the owner chose for this one session, or one the rule just validated, needs no usual weekday.
        // Every other restriction still applies.
        if (chosenDate)
            evidence = evidence with { Profile = evidence.Profile with
            { Weekdays = new(ReadyFieldState.Present, new HashSet<DayOfWeek> { date.DayOfWeek }) } };
        var answers = evidence.Safety.ActivityAnswers == ReadyFieldState.Present ? snapshot.SavedAnswers : null;
        // Activity is chosen by the rolling rule, not an override of the owner's saved permissions.
        var resolved = ReadyWorkoutInputResolver.Resolve(new(date, new HashSet<DayOfWeek> { date.DayOfWeek },
            maximumMinutes), evidence, Facts(snapshot, evidence, answers));
        if (resolved.Inputs is { } input && (input.NextPermittedDate != date ||
            !StrengthStyleSelectionRule.IsStrengthStyle(style) || !input.Activities.Value.Contains(style)))
            return new(ReadyWorkoutOutcome.NoFit, "ViewConstraints", [RollingPlanReason.NoEligibleContent]);
        return OneSetWhenShort(shortTime =>
        {
            var templates = resolved.Inputs is { } r ? Templates(r, snapshot, evidence, answers, shortTime: shortTime)
                .Where(t => t.Activity == style) : [];
            if (constrain is not null) templates = templates.Select(constrain).OfType<ReadyTemplate>();
            return ReadyWorkoutMinimumSearch.Decide(resolved, evidence, snapshot.Catalog, templates, cancellationToken: ct,
                preference: preference);
        }, found => (found.Outcome, found.Reasons));
    }

    /// <summary>Owner decision 2026-12-22: a required movement may drop to one set only when
    /// two do not fit the time she has. Any other refusal stands.</summary>
    private static T OneSetWhenShort<T>(Func<bool, T> decide,
        Func<T, (ReadyWorkoutOutcome Outcome, IReadOnlyList<string> Reasons)> read)
    {
        var usual = decide(false);
        var (outcome, reasons) = read(usual);
        if (outcome != ReadyWorkoutOutcome.NoFit || !reasons.Contains("TimeCapExceeded")) return usual;
        var brief = decide(true);
        return read(brief).Outcome is ReadyWorkoutOutcome.Ready or ReadyWorkoutOutcome.Adapted ? brief : usual;
    }

    /// <summary>The full-body day this date is in her week: A, B, C, then A again for a longer week.</summary>
    private static ReadySessionPreference SessionPreference(StrengthPlanPreviewSourceV020 snapshot,
        IReadOnlySet<DayOfWeek>? weekdays, DateOnly date)
    {
        static int FromMonday(DayOfWeek day) => ((int)day + 6) % 7;
        var before = weekdays?.Count(day => FromMonday(day) < FromMonday(date.DayOfWeek)) ?? 0;
        var week = StrengthTemplateCatalog.ForSchedule(Math.Clamp(weekdays?.Count ?? 1, 1, 3)).Select(t => t.TemplateId).ToArray();
        return new(week, before % week.Length, snapshot.IsReturningAfterDetraining ||
            snapshot.ProfileTrainingExperience is not (TrainingExperienceLevel.Intermediate or TrainingExperienceLevel.Advanced));
    }

    private static ReadyWorkoutPreview Weekly(ReadyResolvedInputs pair, StrengthPlanPreviewSourceV020 snapshot,
        ReadyWorkoutEvidence e, SavedActivityAnswersDto? validAnswers, bool supportsTimed, CancellationToken ct)
    {
        // Project only members of reviewed template slots, including duplicates and rejected
        // rows. Each membership costs at least one raw option, even before dose expansion.
        // The catalog itself is an already-loaded account snapshot, not an option producer.
        var floors = StrengthPlanPreviewMapperV020.ToData(snapshot).TemplateVolumeFloors;
        var members = StrengthTemplateCatalog.Templates
            .SelectMany(t=>t.Slots.Select(s=>snapshot.ReviewedAllowedExerciseIdsByTemplateSlot.GetValueOrDefault(t.TemplateId+"|"+s.SlotId)))
            .OfType<IReadOnlySet<int>>().ToArray();
        var projected = new List<StrengthExerciseCatalogEntry>();
        int rows = 0;
        foreach (var row in snapshot.Catalog)
        {
            ct.ThrowIfCancellationRequested();
            int edges = members.Count(set=>set.Contains(row.Candidate.ExerciseId));
            if (edges==0) continue;
            if (edges > ReadyWorkoutWeeklySearch.MaxRawOptionRows - rows)
                return Failure("SearchFailure","Retry","WeeklyFeasibilityWorkBoundExceeded");
            rows += edges; projected.Add(row);
        }
        var scoped = snapshot with { Catalog=projected };
        var weekly = OneSetWhenShort(shortTime => ReadyWorkoutWeeklySearch.Decide(pair, e, scoped.Catalog,
            ReviewedFirst(Templates(pair,scoped,e,validAnswers,floors,shortTime)), snapshot.PrimaryMuscleByExerciseId, ct),
            found => (found.Outcome, found.Reasons));
        if (weekly.Reasons.Contains(ReadyWorkoutMinimumSearch.InjuryLightDay)) return LightDay(pair, supportsTimed);
        return new(weekly.Outcome.ToString(), weekly.NextAction, GoalReasons(weekly.Reasons, pair, weekly.Sessions.FirstOrDefault()?.Activity), null,
            weekly.Sessions.Select((p, i) => ProjectStrengthSession(p, i + 1, null)).ToArray())
        {
            WeeklyCoverage = ProjectWeeklyCoverage(weekly.Sessions,
                weekly.Sessions.Select(_ => (DateOnly?)null).ToArray(), snapshot)
        };
    }

    /// <summary>Every exercise loads an injured area: the day is still offered, as light activity.</summary>
    private static ReadyWorkoutPreview LightDay(ReadyResolvedInputs input, bool supportsTimed)
    {
        if (!supportsTimed) return Failure("TimedRepresentationRequired", "UseSupportedClient", "TimedRepresentationRequired");
        var light = InjuryLightDayRule.Choose(input.Eligibility.ActiveInjuryFlags, input.Eligibility.BlockedMovementPatterns.Count > 0);
        var timed = new ReadyTimedActivity((int)light.Activity, (light.WarmupMinutes ?? 0) * 60m,
            (light.MainMinutes ?? 0) * 60m, (light.CooldownMinutes ?? 0) * 60m);
        return new("Adapted", input.Schedule switch {
                ReadySchedule.Today => "StartSession", ReadySchedule.Future => "ViewNextDate", _ => "ViewSequence"
            }, [ReadyWorkoutMinimumSearch.InjuryLightDay], input.NextPermittedDate,
            [new(1, input.NextPermittedDate, (timed.WarmupSeconds + timed.MainSeconds + timed.CooldownSeconds) / 60m, [],
                TimedActivity: timed)]);
    }

    private static IReadOnlyList<string> GoalReasons(IReadOnlyList<string> reasons, ReadyResolvedInputs? inputs, WorkoutActivityType? activity) =>
        activity.HasValue && inputs is not null && !reasons.Contains("GoalPriorityLimited")
            ? reasons.Append(activity == WorkoutActivityType.GeneralStrength ? $"Goal{inputs.Goal.Value}" : "GoalPriorityLimited")
                .Order(StringComparer.Ordinal).ToArray() : reasons;

    private static ReadyWorkoutSession? Walking(ReadyResolvedInputs input, StrengthPlanPreviewSourceV020 snapshot,
        SavedActivityAnswersDto? answers, out string unavailable)
    {
        const WorkoutActivityType activity = WorkoutActivityType.Walking;
        var day = snapshot.ReadyEvidence!.Safety.AccountDate!.Value;
        var history = History(answers, activity);
        var experience = StrengthPlanPreviewRule.EligibilityExperience(activity, history, day, snapshot.ProfileTrainingExperience);
        // An observed past workout does not grant current opt-in. Symptoms never pause a workout; only a
        // named injury or an explicit activity restriction does.
        var restricted = (snapshot.RestrictedActivityTypes?.Contains((int)activity) ?? false) ||
            input.Eligibility.HasBodyZoneLimitation || snapshot.PainRestrictions.Any(p => !p.IsResolved && InjuryLightDayRule.LoadsWalking(p.SiteFlag)) ||
            (snapshot.RestrictedActivityTypes is null && (input.Eligibility.ActiveInjuryFlags != InjuryFlag.None ||
                input.Eligibility.BlockedMovementPatterns.Count != 0));
        var result = ActivityPrescriptionRule.Evaluate(new(activity, experience, null, restricted,
            input.Activities.Origin is ReadyOrigin.Explicit or ReadyOrigin.Saved, false, 0, false, false));
        unavailable = result.Reasons.FirstOrDefault() ?? "NoReviewedActivityDose";
        if (result is not { Status: ActivityPrescriptionStatus.Eligible, Sessions: [
            { Activity: activity, Modality: ActivityModality.Walking, TrainingStyle: SessionTrainingStyle.Continuous,
              RequiresUserConfirmation: false, WarmupMinutes: { } warmup, MainMinutes: { } main, CooldownMinutes: { } cooldown }] } ||
            warmup <= 0 || main <= 0 || cooldown <= 0) return null;
        var total = warmup + main + cooldown;
        if (input.MaximumMinutes[activity] is { } cap && total > cap)
        { unavailable = "TimeCapExceeded"; return null; }
        return new(1, input.NextPermittedDate, total, [],
            TimedActivity: new((int)activity, warmup * 60m, main * 60m, cooldown * 60m),
            AcceptedOccurrenceId: AcceptedOccurrenceId(snapshot, input.NextPermittedDate, (int)activity));
    }

    private static ActivityTrainingHistory? History(SavedActivityAnswersDto? answers, WorkoutActivityType activity)
    {
        var h = answers?.ActivityEligibilityEvidence.FirstOrDefault(x => (int)x.Activity == (int)activity)?.ActivityHistory;
        return h is null ? null : new(h.ActivityId, h.ConsistentParticipationWeeks, h.AverageSessionsPerWeekInRecentFourWeeks,
            h.LastCompletedSessionDate, h.IsSelfReported);
    }

    public static ReadyWorkoutSession ProjectStrengthSession(ReadyPrescription p, int position, DateOnly? date,
        Guid? acceptedOccurrenceId = null)
    {
        return new(position, date, p.TotalSeconds / 60m,
            p.Movements.Select(m => new ReadyWorkoutMovement(m.Dose.ExerciseId, Sets(m.Dose),
                m.SetupMinutes, m.Sides, m.Dose.SecondsPerRep)).ToArray(), p.PreparationSeconds, p.CooldownSeconds,
            p.FinisherSeconds, AcceptedOccurrenceId: acceptedOccurrenceId);
    }

    private static Guid? AcceptedOccurrenceId(StrengthPlanPreviewSourceV020 snapshot, DateOnly? date,
        int? activityTypeId = null)
    {
        if (date is not { } day ||
            !snapshot.AcceptedOccurrencesByDate.TryGetValue(day, out var occurrences)) return null;
        var matches = activityTypeId is { } activity
            ? occurrences.Where(item => item.ActivityTypeId == activity).ToArray()
            : occurrences.Where(item => string.Equals(item.WorkoutType, nameof(WorkoutType.Strength),
                StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length == 1 ? matches[0].Id : null;
    }

    /// <summary>Counts the returned Ready prescriptions once with the shared ledger. Undated
    /// sessions use their sequence position, never a manufactured date.</summary>
    private static WeeklyCoverageV020? ProjectWeeklyCoverage(IReadOnlyList<ReadyPrescription> prescriptions,
        IReadOnlyList<DateOnly?> dates, StrengthPlanPreviewSourceV020 snapshot)
    {
        if (!prescriptions.Any(prescription => prescription.Movements.Count > 0)) return null;
        var catalogById = WeeklyCoverageProjection.CatalogById(snapshot);
        var (experience, focus) = WeeklyCoverageProjection.Context(snapshot);
        var occurrences = new List<DeliveredStrengthOccurrenceV2>(prescriptions.Count);
        for (var index = 0; index < prescriptions.Count; index++)
        {
            var prescription = prescriptions[index];
            var date = index < dates.Count ? dates[index] : null;
            var slot = date is { } localDate
                ? new WeeklyCalendarSlotV2(localDate, 0)
                : new WeeklyCalendarSlotV2(null, index);
            var exercises = prescription.Movements.Select((movement, order) => new PlannedExercisePrescriptionV2(
                order, movement.Dose.ExerciseId, string.Empty,
                catalogById.TryGetValue(movement.Dose.ExerciseId, out var item) ? item.Pattern : MovementPattern.AntiExtension,
                true, movement.Dose.WarmupSets, movement.Dose.WorkingSets, movement.Dose.RepsMin ?? 0,
                movement.Dose.RepsMax ?? 0, movement.Dose.TargetRir ?? 0, movement.Dose.RestSeconds,
                movement.Dose.LoadMode, movement.Dose.LoadKg, 0m, null, string.Empty)).ToArray();
            occurrences.Add(new DeliveredStrengthOccurrenceV2(slot, exercises));
        }
        var summary = MuscleAccountingRuleV2.EvaluateDelivered(occurrences, catalogById, experience, focus);
        return WeeklyCoverageProjection.Project(summary, WorkoutPolicyV2.Version, CatalogVersion);
    }

    private static bool IsUnavailable(Exception ex) => ex is DbException or TimeoutException ||
        (ex.InnerException is { } cause && IsUnavailable(cause));

    private static bool Choice<T>(string? value, out T? selected) where T : struct, Enum
    {
        selected = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!Enum.TryParse<T>(value.Trim(), true, out var parsed) || !Enum.IsDefined(parsed) ||
            !string.Equals(parsed.ToString(), value.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        selected = parsed;
        return true;
    }

    private static ReadySet[] Sets(ReadyDose d) => Enumerable.Range(0, d.WarmupSets)
        .Select(_ => new ReadySet("WarmUp", nameof(ExerciseTimingMethod.Timed), null, null, d.WarmupSetSeconds,
            0, null, "Unspecified", null))
        .Concat(Enumerable.Range(0, d.WorkingSets).Select(i => new ReadySet("Working", d.TimingMethod.ToString(),
            d.RepsMin, d.RepsMax, d.WorkSeconds, i + 1 < d.WorkingSets ? d.RestSeconds : 0, d.TargetRir,
            d.LoadMode.ToString(), d.LoadKg))).ToArray();

    /// <summary>Where a style has a reviewed floor, that floor is what the preview offers. Templates that claim none stand in
    /// only for a style with no reviewed floor at all, which is every style in the stock catalog.</summary>
    private static ReadyTemplate[] ReviewedFirst(IEnumerable<ReadyTemplate> templates) => templates.GroupBy(t => t.Activity)
        .SelectMany(style => style.Any(t => !TemplateVolumeFloorRule.IsNoClaim(t.Floor))
            ? style.Where(t => !TemplateVolumeFloorRule.IsNoClaim(t.Floor)) : style).ToArray();

    private static IEnumerable<ReadyTemplate> Templates(ReadyResolvedInputs r, StrengthPlanPreviewSourceV020 s,
        ReadyWorkoutEvidence e, SavedActivityAnswersDto? answers, IReadOnlyDictionary<string,TemplateVolumeFloor>? reviewedFloors = null,
        bool shortTime = false)
    {
        var day = e.Safety.AccountDate!.Value;
        var selected = r.Activities.Value.ToHashSet();
        var durations = r.MaximumMinutes.Where(p => p.Value.HasValue).ToDictionary(p => p.Key, p => p.Value!.Value);
        var floors = reviewedFloors ?? StrengthPlanPreviewMapperV020.ToData(s).TemplateVolumeFloors ?? new Dictionary<string, TemplateVolumeFloor>();
        var catalog = WorkoutGenerationV2Service.MapCatalog(s);
        var days = r.Weekdays ?? new HashSet<DayOfWeek>();
        foreach (var activity in selected.Where(StrengthStyleSelectionRule.IsStrengthStyle))
        {
            var style = activity switch
            {
                WorkoutActivityType.StrengthHighIntensity => StrengthStyleV2.StrengthHighIntensity,
                WorkoutActivityType.HighVolumeStrength => StrengthStyleV2.HighVolumeStrength,
                _ => StrengthStyleV2.GeneralStrength
            };
            ActivitySessionPrescription? styleDose = null;
            int? muscleCeiling = null;
            if (style != StrengthStyleV2.GeneralStrength)
            {
                var training = History(answers, activity);
                var experience = StrengthPlanPreviewRule.EligibilityExperience(activity,training,day,s.ProfileTrainingExperience);
                var prescription = ActivityPrescriptionRule.Evaluate(new(activity,experience,null,
                    s.RestrictedActivityTypes?.Contains((int)activity) ?? false, true,
                    GeneralStrengthFrequencyResolver.IsEstablishedResistanceHistory(training,day),0,false,false));
                if (prescription.Status != ActivityPrescriptionStatus.Eligible || prescription.Sessions.Count != 1) continue;
                styleDose = prescription.Sessions[0];
                var tier = ProfileTrainingExperiencePlanningRule.Resolve(
                    ActivityExperienceRule.Classify(activity.ToString(), training, day).Experience,
                    s.ProfileTrainingExperience, training, allowProfileFallbackWhenHistoryMissing:true);
                muscleCeiling = s.ProfileTrainingExperience is null or TrainingExperienceLevel.Unknown
                    ? ActivityPrescriptionRule.HighVolumeInitialDirectSetsPerPrimaryMusclePerWeek : tier.MaximumWeeklySetsPerMuscle;
            }
            var v2 = new WorkoutGenerationInputV2(day, s.AccountTimeZoneId, s.BirthDate, s.PregnancyStatus,
                s.ProfileTrainingExperience ?? TrainingExperienceLevel.Beginner, s.DistinctCompletedWorkoutDays,
                s.IsReturningAfterDetraining, r.Goal.Value, s.GluteFocus ? TrainingFocus.GluteSpecialization : TrainingFocus.Balanced,
                style, selected, days, durations, r.Equipment.Value, r.Eligibility.AvailableEquipment, catalog,
                r.Eligibility.ExcludedExerciseIds, s.PainRestrictions, s.PriorObservedSets, s.PriorCardioActuals,
                DailyReadiness: s.DailyReadiness)
            {
                PriorExerciseTimings = s.PriorExerciseTimings
            };
            // Standalone V2 straight-set strength prescription: no cardio finisher or cooldown component attached.
            foreach (var t in WorkoutGenerationEngineV2.ReadyStrengthTemplates(v2, floors,
                s.ReviewedAllowedExerciseIdsByTemplateSlot, 0, 0, styleDose, muscleCeiling, s.PrimaryMuscleByExerciseId, shortTime)) yield return t;
        }
    }
}
