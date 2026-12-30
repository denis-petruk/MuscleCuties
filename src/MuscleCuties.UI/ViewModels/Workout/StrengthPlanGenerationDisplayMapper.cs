using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>Turns a plan preview into readable rows: activity and weekday labels, coverage and limitation notes,</summary>
/// and the per-session schedule the generation page shows.</summary>
internal static class StrengthPlanGenerationDisplayMapper
{
    private const int NoPolicyReasons = 0;
    private const decimal NoDurationMinutes = 0m;
    private const int OneSessionPerWeek = 1;
    private const string NoStatusMessage = "";
    private const string MixedActivityScheduleIncompleteCode = "MixedActivityScheduleIncomplete";
    private const string NoSafeStrengthContentRemainingCode = "NoSafeStrengthContentRemaining";
    private const string RecoverySpacingFallbackCode = "SingleStrengthSessionForRecoverySpacing";
    private const string RecoverySpacingDurationLimitCode = "SingleStrengthSessionCouldNotFitSessionDuration";
    private const string SessionWithheldCodePrefix = "SessionWithheld:";
    private const int OneWithheldSession = 1;
    private const string SessionWithheldOneKey = "Workout_Generation_SessionWithheldOne";
    private const string SessionWithheldManyKey = "Workout_Generation_SessionWithheldManyFormat";
    private static readonly HashSet<string> ReadyBoundedReasons = new(StringComparer.Ordinal)
    {
        "DefaultsApplied", "WeeklySequenceReduced", "PartialMovementCoverage",
        "StrengthDaysReduced", "OneDayFullBodyHasLimitedWeeklyCoverage",
        "FewerThanTwoDeliveredOccurrences", "InsufficientDeliveredDirectWork",
        "MissingReviewedAttribution", "BelowVolumeTarget"
    };

    /// <summary>The session as its display model.</summary>
    public static MixedActivitySessionDisplay ToMixedActivitySessionDisplay(
        MixedActivityScheduleSessionV020 session, StrengthPlanPreviewResponseV020? preview = null)
    {
        var title = LocalizedFormat.Format("Workout_Generation_MixedSessionTitleFormat",
            FullWeekdayLabel(session.Weekday), ActivityLabel(session.ActivityTypeId));
        var effortKey = session.IsHardSession
            ? "Workout_Generation_HigherEffortSession"
            : "Workout_Generation_RegularEffortSession";
        var duration = session.DurationMinutes > NoDurationMinutes
            ? LocalizedFormat.Format("Workout_Generation_MixedSessionDurationFormat",
                session.DurationMinutes.ToString("0", CultureInfo.CurrentCulture))
            : UiTextCatalog.Get("Workout_Generation_EstimateUnavailable");
        if (IsStrengthActivity(session.ActivityTypeId))
            duration = StrengthDuration(session.DurationMinutes, MatchedWalk(session, preview));
        var details = LocalizedFormat.Format("Workout_Generation_MixedSessionDetailsFormat", duration,
            UiTextCatalog.Get(effortKey));
        return new MixedActivitySessionDisplay(title, details)
        {
            Day = FullWeekdayLabel(session.Weekday),
            Activity = ActivityLabel(session.ActivityTypeId),
            Duration = duration,
            PhaseDetail = PhaseDetailText(session.OccurrencePrescription),
            IconGlyph = WorkoutActivityIcons.ForActivity(session.ActivityTypeId)
        };
    }

    private static bool IsStrengthActivity(int id) => (WorkoutActivityDto)id is
        WorkoutActivityDto.GeneralStrength or WorkoutActivityDto.HighVolumeStrength or WorkoutActivityDto.StrengthHighIntensity;

    // The mixed schedule projects each canonical session's one-based rank within its day.
    // Never join on a translated title or assume the wire lists use the same enumeration order.
    private static GenerationFinisherV2? MatchedWalk(MixedActivityScheduleSessionV020 row,
        StrengthPlanPreviewResponseV020? preview)
    {
        if (row.DayOrder is not > 0 || preview?.GenerationV2 is not { } plan ||
            preview.MixedActivitySchedule?.Sessions.Count(s => s.Weekday == row.Weekday && s.DayOrder == row.DayOrder) != 1)
            return null;
        var day = plan.Sessions.Where(s => s.Weekday == row.Weekday).OrderBy(s => s.SessionIndex).ToArray();
        if (day.Length < row.DayOrder.Value || day.DistinctBy(s => s.SessionIndex).Count() != day.Length)
            return null;
        var candidate = day[row.DayOrder.Value - 1];
        return candidate.ActivityTypeId == row.ActivityTypeId && candidate.EstimatedTotalMinutes == row.DurationMinutes &&
               candidate.Exercises.Count > 0 ? candidate.AttachedFinisher : null;
    }

