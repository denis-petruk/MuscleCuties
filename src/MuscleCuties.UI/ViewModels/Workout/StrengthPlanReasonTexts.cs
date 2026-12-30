namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>What each planning reason code means for her. A code either has a text here or stands on the silent list with
/// the reason why; nothing falls back to an internal sentence or a bare label.</summary>
public static class StrengthPlanReasonTexts
{
    /// <summary>Codes that name a safety limit. They are always shown, whatever else the plan has to say.</summary>
    private static readonly HashSet<string> SafetyCodes = new(StringComparer.Ordinal)
    {
        "SystemicRedFlagRequiresMedicalAdvice", "WorkoutPopulationBirthDateRequired", "WorkoutPopulationDateUnavailable",
        "WorkoutPopulationAgeUnsupported", "WorkoutPopulationPregnancyUnsupported", "RestrictionOrSymptomRequiresReview",
        "NoSafeStrengthContentRemaining", "NoSafeStrengthStyleFit", "SessionWithheld", "MovementOmitted", "NoEquivalentMovement"
    };

    private const string BlockedByOurData = "A fault in our own data blocks the plan; the disabled button gives the way out.";
    private const string AskedInTheForm = "The form marks the unanswered question.";
    private const string ShownByThePrescription = "The sets, reps and weights already show the level the plan starts from.";

    /// <summary>Codes that are deliberately not shown, each with the reason.</summary>
    public static IReadOnlyDictionary<string, string> Silent { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // The plan is blocked by a fault she cannot fix; the reason beside the disabled button says what to do.
        ["InvalidGenerationInput"] = BlockedByOurData,
        ["InvalidOrDuplicateCatalog"] = BlockedByOurData,
        ["InvalidStrengthDayCount"] = BlockedByOurData,
        ["UnsupportedGoal"] = BlockedByOurData,
        ["UnsupportedInputContractVersion"] = BlockedByOurData,
        ["UnsupportedPolicyVersion"] = BlockedByOurData,
        ["UnsupportedReadyPolicy"] = BlockedByOurData,
        ["InvalidStrengthPreviewInput"] = BlockedByOurData,
        ["PlanningProfileDataInvalid"] = BlockedByOurData,
        ["UnsupportedPlanningInputVersion"] = BlockedByOurData,
        ["PrimaryMuscleMissing"] = BlockedByOurData,
        ["DirectSetCeilingExceeded"] = BlockedByOurData,
        ["StrengthWeekdayAssignmentInvalid"] = BlockedByOurData,
        ["ActivityExperienceInputMismatch"] = BlockedByOurData,
        ["DuplicateCatalogExerciseId"] = BlockedByOurData,
        ["InvalidTemplateSelectionInput"] = BlockedByOurData,
        ["InvalidTemplateSlotDefinition"] = BlockedByOurData,
        ["RequiredCoverageExceedsStyleExerciseMaximum"] = BlockedByOurData,
        ["TemplateExceedsHighIntensityHeavyMainMaximum"] = BlockedByOurData,
        ["TemplateVolumeFloorReviewMissing"] = BlockedByOurData,
        ["VolumeBelowTemplateFloor"] = BlockedByOurData,
        ["ExerciseSetsMustBePositive"] = BlockedByOurData,
        ["ActivityExperienceInvalid"] = BlockedByOurData,
        ["ScheduleStrengthMuscleMetadataMissing"] = BlockedByOurData,
        // The form marks the question itself.
        ["EquipmentProfileAnswerMissing"] = AskedInTheForm,
        ["GoalProfileAnswerMissing"] = AskedInTheForm,
        ["RequiredAnswersMissing"] = AskedInTheForm,
        ["ClimbingCompetenceMissing"] = AskedInTheForm,
        ["ClimbingInstructionMissing"] = AskedInTheForm,
        ["DuplicateActivityAnswers"] = AskedInTheForm,
        ["SwimmingAbilityMissing"] = AskedInTheForm,
        ["SwimmingFacilityMissing"] = AskedInTheForm,
        ["SwimmingStyleMissing"] = AskedInTheForm,
        ["YogaTypeMissing"] = AskedInTheForm,
        // How the starting level was chosen; the sets, reps and weights of every day already show the result.
        ["BeginnerProfileUsesConservativeStrengthPrescription"] = ShownByThePrescription,
        ["ProfileExperienceUsedAsFallbackForMissingHistory"] = ShownByThePrescription,
        ["StrongActivityHistoryUpgradesBeginnerProfileWithVolumeCeiling"] = ShownByThePrescription,
        ["StrongActivityHistoryUpgradesModalityWithProfileVolumeCap"] = ShownByThePrescription,
        ["CardioAttachedAsPostStrengthFinisher"] = "The day's length names the walk after the strength work.",
        ["OptionalSlotOmittedByExerciseLimit"] = "An optional extra was never promised, so nothing is missing for her.",
        ["WeeklyMovementCoverageUnknown"] = "Our catalogue could not name a movement; the exercises themselves are all listed."
    };

