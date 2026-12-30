using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UseCases.Features.Workout.Contracts;

namespace MuscleCuties.UseCases.Features.Workout.Planning;

/// <summary>Translates preview contracts to and from the Core planning rule.</summary>
internal static class StrengthPlanPreviewMapperV020
{
    public const string MixedActivityScheduleIncompleteCode = "MixedActivityScheduleIncomplete";
    public const string NoSafeStrengthContentRemainingCode = "NoSafeStrengthContentRemaining";

    /// <summary>The preview choices a request carries.</summary>
    public static StrengthPlanPreviewChoices ToChoices(StrengthPlanPreviewRequestV020 request) => new(
        WorkoutActivityContractMapper.ToCore(request.Activity),
        request.LocalDate,
        request.ActivityHistory is { } history
            ? new ActivityTrainingHistory(history.ActivityId, history.ConsistentParticipationWeeks,
                history.AverageSessionsPerWeekInRecentFourWeeks, history.LastCompletedSessionDate,
                history.IsSelfReported)
            : null,
        request.ExcludedExerciseIds,
        request.UserConfirmedFamiliarExerciseIds,
        request.UnknownExperienceAssessmentCompleted,
        request.UserConfirmedManageableLoadExerciseIds,
        request.AcknowledgedSubstitutionPairKeys,
        request.WarmupMinutes,
        request.CooldownMinutes,
        request.AvailableWeekdays,
        request.AllowMovementOmissionsForDuration);

    /// <summary>The preview data a loaded source carries.</summary>
    public static StrengthPlanPreviewData ToData(StrengthPlanPreviewSourceV020 source) => new(
        source.Goal,
        source.Equipment,
        source.ActiveInjuryFlags,
        source.HasCurrentSymptoms,
        source.SelectedActivityTypes?.Select(activity => (WorkoutActivityType)activity).ToHashSet(),
        source.AvailableWeekdays,
        source.ActivitySessionDurationsMinutes?.ToDictionary(
            duration => (WorkoutActivityType)duration.Key,
            duration => duration.Value),
        source.ProfileTrainingExperience,
        source.Catalog,
        source.PreferredExerciseByOriginalId,
        source.AcceptedExerciseIds,
        source.CompletedExerciseExposureCounts,
        source.KnownManageableLoadExerciseIds,
        source.SecondsPerRepByExerciseId,
        source.PrimaryMuscleByExerciseId,
        source.ReviewedAllowedExerciseIdsByTemplateSlot,
        source.TemplateSlotReviewConditions)
    {
        GoalPriorityByExerciseId = source.GoalPriorityByExerciseId,
        TemplateVolumeFloors = source.TemplateVolumeFloors?.ToDictionary(pair => pair.Key, pair =>
            new TemplateVolumeFloor(pair.Value.TemplateId, pair.Value.MinimumWorkingSets, pair.Value.MinimumExercises,
                pair.Value.MinimumSetsBySlotId, TemplateVolumeFloorRule.ReviewedStatus)),
        MuscleGroupsByExerciseId = source.MuscleGroupsByExerciseId,
        RestrictedActivities = source.RestrictedActivityTypes?
            .Select(activity => (WorkoutActivityType)activity).ToHashSet(),
        BlockedMovementPatterns = source.BlockedMovementPatterns,
        GluteFocus = source.GluteFocus,
        EquipmentCapabilities = source.DraftEquipmentCapabilities ?? source.SavedAnswers?.EquipmentCapabilities
    };