    internal static string StrengthDuration(decimal? total, GenerationFinisherV2? finisher)
    {
        if (total is not > 0) return UiTextCatalog.Get("Workout_Generation_EstimateUnavailable");
        return finisher is { ActivityTypeId: (int)WorkoutActivityDto.Walking, DurationMinutes: > 0 } &&
               total.Value > finisher.DurationMinutes
            ? UiTextCatalog.Format("Workout_Generation_OptionalWalkSplit", decimal.Ceiling(total.Value - finisher.DurationMinutes), finisher.DurationMinutes)
            : UiTextCatalog.Format("Workout_Generation_AllInEstimate", decimal.Ceiling(total.Value));
    }

    /// <summary>
    /// The timed phase a session actually prescribes. Only supplied values are shown; an activity
    /// without a phase split stays silent instead of inventing a warm-up or interval block.
    /// </summary>
    private static string PhaseDetailText(ActivitySessionPrescriptionOutputV020? prescription)
    {
        if (prescription is null)
            return NoStatusMessage;

        var parts = new List<string>();
        if (prescription.WarmupMinutes is { } warmup)
            parts.Add(LocalizedFormat.Format("Workout_Generation_PhaseWarmupFormat",
                warmup.ToString("0.#", CultureInfo.CurrentCulture)));
        if (prescription.MainMinutes is { } main)
            parts.Add(LocalizedFormat.Format("Workout_Generation_PhaseMainFormat",
                main.ToString("0.#", CultureInfo.CurrentCulture)));
        if (prescription.CooldownMinutes is { } cooldown)
            parts.Add(LocalizedFormat.Format("Workout_Generation_PhaseCooldownFormat",
                cooldown.ToString("0.#", CultureInfo.CurrentCulture)));
        if (prescription.IntervalWorkCount is { } workCount && prescription.IntervalWorkSeconds is { } workSeconds)
            parts.Add(LocalizedFormat.Format("Workout_Generation_PhaseIntervalsFormat",
                workCount.ToString(CultureInfo.CurrentCulture),
                workSeconds.ToString("0.#", CultureInfo.CurrentCulture)));
        if (prescription.IntervalRecoveryCount is { } recoveryCount &&
            prescription.IntervalRecoverySeconds is { } recoverySeconds)
            parts.Add(LocalizedFormat.Format("Workout_Generation_PhaseRecoveryFormat",
                recoveryCount.ToString(CultureInfo.CurrentCulture),
                recoverySeconds.ToString("0.#", CultureInfo.CurrentCulture)));
        return string.Join(" · ", parts);
    }

    /// <summary>The decision as its display model.</summary>
    public static MixedActivityDecisionDisplay ToMixedActivityDecisionDisplay(
        MixedActivityScheduleDecisionV020 decision)
    {
        var disposition = DispositionLabel(decision.Disposition);
        var prescriptionStatus = decision.PrescriptionStatus;
        var status = string.IsNullOrWhiteSpace(prescriptionStatus) ||
                     string.Equals(prescriptionStatus, "Eligible", StringComparison.Ordinal)
            ? disposition
            : LocalizedFormat.Format("Workout_Generation_ActivityDecisionStatusFormat", disposition,
                PrescriptionStatusLabel(prescriptionStatus));

        if (decision.ScheduledSessionsPerWeek > 0 &&
            decision.EffectiveActivityTypeId.HasValue && decision.EffectiveActivityTypeId.Value != decision.ActivityTypeId)
        {
            status = UiTextCatalog.Get("Workout_Generation_Activity_ReplacedWithGeneralStrength");
        }

        var frequency = ActivityFrequencySummary(decision);
        var shouldExplain = !string.Equals(decision.Disposition, "Scheduled", StringComparison.Ordinal) ||
                            !string.IsNullOrWhiteSpace(decision.PrescriptionStatus) &&
                            !string.Equals(decision.PrescriptionStatus, "Eligible", StringComparison.Ordinal) ||
                            decision.EffectiveActivityTypeId.HasValue && decision.EffectiveActivityTypeId.Value != decision.ActivityTypeId;
        string[] reasons = shouldExplain
            ? decision.ReasonCodes
                .Where(code => !IsInformationalDiagnosticCode(code))
                .Select(code => decision.ScheduledSessionsPerWeek == 0 &&
                    code is "BeginnerProfileRequiresGeneralStrength" or
                        "HighVolumeRequiresEstablishedResistanceHistory"
                    ? UiTextCatalog.Get("Workout_Generation_Reason_HistoryInsufficient")
                    : ScheduleReasonMessage(code))
                .Where(reason => reason.Length > 0)
                .Distinct()
                .ToArray()
            : Array.Empty<string>();
        return new MixedActivityDecisionDisplay(
            ActivityLabel(decision.ActivityTypeId), status, frequency,
            new ObservableCollection<string>(reasons));
    }

