using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UseCases.Features.Workout.Contracts;

namespace MuscleCuties.UseCases.Features.Workout.Planning;

/// <summary>Loads trusted planning inputs and delegates all proposal decisions to Core.</summary>
public sealed class PreviewStrengthPlanV020UseCase(IStrengthPlanPreviewSourceV020 source)
{
    /// <summary>Previews a strength plan from the user's inputs.</summary>
    public async Task<StrengthPlanPreviewResponseV020> ExecuteAsync(Guid userId,
        StrengthPlanPreviewRequestV020 request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (userId == Guid.Empty || (request.DraftPreferences is { } draft &&
            (!WorkoutPreferencesRule.IsValid(draft.ActivityTypes, draft.AvailableWeekdays,
                draft.ActivitySessionDurationsMinutes, draft.RequestedSessionsPerWeek) ||
             !WorkoutPreferencesRule.IsValidEquipmentLevel(draft.EquipmentLevel))))
            return StrengthPlanPreviewMapperV020.ToResponse(StrengthPlanPreviewRule.Evaluate(null, null));

        var sourceData = await source.LoadAsync(userId, cancellationToken).ConfigureAwait(false);
        return EvaluateLoadedSource(userId, request, sourceData);
    }

    public const string EquipmentAnswerMissingCode = "EquipmentProfileAnswerMissing";
    public const string GoalAnswerMissingCode = "GoalProfileAnswerMissing";
    public const string SingleStrengthSessionForRecoverySpacing = "SingleStrengthSessionForRecoverySpacing";
    public const string SingleStrengthSessionCouldNotFitSessionDuration = "SingleStrengthSessionCouldNotFitSessionDuration";

    /// <summary>
    /// Saved answers the planner needs and must never invent: equipment (unless the draft supplies it)
    /// and goal.
    /// </summary>
    private static IEnumerable<string> MissingProfileAnswers(StrengthPlanPreviewSourceV020 source,
        StrengthPlanPreviewRequestV020 request)
    {
        if (source.EquipmentAnswerMissing && request.DraftPreferences?.EquipmentLevel is null)
            yield return EquipmentAnswerMissingCode;
        if (source.GoalAnswerMissing)
            yield return GoalAnswerMissingCode;
    }

    /// <summary>Evaluates the canonical preview using source data loaded by the caller.</summary>
    public static StrengthPlanPreviewResponseV020 EvaluateLoadedSource(Guid userId,
        StrengthPlanPreviewRequestV020 request, StrengthPlanPreviewSourceV020? sourceData) =>
        EvaluateLoadedSourceCore(userId, request, sourceData, null);

    /// <summary>Evaluates an automatic revision while retaining its verified applied strength style.</summary>
    public static StrengthPlanPreviewResponseV020 EvaluateAutomaticLoadedSource(Guid userId,
        StrengthPlanPreviewRequestV020 request, StrengthPlanPreviewSourceV020? sourceData,
        WorkoutActivityDto currentStyle) => EvaluateLoadedSourceCore(userId, request, sourceData, currentStyle);