    /// <summary>True when the code names a safety limit.</summary>
    public static bool IsSafety(string code) => SafetyCodes.Contains(Family(code));

    /// <summary>True when the code is known and deliberately not shown.</summary>
    public static bool IsSilent(string code) => Silent.ContainsKey(Family(code));

    /// <summary>The code without the exercise, muscle or session it was raised for.</summary>
    public static string Family(string code)
    {
        var end = code.IndexOf(':', StringComparison.Ordinal);
        if (end < 0 && (code.StartsWith("PrimaryRegionCoverageBelow", StringComparison.Ordinal) ||
                        code.StartsWith("LowerBodyCoverageBelow", StringComparison.Ordinal) ||
                        code.StartsWith("WeeklyVolume", StringComparison.Ordinal)))
            end = code.IndexOf('_', StringComparison.Ordinal);
        return end < 0 ? code : code[..end];
    }

    /// <summary>The text key of a reason code, or null when it has none.</summary>
    public static string? KeyFor(string code) => KeyForFamily(Family(code));

    private static string? KeyForFamily(string reasonCode) => reasonCode switch
    {
        "SelectedActivityFocus" => "Workout_Generation_Reason_SelectedActivityFocus",
        "GoalFatLoss" => "Workout_Generation_Reason_GoalFatLoss",
        "GoalMuscleTone" => "Workout_Generation_Reason_GoalMuscleTone",
        "GoalStrength" => "Workout_Generation_Reason_GoalStrength",
        "GoalMaintainHealth" => "Workout_Generation_Reason_GoalMaintainHealth",
        "GoalPriorityLimited" => "Workout_Generation_Reason_GoalPriorityLimited",
        "ActivitySelectionMissing" or "NoActivitiesSelected" => "Workout_Generation_Reason_NoActivitiesSelected",
        "AvailableWeekdaysMustContainOneToSevenDistinctDays" or "AvailableWeekdayValueInvalid" =>
            "Workout_Generation_Reason_AvailableWeekdays",
        "ActivityEligibilityEvidenceMissing" or "ActivityEligibilityEvidenceDuplicate" =>
            "Workout_Generation_Reason_ActivityEvidence",
        "ActivityNotExplicitlySelected" or "ActivityNotSelected" or "ChosenStrengthActivityNotSelected" or
        "StrengthAlternativeNotChosen" =>
            "Workout_Generation_Reason_ActivityNotSelected",
        "ActivityPrescriptionNotEligible" or "UnsupportedActivity" or "InvalidActivityInput" or
        "InvalidActivityValue" or "ChosenStrengthActivityMustBeStrengthActivity" =>
            "Workout_Generation_Reason_ActivityNotEligible",
        "ActivityNotSupportedByPersistedPlan" => "Workout_Generation_Reason_ActivityNotSupportedBySavedPlan",
        "ClimbingCompetenceNotConfirmed" or "RopeActivityRequiresCompetenceConfirmation" =>
            "Workout_Generation_Reason_ClimbingCompetence",
        "YogaContentClassificationMissing" => "Workout_Generation_Reason_YogaContent",
        "YogaClassificationInconsistent" => "Workout_Generation_Reason_YogaInconsistent",
        "SystemicRedFlagRequiresMedicalAdvice" => "Workout_Generation_Reason_SystemicStop",
        "WorkoutPopulationBirthDateRequired" or "WorkoutPopulationDateUnavailable" or
        "WorkoutPopulationAgeUnsupported" or "WorkoutPopulationPregnancyUnsupported" => reasonCode,
        "NoSafeStrengthContentRemaining" or "NoSafeStrengthStyleFit" =>
            "Workout_Generation_Reason_NoSafeStrengthContentRemaining",
        "SessionWithheld" => "Workout_Generation_SessionWithheldOne",
        "MovementOmitted" => "Workout_Generation_MovementOmitted",
        "NoEquivalentMovement" => "Workout_Generation_Reason_NoEquivalentMovement",
        "RestrictionOrSymptomRequiresReview" => "Workout_Generation_Reason_RestrictionReview",
        "SessionDurationMissing" or "SessionDurationMustBePositive" or "SelectedDurationOutsideAllowedRange" =>
            "Workout_Generation_Reason_SessionDurationMissing",
        "SessionDurationExceedsSupportedRange" or "SessionDurationOutsideSavedPreferenceRange" or
        "SessionDurationMustUseSavedPreferenceIncrement" or "SessionDurationDoesNotMatchPrescription" =>
            "Workout_Generation_Reason_SessionDurationInvalid",
        "SelectedDurationAppliedToPrescription" or "UserOrCatalogSelectedDuration" =>
            "Workout_Generation_Reason_SavedDurationApplied",
        "ActivityFrequencyPreferenceMissing" or "ActivityFrequencyPreferenceInvalid" =>
            "Workout_Generation_Reason_FrequencyPreference",
        "ActivityFrequencyLimitedByAvailableWeekdays" => "Workout_Generation_Reason_FrequencyLimited",
        "HardDayLimitReached" => "Workout_Generation_Reason_HardDayLimit",
        "StrengthSessionsReducedForMuscleRecovery" => "Workout_Generation_Reason_StrengthRecoverySpacing",
        "NoSafeDayAvailable" or "NotOnStrengthOrClimbingDay" => "Workout_Generation_Reason_NoSafeDay",
        "HiitUnderlyingCardioActivityUnsupported" => "Workout_Generation_Reason_HiitUnderlyingCardioUnsupported",
        "HiitUnderlyingCardioActivityMissing" or "HiitRequiresSelectedEstablishedCardio" or
        "HiitEligibilityNotEstablishedByRequiredEvidence" =>
            "Workout_Generation_Reason_HiitEligibility",
        "OneContinuousSessionReplacedByHiit" or "ReplacesOneCardioSession" =>
            "Workout_Generation_Reason_HiitReplacedCardio",
        "RestDayIsNotAWorkoutSession" or "ExplicitRestDay" => "Workout_Generation_Reason_RestDay",
        "ActivityHistoryInsufficientOrInvalid" or "ActivityHistoryInsufficient" =>
            "Workout_Generation_Reason_HistoryInsufficient",
        "EstablishedActivityAfterExtendedBreak" => "Workout_Generation_Reason_ExtendedBreak",
        "EstablishedActivityHistory" => "Workout_Generation_Reason_EstablishedHistory",
        "BelowEstablishedActivityThreshold" => "Workout_Generation_Reason_HistoryBelowThreshold",
        "BeginnerProfileRequiresGeneralStrength" =>
            "Workout_Generation_Fallback_BeginnerProfileRequiresGeneralStrength_Scheduled",
        "HighVolumeRequiresEstablishedResistanceHistory" =>
            "Workout_Generation_Fallback_HighVolumeRequiresEstablishedResistanceHistory_Scheduled",
        "ReplacedWithGeneralStrength" => "Workout_Generation_Activity_ReplacedWithGeneralStrength",
        "DirectBeginnerGeneralStrengthSettingsApplied" => "Workout_Generation_DirectBeginnerGeneralStrength",
        "HighVolumeConservativeStart" => "Workout_Generation_Reason_HighVolumeConservativeStart",
        "HeavyStrengthRequiresEstablishedHistoryFourExposuresKnownLoadAndCurrentFamiliarity" =>
            "Workout_Generation_Reason_StrengthHistory",
        "HighIntensityMainNeedsFourExposuresKnownManageableLoad" or
        "HighIntensitySelectedMainPrerequisiteMissing" =>
            "Workout_Generation_Reason_HighIntensityEvidenceMissing",
        "HighIntensitySaferAlternativePrescriptionReviewMissing" or
        "HighIntensityMainRequiresExplicitUserConfirmation" or
        "EveryRequiredHighIntensityMainNeedsFourExposuresKnownLoadAndFamiliarity" =>
            "Workout_Generation_Reason_HighIntensityExerciseEvidence",
        "MaximumTwoHeavyMainMovementsPerSession" or "MaximumFourExercisesPerSession" or
        "MaximumFiveExercisesPerSession" or "AccessoriesUseTwoSetsOfTenToFifteen" or
        "InitialDirectSetLimitTenPerPrimaryMusclePerWeek" or "NoMaximalTestingOrFailure" =>
            "Workout_Generation_Reason_TrainingLimits",
        "ConfirmFacilityAccessAndIndependentAbilityOrChooseInstructorLedActivity" or
        "IndependentSwimmingNotEligibleWithoutAccessAndAbility" or "AskContinuousVersusSwimRestPreference" =>
            "Workout_Generation_Reason_SwimAccessOrPreference",
        "TimeBasedWithoutInventedDistanceOrPace" or "ComfortableToModerateWithoutInventedPaceOrDistance" =>
            "Workout_Generation_Reason_TimeBasedActivity",
        "OptionalThirtySecondsComfortableSwimmingThirtySecondsRest" =>
            "Workout_Generation_Reason_SwimIntervalsOptional",
        "SelectedUnderlyingCardioActivity" => "Workout_Generation_Reason_HiitSelectedModality",
        "NoProgression" => "Workout_Generation_Reason_NoProgression",
        "HardButNotAllOut" => "Workout_Generation_Reason_HardNotAllOut",
        "BeginnerClimbingRequiresAppropriateInstructionOrSupervision" =>
            "Workout_Generation_Reason_ClimbingInstruction",
        "FacilityVisitIncludesWarmupAttemptsRestAndTransitions" =>
            "Workout_Generation_Reason_ClimbingVisitIncludesTransitions",
        "NoGradesOrFingerLoading" => "Workout_Generation_Reason_NoClimbingGradesOrFingerLoading",
        "RetainedManageableBaseline" or "RetainedExistingSchedule" =>
            "Workout_Generation_Reason_RetainedManageableBaseline",
        "FacilityVisitDuration" => "Workout_Generation_Reason_ClimbingVisitDuration",
        "ClassifyYogaByContentBeforeSelectingDuration" => "Workout_Generation_Reason_YogaContent",
        "ChooseAnEligibleCatalogOrUserDuration" => "Workout_Generation_Reason_ChooseActivityDuration",
        "ClassifiedByActualContent" => "Workout_Generation_Reason_YogaClassifiedByContent",
        "UseEligibleCatalogMovementsAndRestrictionMappings" => "Workout_Generation_Reason_ReviewedMovements",
        "WeeklyCoverageMissing_UpperPull_Equipment" => "Workout_Generation_MissingUpperPullEquipment",
        "WeeklyCoverageMissing_UpperPull_BandAnchorRequired" => "Workout_Generation_MissingUpperPullBandAnchor",
        "WeeklyCoverageMissing_DirectCalves" => "Workout_Generation_MissingDirectCalves",
        "WeeklyCoverageMissing_DirectRearDelts" => "Workout_Generation_MissingDirectRearDelts",
        "WeeklyCoverageBelowTarget_DirectGluteDays" => "Workout_Generation_BelowTargetDirectGluteDays",
        "WeeklyCoverageBelowTarget_DynamicCore" => "Workout_Generation_BelowTargetDynamicCore",
        "WeeklyCoverageMissing_GluteFocusHipAbduction" or "WeeklyCoverageMissing_GluteFocusAbduction" => "Workout_Generation_MissingGluteFocusAbduction",
        "DefaultsApplied" => "Workout_Generation_Reason_DefaultsApplied",
        "WeeklySequenceReduced" => "Workout_Generation_Reason_WeeklySequenceReduced",
        "PartialMovementCoverage" => "Workout_Generation_Reason_PartialMovementCoverage",
        "StrengthDaysReduced" => "Workout_Generation_Reason_StrengthDaysReduced",
        "StrengthSessionsExceedAvailableWeekdays" => "Workout_Generation_Reason_StrengthDaysReduced",
        "OneDayFullBodyHasLimitedWeeklyCoverage" or "StrengthDaysInsufficientForMinimumCoverage" => "Workout_Generation_OneDayCoverageNotice",
        "FewerThanTwoDeliveredOccurrences" => "Workout_Generation_Reason_FewerThanTwoDeliveredOccurrences",
        "InsufficientDeliveredDirectWork" => "Workout_Generation_Reason_InsufficientDeliveredDirectWork",
        "MissingReviewedAttribution" => "Workout_Generation_Reason_MissingReviewedAttribution",
        "BelowVolumeTarget" => "Workout_Generation_Reason_BelowVolumeTarget",
        "PartialCoverageDueToSessionDuration" or "MovementOmittedForDuration" => "Workout_Generation_VolumeFitsLength",
        "StrengthVolumeReducedToFitDurationOrSchedule" => "Workout_Generation_ReducedVolumeNotice",
        "NoFitWithinTimeBudget" or "InvalidSessionDuration" or "SingleStrengthSessionCouldNotFitSessionDuration" or
        "StrengthWarmupOrCooldownDurationMissing" or "SelectedActivityDurationInvalid" or
        "RequiredMovementWorkExceedsSessionDurationOrTimingMissing" => "Workout_Generation_LimitationTiming",
        "SingleStrengthSessionForRecoverySpacing" => "Workout_Generation_RecoverySpacingAlternative",
        "HiitDeferredInWorkoutEngineV2" => "Workout_Generation_Reason_HiitNotPlanned",
        "CompatibleSupersetsAppliedForDuration" => "Workout_Generation_Reason_PairedExercises",
        "NearZeroRecentExposureDowngradedToBeginner" => "Workout_Generation_Reason_RestartLevel",
        "WeeklyDirectVolumeAboveTarget" or "WeeklyVolumeExceedsTierMaximum" => "Workout_Generation_Reason_AboveVolumeTarget",
        "WeeklyMovementCoverageMissing_KneeExtension" => "Workout_Generation_MissingKneeExtension",
        "WeeklyMovementCoverageMissing_KneeFlexion" => "Workout_Generation_MissingKneeFlexion",
        "WeeklyMovementCoverageMissing_HipExtension" => "Workout_Generation_MissingHipExtension",
        "PrimaryRegionCoverageBelowMinimum" or "LowerBodyCoverageBelowMinimum" or "WeeklyDirectVolumeBelowTarget" or
        "WeeklyVolumeBelowTierMinimum" =>
            "Workout_Generation_Reason_BelowVolumeTarget",
        "PrimaryRegionCoverageBelowPreferred" or "ThreeExposuresUnavailableWithTwoStrengthDays" =>
            "Workout_Generation_CoveragePreferredNotice",
        "ActivityExperienceHistoryMissing" => "Workout_Generation_LimitationExperience",
        "AvailableWeekdaysMissing" or "AvailableWeekdaysMissingOrInvalid" => "Workout_Generation_Reason_AvailableWeekdays",
        "ActivityNotSelectedInProfile" => "Workout_Generation_Reason_ActivityNotSelected",
        "CatalogEligibilityMetadataMissing" or "TemplateSlotReviewMissing" or "RequiredMovementSlotUnresolved" or
        "NoEligibleCatalogExercise" => "Workout_Generation_LimitationReview",
        "PartialCoverageDueToEquipmentOrCatalog" => "Workout_Generation_Reason_PartialMovementCoverage",
        "MixedActivityScheduleIncomplete" or "StrengthWeekdayAssignmentUnavailable" or
        "ScheduleConsecutiveStrengthMuscleGroups" or "ScheduleDuplicateActivityOnDay" or
        "ScheduleHiitStrengthOrClimbingConflict" or "ScheduleInvalidDay" or "ScheduleInvalidOccurrenceAdjustment" or
        "ScheduleMultipleHardSessionsOnDay" or "ScheduleMultipleStrengthSessionsOnDay" or "ScheduleTooManyHardDays" or
        "ScheduleTooManySessionsOnDay" =>
            "Workout_Generation_Reason_ScheduleIncomplete",
        _ => null
    };
}