    /// <summary>The activity's name for an id that may come from a newer server build, in which case it reads as</summary>
    /// unknown rather than as an empty label.</summary>
    public static string ActivityLabel(int activityTypeId)
    {
        if (!Enum.IsDefined(typeof(WorkoutActivityDto), activityTypeId))
            return UiTextCatalog.Get("Workout_Generation_UnknownActivity");

        return ActivityLabel((WorkoutActivityDto)activityTypeId);
    }

    /// <summary>The label for an activity.</summary>
    public static string ActivityLabel(WorkoutActivityDto activity) => activity switch
    {
        WorkoutActivityDto.GeneralStrength => UiTextCatalog.Get("Workout_Generation_GeneralStrength"),
        WorkoutActivityDto.HighVolumeStrength => UiTextCatalog.Get("Workout_Generation_HighVolumeStrength"),
        WorkoutActivityDto.StrengthHighIntensity => UiTextCatalog.Get("Workout_Generation_HighIntensityStrength"),
        WorkoutActivityDto.RockClimbing => UiTextCatalog.Get("Workout_Generation_Activity_RockClimbing"),
        WorkoutActivityDto.Hiit => UiTextCatalog.Get("Workout_Generation_Activity_Hiit"),
        WorkoutActivityDto.Cycling => UiTextCatalog.Get("Workout_Generation_Activity_Cycling"),
        WorkoutActivityDto.Running => UiTextCatalog.Get("Workout_Generation_Activity_Running"),
        WorkoutActivityDto.Swimming => UiTextCatalog.Get("Workout_Generation_Activity_Swimming"),
        WorkoutActivityDto.Yoga => UiTextCatalog.Get("Workout_Generation_Activity_Yoga"),
        WorkoutActivityDto.Walking => UiTextCatalog.Get("Workout_Generation_Activity_Walking"),
        WorkoutActivityDto.Rowing => UiTextCatalog.Get("Workout_Generation_Activity_Rowing"),
        WorkoutActivityDto.Elliptical => UiTextCatalog.Get("Workout_Generation_Activity_Elliptical"),
        WorkoutActivityDto.Mobility => UiTextCatalog.Get("Workout_Generation_Activity_Mobility"),
        WorkoutActivityDto.GentleRecovery => UiTextCatalog.Get("Workout_Generation_Activity_GentleRecovery"),
        WorkoutActivityDto.RestDay => UiTextCatalog.Get("Workout_Generation_Activity_RestDay"),
        WorkoutActivityDto.Other => UiTextCatalog.Get("Workout_Generation_Activity_Other"),
        _ => UiTextCatalog.Get("Workout_Generation_UnknownActivity")
    };

    /// <summary>
    /// The label for an activity name that the server sends as its enum name (for example "Hiit" or "RockClimbing")
    /// in injury restrictions. Unknown names are returned unchanged.
    /// </summary>
    public static string BlockedActivityLabel(string activityName)
    {
        if (!Enum.TryParse<WorkoutActivityDto>(activityName, ignoreCase: false, out var activity)
            || !Enum.IsDefined(activity))
            return activityName;

        return ActivityLabel(activity);
    }