    /// <summary>Builds the preview from an already loaded source.</summary>
    private static StrengthPlanPreviewResponseV020 EvaluateLoadedSourceCore(Guid userId,
        StrengthPlanPreviewRequestV020 request, StrengthPlanPreviewSourceV020? sourceData,
        WorkoutActivityDto? automaticStyle)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (userId == Guid.Empty || !Enum.IsDefined(request.Activity))
            return StrengthPlanPreviewMapperV020.ToResponse(StrengthPlanPreviewRule.Evaluate(null, null));
        if (request.InputContractVersion is { } inputVersion &&
            !string.Equals(inputVersion, StrengthPlanPreviewRule.InputContractVersion, StringComparison.Ordinal))
            return StrengthPlanPreviewMapperV020.ToResponse(StrengthPlanPreviewRule.Evaluate(null, null)) with
            {
                Status = nameof(StrengthPlanPreviewStatus.InvalidInput),
                LimitationCodes = [StrengthPlanPreviewRule.UnsupportedInputVersionCode]
            };
        if (sourceData?.PopulationLimitationCode is { } populationLimitation)
            return StrengthPlanPreviewMapperV020.ToResponse(StrengthPlanPreviewRule.Evaluate(null, null)) with
            {
                Status = "Limited",
                LimitationCodes = [populationLimitation],
                SourceProfileVersion = sourceData.ProfileVersion
            };
        if (request.DraftPreferences is { } draft)
        {
            if (!WorkoutPreferencesRule.IsValid(draft.ActivityTypes, draft.AvailableWeekdays,
                    draft.ActivitySessionDurationsMinutes, draft.RequestedSessionsPerWeek) ||
                !WorkoutPreferencesRule.IsValidEquipmentLevel(draft.EquipmentLevel))
                return StrengthPlanPreviewMapperV020.ToResponse(StrengthPlanPreviewRule.Evaluate(null, null));
            request = request with
            {
                SelectedActivityTypes = draft.ActivityTypes.ToHashSet(),
                AvailableWeekdays = draft.AvailableWeekdays.Select(value => (DayOfWeek)value).ToHashSet(),
                ActivitySessionDurationsMinutes = draft.ActivitySessionDurationsMinutes,
                RequestedSessionsPerWeek = draft.RequestedSessionsPerWeek,
                ExcludedExerciseIds = draft.ExcludedExerciseIds?.ToHashSet()
            };
        }
        if (sourceData is not null)
        {
            if (sourceData.SavedAnswers is { } savedAnswers)
                request = request with
                {
                    ActivityEligibilityEvidence = savedAnswers.ActivityEligibilityEvidence,
                    HiitEligibilityEvidence = savedAnswers.HiitEligibilityEvidence,
                    HiitUnderlyingCardioActivity = savedAnswers.HiitUnderlyingCardioActivity
                };
            var selectedActivities = request.SelectedActivityTypes?.ToHashSet() ??
                                     sourceData.SelectedActivityTypes?.ToHashSet() ?? new HashSet<int>();

            sourceData = sourceData with
            {
                SelectedActivityTypes = selectedActivities,
                AvailableWeekdays = request.AvailableWeekdays ?? sourceData.AvailableWeekdays,
                ActivitySessionDurationsMinutes = request.ActivitySessionDurationsMinutes ??
                                                  sourceData.ActivitySessionDurationsMinutes,
                RequestedSessionsPerWeek = request.RequestedSessionsPerWeek ??
                                           sourceData.RequestedSessionsPerWeek,
                Equipment = request.DraftPreferences?.EquipmentLevel is { } equipment &&
                            Enum.TryParse<Equipment>(equipment, true, out var parsedEquipment)
                    ? parsedEquipment : sourceData.Equipment,
                ExcludedExerciseIds = request.DraftPreferences?.ExcludedExerciseIds ?? sourceData.ExcludedExerciseIds,
                GluteFocus = request.DraftPreferences?.GluteFocus ?? sourceData.GluteFocus,
                DraftEquipmentCapabilities = request.DraftPreferences is { } prefs &&
                    (prefs.HasSliders is not null || prefs.HasConfirmedBandAnchor is not null ||
                     prefs.HasDumbbells is not null || prefs.HasBands is not null)
                    ? new EquipmentCapabilities(prefs.HasSliders, prefs.HasConfirmedBandAnchor, prefs.HasDumbbells, prefs.HasBands)
                    : sourceData.DraftEquipmentCapabilities
            };
        }

        if (sourceData is not null)
        {
            var selected = sourceData.SelectedActivityTypes?.Select(value => (WorkoutActivityDto)value).ToArray() ?? [];
            var missing = WorkoutActivityRequirements.Missing(selected, request.ActivityEligibilityEvidence ?? [], request.LocalDate)
                .Concat(MissingProfileAnswers(sourceData, request))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (missing.Length > 0)
                return StrengthPlanPreviewMapperV020.ToResponse(StrengthPlanPreviewRule.Evaluate(null, null)) with
                {
                    Status = "RequiredAnswersMissing",
                    LimitationCodes = missing,
                    SourceAnswerVersion = sourceData.AnswerVersion
                };
        }