    /// <summary>Maps a preview result onto its response.</summary>
    public static StrengthPlanPreviewResponseV020 ToResponse(StrengthPlanPreviewResult result,
        ExerciseIdentityMap? identity = null) => new(
        StrengthPlanPreviewRule.PolicyId,
        StrengthPlanPreviewRule.Version,
        StrengthPlanPreviewRule.RulesetVersion,
        result.Status.ToString(),
        (int)result.Experience,
        result.Sessions.Select(session => new StrengthPlanPreviewSessionV020(
            session.TemplateId,
            session.TemplateVersion,
            session.SessionIndex,
            session.EstimatedMinutes,
            session.Slots.Select(slot => new StrengthPlanSlotOutputV020(
                slot.SlotId,
                (int)slot.MovementSlot,
                slot.IsRequired,
                (int)slot.PrescriptionRole,
                slot.IsHeavyMain,
                slot.ExerciseId,
                slot.ExerciseName,
                slot.SelectionReason,
                slot.AppliedPrescriptionRule,
                slot.Sets,
                slot.MinimumRepetitions,
                slot.MaximumRepetitions,
                slot.RepetitionsInReserve,
                slot.RestSeconds,
                slot.LimitationCodes)
            {
                PublicExerciseId = slot.ExerciseId is { } definitionId ? identity?.PublicIdForDefinition(definitionId) : null
            }).ToArray(),
            session.LimitationCodes,
            session.SlotReviewConditions,
            session.PlannedWeekday)).ToArray(),
        result.LimitationCodes,
        result.ExerciseReviewConditions.Select(condition => new StrengthExerciseReviewConditionV020(
            condition.ExerciseId,
            condition.ExerciseName,
            condition.ExperienceConditions,
            condition.ReviewConditions)
        {
            PublicExerciseId = identity?.PublicIdForDefinition(condition.ExerciseId)
        }).ToArray(),
        result.AdvisoryCodes,
        EffectiveActivityTypeId: result.EffectiveActivity.HasValue ? (int)result.EffectiveActivity.Value : null,
        FallbackSource: result.FallbackSource,
        FallbackReasonCode: result.FallbackReasonCode,
        RequiresReducedVolumeAcknowledgment: result.RequiresReducedVolumeAcknowledgment)
    {
        MinimumRequiredSessionMinutes = result.MinimumRequiredSessionMinutes
    };

    /// <summary>Maps the mixed schedule onto its response.</summary>
    public static MixedActivityScheduleV020 ToMixedSchedule(MixedActivityWeekScheduleResult result) => new(
        WorkoutSessionOrderingRule.Assign(result.Sessions).Select(session => new MixedActivityScheduleSessionV020(
            (int)session.Activity,
            session.Day,
            session.DurationMinutes,
            session.IsHardSession,
            session.DayOrder,
            ToOccurrencePrescription(session.OccurrencePrescription))).ToArray(),
        result.Activities.Select(activity => new MixedActivityScheduleDecisionV020(
            (int)activity.Activity,
            activity.Disposition.ToString(),
            activity.PrescriptionStatus?.ToString(),
            activity.PolicySessionsPerWeek,
            activity.TargetSessionsPerWeek,
            activity.ScheduledSessionsPerWeek,
            activity.Reasons,
            activity.Prescription?.Modality.ToString(),
            activity.EffectiveActivity.HasValue ? (int)activity.EffectiveActivity.Value : null,
            activity.FallbackReasonCode,
            activity.MaxSessionsPerWeek,
            ToOccurrencePrescription(activity.Prescription))).ToArray(),
        result.InputReasons);

    /// <summary>The prescription output for one occurrence.</summary>
    private static ActivitySessionPrescriptionOutputV020? ToOccurrencePrescription(
        ActivitySessionPrescription? prescription) => prescription is null ? null : new(
        (int)prescription.Activity, prescription.Purpose.ToString(), prescription.Modality.ToString(),
        prescription.Intensity.ToString(), prescription.TrainingStyle.ToString(), prescription.FrequencyPerWeek,
        prescription.WarmupMinutes, prescription.MainMinutes, prescription.CooldownMinutes, prescription.Sets,
        prescription.MinimumRepetitions, prescription.MaximumRepetitions, prescription.RepetitionsInReserve,
        prescription.RestSeconds, prescription.IntervalWorkCount, prescription.IntervalWorkSeconds,
        prescription.IntervalRecoveryCount, prescription.IntervalRecoverySeconds,
        prescription.RequiresUserConfirmation, prescription.Reasons);