    /// <summary>The description shown for a strength activity.</summary>
    public static string StrengthPlanDescription(WorkoutActivityDto activity) => activity switch
    {
        WorkoutActivityDto.GeneralStrength => UiTextCatalog.Get("Workout_Generation_GeneralStrengthDescription"),
        WorkoutActivityDto.HighVolumeStrength => UiTextCatalog.Get("Workout_Generation_HighVolumeStrengthDescription"),
        WorkoutActivityDto.StrengthHighIntensity => UiTextCatalog.Get("Workout_Generation_HighIntensityStrengthDescription"),
        _ => string.Empty
    };

    /// <summary>The full label for a weekday.</summary>
    public static string FullWeekdayLabel(DayOfWeek weekday) => UiTextCatalog.Get(weekday switch
    {
        DayOfWeek.Monday => "Workout_Generation_FullDayMonday",
        DayOfWeek.Tuesday => "Workout_Generation_FullDayTuesday",
        DayOfWeek.Wednesday => "Workout_Generation_FullDayWednesday",
        DayOfWeek.Thursday => "Workout_Generation_FullDayThursday",
        DayOfWeek.Friday => "Workout_Generation_FullDayFriday",
        DayOfWeek.Saturday => "Workout_Generation_FullDaySaturday",
        DayOfWeek.Sunday => "Workout_Generation_FullDaySunday",
        _ => "Workout_Generation_UnknownDay"
    });

    /// <summary>The short label for a weekday.</summary>
    public static string ShortWeekdayLabel(DayOfWeek weekday) => UiTextCatalog.Get(WeekdayLabelKey(weekday));

    /// <summary>The one short weekday resource key set; session titles and day chips both read it.</summary>
    public static string WeekdayLabelKey(DayOfWeek weekday) => weekday switch
    {
        DayOfWeek.Monday => "Workout_Generation_DayMonday",
        DayOfWeek.Tuesday => "Workout_Generation_DayTuesday",
        DayOfWeek.Wednesday => "Workout_Generation_DayWednesday",
        DayOfWeek.Thursday => "Workout_Generation_DayThursday",
        DayOfWeek.Friday => "Workout_Generation_DayFriday",
        DayOfWeek.Saturday => "Workout_Generation_DaySaturday",
        DayOfWeek.Sunday => "Workout_Generation_DaySunday",
        _ => "Workout_Generation_UnknownDay"
    };

    /// <summary>The message shown for a reason code, or nothing when the code has nothing to say to her. A code this
    /// app version does not know is written to the trace, never to the screen.</summary>
    public static string ScheduleReasonMessage(string reasonCode)
    {
        if (StrengthPlanReasonTexts.KeyFor(reasonCode) is { } key)
            return UiTextCatalog.Get(key);
        if (!StrengthPlanReasonTexts.IsSilent(reasonCode))
            Trace.WriteLine($"[StrengthPlanGeneration] Reason code without a text: {reasonCode}.");
        return NoStatusMessage;
    }

    /// <summary>Explains the recovery-spacing alternative only when the server actually produced it.</summary>
    public static string? RecoverySpacingFallbackNotice(StrengthPlanPreviewResponseV020? preview) =>
        preview is { Status: "Feasible", Sessions.Count: OneSessionPerWeek } &&
        preview.AdvisoryCodes.Contains(RecoverySpacingFallbackCode, StringComparer.Ordinal)
            ? UiTextCatalog.Get("Workout_Generation_RecoverySpacingAlternative")
            : null;

    /// <summary>Whether the current draft is specifically blocked by the shorter session preference.</summary>
    public static bool HasRecoverySpacingDurationLimit(StrengthPlanPreviewResponseV020? preview) =>
        preview is { Status: not "Feasible" } &&
        preview.LimitationCodes.Contains(RecoverySpacingDurationLimitCode, StringComparer.Ordinal);