        var excludedExerciseIds = new HashSet<int>(request.ExcludedExerciseIds ?? new HashSet<int>());
        if (sourceData?.ExcludedExerciseIds is { } savedExclusions)
            excludedExerciseIds.UnionWith(savedExclusions);
        var choices = StrengthPlanPreviewMapperV020.ToChoices(request with
        {
            ExcludedExerciseIds = excludedExerciseIds,
            AvailableWeekdays = (sourceData?.AvailableWeekdays ?? request.AvailableWeekdays)?.ToHashSet()
        });
        var planningData = sourceData is null
            ? null
            : StrengthPlanPreviewMapperV020.ToData(sourceData);

        var selectedStrengthStyles = planningData?.SelectedActivities?
            .Where(style => StrengthStyleSelectionRule.IsStrengthStyle(style) &&
                planningData.RestrictedActivities?.Contains(style) != true)
            .Distinct()
            .ToArray() ?? [];

        StrengthPlanPreviewResult result;
        var chosenStrengthActivity = request.Activity;
        bool requiresReducedVolume;
        var multipleStylesIdentified = false;

        if ((automaticStyle ?? request.ExplicitStrengthStyleChoice) is { } retainedStyle)
        {
            if (!Enum.IsDefined(retainedStyle))
                return StrengthPlanPreviewMapperV020.ToResponse(StrengthPlanPreviewRule.Evaluate(null, null));
            var coreStyle = WorkoutActivityContractMapper.ToCore(retainedStyle);
            if (!selectedStrengthStyles.Contains(coreStyle))
                return NoSelectedStrengthFit();
            chosenStrengthActivity = retainedStyle;
            choices = choices with { Activity = coreStyle };
            request = request with { Activity = retainedStyle };
            result = StrengthPlanPreviewRule.EvaluateDirect(choices, planningData);
            requiresReducedVolume = result.RequiresReducedVolumeAcknowledgment;
        }
        else if (selectedStrengthStyles.Length > 1)
        {
            var selectionResult = StrengthStyleSelectionRule.Select(choices, planningData,
                sourceData!.IsReturningAfterDetraining);
            if (selectionResult.ChosenStyle is { } chosenStyle)
            {
                chosenStrengthActivity = WorkoutActivityContractMapper.ToDto(chosenStyle);
                choices = choices with { Activity = chosenStyle };
                request = request with { Activity = chosenStrengthActivity };

                var eval = selectionResult.Evaluations.FirstOrDefault(e => e.Activity == chosenStyle);
                result = eval?.PreviewResult ?? StrengthPlanPreviewRule.EvaluateDirect(choices, planningData);
            }
            else
            {
                result = StrengthPlanPreviewRule.EvaluateDirect(choices, planningData);
                if (selectionResult.LimitationCode is not null)
                {
                    result = result with
                    {
                        Status = StrengthPlanPreviewStatus.Limited,
                        LimitationCodes = result.LimitationCodes
                            .Append(selectionResult.LimitationCode)
                            .Distinct(StringComparer.Ordinal)
                            .ToArray()
                    };
                }
            }

            requiresReducedVolume = selectionResult.RequiresReducedVolumeAcknowledgment;
            multipleStylesIdentified = selectionResult.FittingUnreducedStyles.Count > 1;
        }
        else if (planningData is not null && selectedStrengthStyles.Length == 0)
        {
            return NoSelectedStrengthFit();
        }
        else
        {
            if (selectedStrengthStyles.Length == 1 &&
                choices.Activity != selectedStrengthStyles[0])
            {
                chosenStrengthActivity = WorkoutActivityContractMapper.ToDto(selectedStrengthStyles[0]);
                choices = choices with { Activity = selectedStrengthStyles[0] };
                request = request with { Activity = chosenStrengthActivity };
            }

            result = StrengthPlanPreviewRule.EvaluateWithFallback(choices, planningData);
            requiresReducedVolume = result.RequiresReducedVolumeAcknowledgment;
        }

        // A plan must contain at least one safe strength exercise. A non-strength remainder
        // remains a limited preview and can never be saved or accepted as a plan.
        if (sourceData is not null && result.Status != StrengthPlanPreviewStatus.InvalidInput &&
            !result.Sessions.Any(session => session.Slots.Any(slot => slot.ExerciseId.HasValue)))
        {
            result = result with
            {
                Status = StrengthPlanPreviewStatus.Limited,
                LimitationCodes = result.LimitationCodes
                    .Append(StrengthStyleSelectionRule.NoSafeStrengthStyleFitCode)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray()
            };
        }