    /// <summary>Adds the mixed schedule to the preview response.</summary>
    public static StrengthPlanPreviewResponseV020 AttachMixedSchedule(
        StrengthPlanPreviewResponseV020 response,
        MixedActivityWeekScheduleResult schedule,
        WorkoutActivityDto chosenStrengthActivity)
    {
        var coreStrengthActivity = WorkoutActivityContractMapper.ToCore(chosenStrengthActivity);
        var strengthDays = schedule.Sessions
            .Where(session => session.Activity == coreStrengthActivity ||
                              (response.EffectiveActivityTypeId.HasValue && (int)session.Activity == response.EffectiveActivityTypeId.Value))
            .Select(session => session.Day)
            .ToArray();
        var effectiveCount = Math.Min(response.Sessions.Count, strengthDays.Length);

        var hasStrengthDays = strengthDays.Length > 0;
        var totalScheduledSessions = schedule.Sessions.Count;

        // When strength sessions are scheduled, fit volume to the placed days with their planned weekdays.
        // Strength content is mandatory: a non-strength-only schedule remains a limited preview.
        var alignedStrengthSessions = hasStrengthDays
            ? schedule.StrengthAssignments is { } assignments
                ? assignments.Select(item => response.Sessions[item.SessionIndex] with { PlannedWeekday = item.Day }).ToArray()
                : response.Sessions.Take(effectiveCount)
                    .Select((session, index) => session with { PlannedWeekday = strengthDays[index] }).ToArray()
            : response.Sessions
                .Select(session => session with { PlannedWeekday = null })
                .ToArray();

        var hasStrengthContent = alignedStrengthSessions.Any(session =>
            session.Slots.Any(slot => slot.ExerciseId.HasValue));
        var hasStrengthInEverySession = alignedStrengthSessions.All(session =>
            session.Slots.Any(slot => slot.ExerciseId.HasValue));
        var placedStrengthSessions = hasStrengthDays ? alignedStrengthSessions.Length : 0;
        var isVolumeReduced = hasStrengthDays && placedStrengthSessions < response.Sessions.Count;
        var isIncomplete = schedule.InputReasons.Count > 0 ||
                           !hasStrengthContent || !hasStrengthInEverySession ||
                           (response.Sessions.Count > 0 && !hasStrengthDays) ||
                           totalScheduledSessions == 0;
        // Recovery spacing (StrengthScheduleAssignmentRule.Reconcile) can cut sessions after the
        // Core preview ran. Re-apply its weekly checks to the placed week: fewer strength days than
        // the coverage minimum is Limited exactly as a one-day template is; any cut is reduced volume.
        var placementCoverageLimitations = hasStrengthDays && isVolumeReduced &&
            placedStrengthSessions < TenRegionMuscleCoverageRule.MinimumWeeklySessionExposures
                ? new[] { TenRegionMuscleCoverageRule.DaysInsufficientForCoverageCode }
                : Array.Empty<string>();

        // Placed strength sessions satisfy availability, clearing template-overflow limitation codes.
        var limitationCodes = isIncomplete
            ? response.LimitationCodes
                .Append(MixedActivityScheduleIncompleteCode)
                .Concat(hasStrengthContent
                    ? Array.Empty<string>()
                    : new[] { NoSafeStrengthContentRemainingCode })
                .Concat(placementCoverageLimitations)
                .Distinct(StringComparer.Ordinal)
                .ToArray()
            : response.LimitationCodes
                .Where(code => code is not "StrengthSessionsExceedAvailableWeekdays" and not MixedActivityScheduleIncompleteCode)
                .Concat(placementCoverageLimitations)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        var advisoryCodes = isVolumeReduced
            ? response.AdvisoryCodes
                .Append(StrengthPlanPreviewRule.ReducedVolumeNotice)
                .Concat(schedule.Activities.Any(decision => decision.Reasons.Contains(
                        StrengthScheduleAssignmentRule.SessionsReducedForMuscleRecovery, StringComparer.Ordinal))
                    ? new[] { StrengthScheduleAssignmentRule.SessionsReducedForMuscleRecovery }
                    : Array.Empty<string>())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(code => code, StringComparer.Ordinal)
                .ToArray()
            : response.AdvisoryCodes;

        var isFeasible = !isIncomplete &&
                         limitationCodes.Length == 0 &&
                         alignedStrengthSessions.Length > 0 &&
                         hasStrengthContent && hasStrengthInEverySession &&
                         totalScheduledSessions > 0 &&
                         response.Status != nameof(StrengthPlanPreviewStatus.InvalidInput);

        var status = isFeasible
            ? nameof(StrengthPlanPreviewStatus.Feasible)
            : isIncomplete || totalScheduledSessions == 0 || !hasStrengthContent ||
              placementCoverageLimitations.Length > 0
                ? nameof(StrengthPlanPreviewStatus.Limited)
                : response.Status;

        return response with
        {
            Status = status,
            Sessions = hasStrengthContent ? alignedStrengthSessions : Array.Empty<StrengthPlanPreviewSessionV020>(),
            LimitationCodes = limitationCodes,
            AdvisoryCodes = advisoryCodes,
            MixedActivitySchedule = ToMixedSchedule(schedule),
            RequiresReducedVolumeAcknowledgment = isVolumeReduced || response.RequiresReducedVolumeAcknowledgment
        };
    }
}