    /// <summary>Localized notes for a Ready response: bounded reasoning and delivered coverage gaps only.</summary>
    public static IReadOnlyList<string> ReadyNotes(ReadyWorkoutPreview? preview)
    {
        if (preview is null)
            return [];
        var notes = new List<string>();
        foreach (var code in (preview.Reasons ?? Array.Empty<string>()).Where(ReadyBoundedReasons.Contains))
            notes.Add(ScheduleReasonMessage(code));
        AddWeeklyCoverageGapNotes(preview.WeeklyCoverage, notes);
        return notes.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static void AddWeeklyCoverageGapNotes(WeeklyCoverageV020? coverage, List<string> notes)
    {
        if (coverage is null)
            return;
        foreach (var gap in (coverage.Regions ?? Array.Empty<RegionCoverageV020>())
            .Select(region => region?.GapReason).Where(code => code is
                "FewerThanTwoDeliveredOccurrences" or "InsufficientDeliveredDirectWork" or
                "MissingReviewedAttribution" or "BelowVolumeTarget")
            .OfType<string>().Distinct(StringComparer.Ordinal))
            notes.Add(ScheduleReasonMessage(gap));
    }

    /// <summary>Everything the plan has to say about itself, most important first.</summary>
    public static IReadOnlyList<string> CoverageNotes(StrengthPlanPreviewResponseV020? preview)
    {
        var notes = StrengthPlanNotes.From(preview);
        return [.. notes.Shown, .. notes.Details];
    }

    /// <summary>The notes shown after a plan is accepted: the short notes of the preview and every activity that did not
    /// make it, so she knows what the plan will not do.</summary>
    public static IReadOnlyList<string> PostAcceptanceNotices(StrengthPlanPreviewResponseV020? preview, int? sessionMinutes = null)
    {
        if (preview is null)
            return [];
        var notes = StrengthPlanNotes.From(preview, sessionMinutes: sessionMinutes).Shown.ToList();
        foreach (var decision in preview.MixedActivitySchedule?.Activities ?? [])
        {
            if (decision.ActivityTypeId == (int)WorkoutActivityDto.RestDay ||
                decision.Disposition is not ("Blocked" or "Omitted" or "PartiallyScheduled"))
                continue;
            var display = ToMixedActivityDecisionDisplay(decision);
            notes.Add($"{display.Activity}: {display.Status}. {display.Frequency} {string.Join(", ", display.Reasons)}".Trim());
        }
        return notes.Distinct().ToArray();
    }

    /// <summary>One line naming why the plan is limited, combining plan-level and per-session codes without repeating</summary>
    /// the same reason twice.</summary>
    public static string GetPreviewLimitationMessage(StrengthPlanPreviewResponseV020? preview)
    {
        if (preview is null)
            return NoStatusMessage;

        var reasons = preview.LimitationCodes
            .Concat(preview.Sessions.SelectMany(session => session.LimitationCodes))
            .Concat(preview.Sessions.SelectMany(session => session.Slots)
                .SelectMany(slot => slot.LimitationCodes))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var scopeCode in new[] { "WorkoutPopulationBirthDateRequired",
                     "WorkoutPopulationDateUnavailable", "WorkoutPopulationAgeUnsupported",
                     "WorkoutPopulationPregnancyUnsupported" })
            if (reasons.Contains(scopeCode))
                return UiTextCatalog.Get(scopeCode);

        if (reasons.Contains("SystemicRedFlagRequiresMedicalAdvice"))
            return UiTextCatalog.Get("Workout_Generation_Reason_SystemicStop");

        if (reasons.Contains("NoSafeStrengthStyleFit") &&
            (preview.MixedActivitySchedule?.Sessions.Count ?? 0) == 0)
            return UiTextCatalog.Get("Workout_Generation_Reason_NoSafeActivity");

        if (preview.AdvisoryCodes.Contains("NoSafeStrengthStyleFit") && preview.Status == "Feasible")
            return UiTextCatalog.Get("Workout_Generation_Reason_NoSafeStrengthContentRemaining");

        if (preview.Status == "Feasible" &&
            preview.FallbackReasonCode is "BeginnerProfileRequiresGeneralStrength" or
                "HighVolumeRequiresEstablishedResistanceHistory")
        {
            return UiTextCatalog.Get("Workout_Generation_Fallback_HvsToGs_Preview");
        }

        if (reasons.Contains("BeginnerProfileRequiresGeneralStrength") ||
            reasons.Contains("HighVolumeRequiresEstablishedResistanceHistory"))
            return UiTextCatalog.Get("Workout_Generation_Reason_HistoryInsufficient");

        if (reasons.Contains("StrengthSessionsExceedAvailableWeekdays"))
            return UiTextCatalog.Get("Workout_Generation_LimitationStrengthWeekdays");

        if (reasons.Contains(NoSafeStrengthContentRemainingCode))
        {
            return UiTextCatalog.Get("Workout_Generation_Reason_NoSafeStrengthContentRemaining");
        }

        if (reasons.Any(IsSessionWithheldCode))
            return SessionWithheldNote(preview);

        if (HasRecoverySpacingDurationLimit(preview))
            return UiTextCatalog.Get("Workout_Generation_RecoverySpacingDurationLimit");

        if (reasons.Contains(MixedActivityScheduleIncompleteCode) &&
            preview.MixedActivitySchedule is { } schedule)
        {
            var remainingReason = schedule.InputReasonCodes
                .Concat(schedule.Activities
                    .Where(activity => activity.Disposition is "Blocked" or "Omitted" or "PartiallyScheduled")
                    .SelectMany(activity => activity.ReasonCodes))
                .FirstOrDefault(code => !IsInformationalDiagnosticCode(code) &&
                    code is not "ActivityPrescriptionNotEligible" and not "ReplacedWithGeneralStrength");
            return remainingReason is not null && ScheduleReasonMessage(remainingReason) is { Length: > 0 } reason
                ? reason
                : UiTextCatalog.Get("Workout_Generation_Reason_ScheduleIncomplete");
        }

        if (preview.Status == "Feasible" &&
            preview.AdvisoryCodes.Contains("DirectBeginnerGeneralStrengthSettingsApplied"))
        {
            return UiTextCatalog.Get("Workout_Generation_DirectBeginnerGeneralStrength");
        }

        if (reasons.Contains("HighIntensityMainNeedsFourExposuresKnownManageableLoad") ||
            reasons.Contains("HighIntensitySelectedMainPrerequisiteMissing"))
            return UiTextCatalog.Get("Workout_Generation_Reason_HighIntensityEvidenceMissing");

        if (reasons.Contains("HighIntensitySaferAlternativePrescriptionReviewMissing") ||
            reasons.Contains("HighIntensityMainRequiresExplicitUserConfirmation") ||
            reasons.Contains("EveryRequiredHighIntensityMainNeedsFourExposuresKnownLoadAndFamiliarity"))
            return UiTextCatalog.Get("Workout_Generation_Reason_HighIntensityExerciseEvidence");

        var key = reasons.Overlaps(["StrengthWarmupOrCooldownDurationMissing", "SessionDurationMissing",
                "SelectedActivityDurationInvalid",
                "RequiredMovementWorkExceedsSessionDurationOrTimingMissing"])
            ? "Workout_Generation_LimitationTiming"
            : reasons.Overlaps(["ActivityExperienceHistoryMissing", "ActivityHistoryInsufficientOrInvalid"])
                ? "Workout_Generation_LimitationExperience"
                : reasons.Overlaps(["CatalogEligibilityMetadataMissing", "TemplateSlotReviewMissing",
                    "RequiredMovementSlotUnresolved"])
                    ? "Workout_Generation_LimitationReview"
                    : "Workout_Generation_LimitationGeneral";
        return UiTextCatalog.Get(key);
    }