        var response = StrengthPlanPreviewMapperV020.ToResponse(result, sourceData?.ExerciseIdentity);
        if (requiresReducedVolume)
        {
            response = response with { RequiresReducedVolumeAcknowledgment = true };
        }

        if (multipleStylesIdentified)
        {
            var advisoryCodes = response.AdvisoryCodes
                .Append(StrengthStyleSelectionRule.MultipleFittingStylesIdentifiedCode)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            response = response with { AdvisoryCodes = advisoryCodes };
        }

        if (sourceData is null)
            return response;

        var mixedContext = MixedActivityScheduleMapperV020.ToContext(request, sourceData, result);
        var mixedSchedule = MixedActivityWeekScheduleRule.Evaluate(mixedContext);
        var muscles = result.Sessions.Select(session =>
        {
            var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var exercises = session.Slots.Where(slot => slot.ExerciseId.HasValue).ToArray();
            if (exercises.Length == 0) return (IReadOnlySet<string>?)null;
            foreach (var slot in exercises)
            {
                if (sourceData.MuscleGroupsByExerciseId is null ||
                    !sourceData.MuscleGroupsByExerciseId.TryGetValue(slot.ExerciseId!.Value, out var values) ||
                    values.Count == 0 || values.Any(string.IsNullOrWhiteSpace))
                    return null;
                groups.UnionWith(values);
            }
            return groups;
        }).ToArray();
        mixedSchedule = StrengthScheduleAssignmentRule.Reconcile(mixedSchedule, muscles,
            mixedContext.AvailableWeekdays ?? [], result.EffectiveActivity ?? WorkoutActivityContractMapper.ToCore(chosenStrengthActivity));
        var scheduled = StrengthPlanPreviewMapperV020.AttachMixedSchedule(response, mixedSchedule, chosenStrengthActivity);
        // Non-strength sessions the saved mixed schedule already fixed are real occupancy for the
        // canonical week. Cardio that V2 owns itself is not passed, so it is never doubled.
        var companionSessions = mixedSchedule.Sessions
            .Where(session => !StrengthStyleSelectionRule.IsStrengthStyle(session.Activity) &&
                !WorkoutPolicyV2.IsCardioActivitySupportedInV2(session.Activity))
            .Select(session => new WeeklyCompanionSlotV2(session.Activity, session.Day, session.IsHardSession, session.DurationMinutes))
            .ToArray();
        // The V2 engine runs on the same normalized request the V0.2 preview approved, so one
        // decision describes the delivered week. Legacy coverage or count limitations no longer
        // veto a lawful week as long as real strength content exists to decide on.
        var hasStrengthContent = scheduled.Sessions.Any(session =>
            session.Slots.Any(slot => slot.ExerciseId.HasValue));
        var generation = scheduled.Status != nameof(StrengthPlanPreviewStatus.InvalidInput) && hasStrengthContent
            ? WorkoutGenerationV2Service.GenerateFromPreviewSource(
                request with { ExplicitStrengthStyleChoice = null }, sourceData, companionSessions: companionSessions)
            : null;
        // A cut two-day template is not a one-day program. Retry only a pure general-strength
        // preview whose sole placement blocker is the loss of an adjacent session to recovery spacing.
        if (automaticStyle is null && request.DraftPreferences is not null && planningData is not null &&
            chosenStrengthActivity == WorkoutActivityDto.GeneralStrength &&
            sourceData.SelectedActivityTypes?.SetEquals([(int)WorkoutActivityDto.GeneralStrength]) == true &&
            sourceData.AvailableWeekdays is { Count: 2 } available &&
            result is { Status: StrengthPlanPreviewStatus.Feasible, Sessions.Count: 2, StrengthSessionLimitMinutes: { } minutes } &&
            scheduled.LimitationCodes.SequenceEqual([TenRegionMuscleCoverageRule.DaysInsufficientForCoverageCode]) &&
            scheduled.AdvisoryCodes.Contains(StrengthScheduleAssignmentRule.SessionsReducedForMuscleRecovery) &&
            mixedSchedule is { InputReasons.Count: 0, Sessions.Count: 1, StrengthAssignments.Count: 1 } &&
            generation is { Status: WorkoutGenerationStatusV2.Feasible or WorkoutGenerationStatusV2.Limited } &&
            generation.LimitationCodes.All(code => code == WorkoutGenerationEngineV2.PartialCoverageTimeLimitedCode))
        {
            var oneSession = WorkoutGenerationV2Service.GenerateFromPreviewSource(request with
            {
                ExplicitStrengthStyleChoice = null,
                RequestedSessionsPerWeek = new Dictionary<int, int> { [(int)WorkoutActivityDto.GeneralStrength] = 1 }
            }, sourceData, companionSessions: companionSessions);
            if (oneSession is { Status: WorkoutGenerationStatusV2.Feasible, AdaptedSessions: [var session] } &&
                available.Contains(session.Weekday) &&
                IsSafeSingleStrengthSession(session, sourceData, minutes))
            {
                // Separately run the reviewed legacy one-day template against the exact same
                // trusted criteria on the chosen day; this is not a saved change to availability.
                var day = new HashSet<DayOfWeek> { session.Weekday };
                var reviewedDay = StrengthPlanPreviewRule.EvaluateDirect(
                    choices with { RequestedAvailableWeekdays = day }, planningData with { AvailableWeekdays = day });
                if (reviewedDay is { Status: StrengthPlanPreviewStatus.Feasible, Sessions.Count: 1 })
                {
                    generation = oneSession;
                    scheduled = scheduled with
                    {
                        Status = nameof(StrengthPlanPreviewStatus.Feasible),
                        LimitationCodes = [],
                        AdvisoryCodes = reviewedDay.AdvisoryCodes
                            .Append(StrengthPlanPreviewRule.ReducedVolumeNotice)
                            .Append(StrengthScheduleAssignmentRule.SessionsReducedForMuscleRecovery)
                            .Append(SingleStrengthSessionForRecoverySpacing).ToArray(),
                        ExerciseReviewConditions = StrengthPlanPreviewMapperV020.ToResponse(reviewedDay,
                                sourceData?.ExerciseIdentity).ExerciseReviewConditions,
                        RequiresReducedVolumeAcknowledgment = true
                    };
                }
            }
            else if (oneSession.LimitationCodes.SequenceEqual([WorkoutGenerationEngineV2.PartialCoverageTimeLimitedCode]))
                scheduled = scheduled with
                {
                    LimitationCodes = scheduled.LimitationCodes
                        .Append(SingleStrengthSessionCouldNotFitSessionDuration).ToArray()
                };
        }
        var anchorLocalDate = sourceData.CurrentAccountLocalDate ?? request.LocalDate;
        var generationPlan = generation is null
            ? null
            : GenerationPlanV2Mapper.ToPlan(generation, sourceData, anchorLocalDate);
        var projected = generationPlan is null
            ? scheduled
            : GenerationPlanV2Mapper.ForCanonicalUse(scheduled with { GenerationV2 = generationPlan });
        var actualExerciseIds = projected.Sessions.Where(session => session.PlannedWeekday.HasValue)
            .SelectMany(session => session.Slots)
            .Where(slot => slot.ExerciseId.HasValue).Select(slot => slot.ExerciseId!.Value).Distinct().ToArray();
        var movementGaps = WeeklyMovementCoverageRule.MissingPatterns(actualExerciseIds, sourceData.Catalog);
        return projected with
        {
            WeeklyCoverage = ProjectWeeklyCoverage(projected, sourceData),
            AdvisoryCodes = projected.AdvisoryCodes.Concat(movementGaps).Distinct(StringComparer.Ordinal)
                .OrderBy(code => code, StringComparer.Ordinal).ToArray(),
            SourceProfileVersion = sourceData.ProfileVersion,
            SourceInjuryFingerprint = sourceData.InjuryFingerprint,
            SourceActivePlanId = sourceData.ActivePlanId,
            SourceActiveRevisionId = sourceData.ActiveRevisionId,
            SourceHistoryFingerprint = sourceData.HistoryFingerprint,
            SourceCatalogFingerprint = sourceData.CatalogFingerprint,
            SourceTimeZoneVersion = sourceData.TimeZoneVersion,
            SourceExperienceVersion = sourceData.ExperienceVersion,
            SourceAnswerVersion = sourceData.AnswerVersion,
            SourceObservedHistoryFingerprint = sourceData.ObservedHistoryFingerprint,
            SourceReadinessRevision = sourceData.ReadinessRevision,
            SourceMuscleGroupsByExerciseId = sourceData.MuscleGroupsByExerciseId?.ToDictionary(
                pair => pair.Key, pair => pair.Value.OrderBy(value => value, StringComparer.Ordinal).ToArray())
        };
    }

    /// <summary>Counts delivered rows once with the shared ledger. Absent evidence is reported as
    /// unattributed, never as a zero-work week.</summary>
    private static WeeklyCoverageV020? ProjectWeeklyCoverage(StrengthPlanPreviewResponseV020 projected,
        StrengthPlanPreviewSourceV020 source)
    {
        if (projected.GenerationV2 is not { } plan) return null;
        var strengthSessions = plan.Sessions.Where(session => session.Exercises.Count > 0).ToArray();
        if (strengthSessions.Length == 0) return null;
        var catalogById = WeeklyCoverageProjection.CatalogById(source);
        var (experience, focus) = WeeklyCoverageProjection.Context(source);
        var rows = strengthSessions.Select(session => new PlannedSessionV2(
            session.SessionIndex, session.Weekday, session.LocalDate,
            (WorkoutActivityType)session.ActivityTypeId, null, session.GeneralWarmupMinutes,
            session.EstimatedTotalMinutes,
            session.Exercises.Sum(exercise => exercise.WorkingSets),
            session.Exercises.Select(exercise => new PlannedExercisePrescriptionV2(
                exercise.OrderIndex, exercise.ExerciseId, exercise.ExerciseName,
                Enum.TryParse<MovementPattern>(exercise.Pattern, out var pattern) ? pattern : MovementPattern.AntiExtension,
                !exercise.IsOptional, exercise.WarmUpSets, exercise.WorkingSets,
                exercise.MinRepetitions, exercise.MaxRepetitions, exercise.TargetRir, exercise.RestSeconds,
                Enum.TryParse<SessionLoadStatusV2>(exercise.LoadStatus, out var loadStatus)
                    ? loadStatus : SessionLoadStatusV2.BodyweightZeroAddedLoad,
                exercise.PrescribedLoadKg, 0m, exercise.SupersetGroupId, exercise.SelectionReasonCode)).ToArray())).ToArray();
        var summary = MuscleAccountingRuleV2.Evaluate(rows, catalogById, experience, focus);
        return WeeklyCoverageProjection.Project(summary, plan.PolicyVersion, plan.CatalogVersion);
    }

    private static bool IsSafeSingleStrengthSession(PlannedSessionV2 session, StrengthPlanPreviewSourceV020 source,
        int sessionLimitMinutes)
    {
        if (session is not { Activity: WorkoutActivityType.GeneralStrength, SplitKind: SplitKindV2.FullBody,
                AttachedFinisher: null, Exercises.Count: > 0, PhysicalWorkingSets: > 0 } ||
            session.EstimatedTotalMinutes <= 0 || session.EstimatedTotalMinutes > sessionLimitMinutes ||
            source.MuscleGroupsByExerciseId is not { } musclesByExercise)
            return false;

        var muscles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var exercise in session.Exercises)
        {
            if (!musclesByExercise.TryGetValue(exercise.ExerciseId, out var groups) ||
                groups.Count == 0 || groups.Any(string.IsNullOrWhiteSpace))
                return false;
            muscles.UnionWith(groups);
        }

        return WorkoutScheduleValidationRule.Validate(
            [new(session.Weekday, session.Activity, true, muscles, session.EstimatedTotalMinutes)]).Count == 0;
    }

    private static StrengthPlanPreviewResponseV020 NoSelectedStrengthFit() =>
        StrengthPlanPreviewMapperV020.ToResponse(StrengthPlanPreviewRule.Evaluate(null, null)) with
        {
            Status = nameof(StrengthPlanPreviewStatus.Limited),
            LimitationCodes = [StrengthStyleSelectionRule.NoSafeStrengthStyleFitCode]
        };
}