    /// <summary>
    /// The server withholds a session whose strength block has no safe exercise left instead of
    /// sending it empty, and reports it as <c>SessionWithheld:&lt;template&gt;</c>. The preview states how
    /// many sessions were removed and why; it is silent when none were.
    /// </summary>
    public static string SessionWithheldNote(StrengthPlanPreviewResponseV020? preview)
    {
        if (preview is null)
            return NoStatusMessage;

        var withheld = preview.AdvisoryCodes
            .Concat(preview.LimitationCodes)
            .Concat(preview.Sessions.SelectMany(session => session.LimitationCodes))
            .Where(IsSessionWithheldCode)
            .Distinct(StringComparer.Ordinal)
            .Count();
        return withheld switch
        {
            NoPolicyReasons => NoStatusMessage,
            OneWithheldSession => UiTextCatalog.Get(SessionWithheldOneKey),
            _ => LocalizedFormat.Format(SessionWithheldManyKey, withheld.ToString(CultureInfo.CurrentCulture))
        };
    }

    /// <summary>True when the code says a session was withheld.</summary>
    private static bool IsSessionWithheldCode(string? code) =>
        code is not null && code.StartsWith(SessionWithheldCodePrefix, StringComparison.Ordinal);

    /// <summary>The scheduled sessions per week when the plan sets them, otherwise the target it was aiming for, marked</summary>
    /// as a target so the two are never confused.</summary>
    private static string ActivityFrequencySummary(MixedActivityScheduleDecisionV020 decision)
    {
        if (decision.ScheduledSessionsPerWeek > NoPolicyReasons)
            return FrequencyValue(decision.ScheduledSessionsPerWeek);
        return decision.TargetSessionsPerWeek is > NoPolicyReasons
            ? LocalizedFormat.Format("Workout_Generation_ActivityTargetFormat",
                FrequencyValue(decision.TargetSessionsPerWeek))
            : NoStatusMessage;
    }

    /// <summary>A session count as text, with its own singular wording and "not specified" when the plan left it open.</summary>
    private static string FrequencyValue(int? value)
    {
        if (!value.HasValue)
            return UiTextCatalog.Get("Workout_Generation_NotSpecified");

        return LocalizedFormat.Format(value.Value == OneSessionPerWeek
                ? "Workout_Generation_ActivityFrequencyOneSessionFormat"
                : "Workout_Generation_ActivityFrequencyMultipleSessionsFormat",
            value.Value.ToString(CultureInfo.CurrentCulture));
    }

    /// <summary>The label for a schedule disposition.</summary>
    private static string DispositionLabel(string disposition) => disposition switch
    {
        "Scheduled" => UiTextCatalog.Get("Workout_Generation_Disposition_Scheduled"),
        "PartiallyScheduled" => UiTextCatalog.Get("Workout_Generation_Disposition_Partial"),
        "Omitted" => UiTextCatalog.Get("Workout_Generation_Disposition_Omitted"),
        "Blocked" => UiTextCatalog.Get("Workout_Generation_Disposition_Blocked"),
        "NotScheduled" => UiTextCatalog.Get("Workout_Generation_Disposition_NotScheduled"),
        _ => UiTextCatalog.Get("Workout_Generation_Disposition_Review")
    };

    /// <summary>The label for a prescription status.</summary>
    private static string PrescriptionStatusLabel(string status) => status switch
    {
        "Eligible" => UiTextCatalog.Get("Workout_Generation_Prescription_Eligible"),
        "OfferGeneralStrength" => UiTextCatalog.Get("Workout_Generation_Prescription_OfferGeneralStrength"),
        "NeedsFamiliarization" => UiTextCatalog.Get("Workout_Generation_Prescription_NeedsFamiliarization"),
        "NeedsUserDuration" => UiTextCatalog.Get("Workout_Generation_Prescription_NeedsUserDuration"),
        "BlockedByRestriction" => UiTextCatalog.Get("Workout_Generation_Prescription_BlockedByRestriction"),
        "NotSelected" => UiTextCatalog.Get("Workout_Generation_Prescription_NotSelected"),
        "Unsupported" => UiTextCatalog.Get("Workout_Generation_Prescription_Unsupported"),
        _ => UiTextCatalog.Get("Workout_Generation_Prescription_Review")
    };

    private static readonly HashSet<string> InformationalDiagnosticCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "NoProgression",
        "HardButNotAllOut",
        "RetainedManageableBaseline",
        "RetainedExistingSchedule",
        "ClassifiedByActualContent",
        "UserOrCatalogSelectedDuration",
        "SelectedDurationAppliedToPrescription",
        "SelectedUnderlyingCardioActivity",
        "ReplacesOneCardioSession",
        "OneContinuousSessionReplacedByHiit",
        "UseEligibleCatalogMovementsAndRestrictionMappings",
        "TimeBasedWithoutInventedDistanceOrPace",
        "ComfortableToModerateWithoutInventedPaceOrDistance",
        "FacilityVisitIncludesWarmupAttemptsRestAndTransitions",
        "FacilityVisitDuration",
        "NoGradesOrFingerLoading",
        "MaximumTwoHeavyMainMovementsPerSession",
        "MaximumFourExercisesPerSession",
        "MaximumFiveExercisesPerSession",
        "AccessoriesUseTwoSetsOfTenToFifteen",
        "InitialDirectSetLimitTenPerPrimaryMusclePerWeek",
        "NoMaximalTestingOrFailure",
        "OptionalThirtySecondsComfortableSwimmingThirtySecondsRest",
        "EstablishedActivityHistory",
        "ExplicitRestDay",
        "RestDayIsNotAWorkoutSession",
        "HighVolumeConservativeStart"
    };

    /// <summary>True when the code only informs the user.</summary>
    public static bool IsInformationalDiagnosticCode(string? code) =>
        !string.IsNullOrWhiteSpace(code) && InformationalDiagnosticCodes.Contains(code);
}
