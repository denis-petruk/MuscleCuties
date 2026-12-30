using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>A plan says what matters in a few plain notes; no internal code, bare label or false cause reaches her.</summary>
public sealed partial class StrengthPlanNotesTests
{
    /// <summary>The stored one-day plan that showed a column of muscle names and an internal sentence.</summary>
    private static readonly string[] StoredCodes =
    [
        "DirectBeginnerGeneralStrengthSettingsApplied", "GoalFatLoss", "LowerBodyCoverageBelowMinimum_Glutes",
        "OneDayFullBodyHasLimitedWeeklyCoverage", "PartialCoverageDueToSessionDuration",
        "PrimaryRegionCoverageBelowMinimum_Biceps", "PrimaryRegionCoverageBelowMinimum_Calves",
        "ProfileExperienceUsedAsFallbackForMissingHistory", "StrengthDaysInsufficientForMinimumCoverage",
        "StrengthVolumeReducedToFitDurationOrSchedule", "WeeklyCoverageBelowTarget_DirectGluteDays",
        "WeeklyCoverageBelowTarget_DynamicCore", "WeeklyCoverageMissing_DirectCalves",
        "WeeklyCoverageMissing_DirectRearDelts", "WeeklyMovementCoverageMissing_KneeFlexion"
    ];

    [Fact]
    public void One_short_day_reads_as_three_notes_and_leaves_the_rest_for_the_details()
    {
        var notes = StrengthPlanNotes.From(OneDay(), sessionMinutes: 30);

        Assert.Equal(
        [
            "Workout_Generation_VolumeFitsMinutesOnDayFormat:30,Workout_Generation_OnMonday",
            "Workout_Generation_MusclesOnceFormat:Workout_Generation_MuscleInline_Glutes, Workout_Generation_MuscleInline_Chest",
            "Workout_Generation_MusclesNotDirectFormat:Workout_Generation_MuscleInline_RearDelts, Workout_Generation_MuscleInline_Calves"
        ], notes.Shown);
        Assert.Equal(["Workout_Generation_DirectBeginnerGeneralStrength", "Workout_Generation_MissingKneeFlexion",
            "Workout_Generation_Reason_GoalFatLoss"], notes.Details);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(20)]
    public void A_length_the_plan_does_not_prove_is_not_named(int? minutes) =>
        Assert.Equal("Workout_Generation_VolumeFitsLength", StrengthPlanNotes.From(OneDay(), sessionMinutes: minutes).Shown[0]);

    [Fact]
    public void Without_a_coverage_ledger_the_muscles_still_stand_in_one_sentence()
    {
        var notes = StrengthPlanNotes.From(OneDay() with { WeeklyCoverage = null });
        Assert.Contains("Workout_Generation_MusclesBelowTargetFormat:Workout_Generation_MuscleInline_Glutes, " +
                        "Workout_Generation_MuscleInline_Biceps, Workout_Generation_MuscleInline_Calves", notes.Shown);
    }

    [Fact]
    public void Muscles_with_uncredited_work_are_never_called_untrained()
    {
        var notes = StrengthPlanNotes.From(OneDay() with
        {
            WeeklyCoverage = Coverage(new RegionCoverageV020("Calves", 0m, 0m, 0, "MissingReviewedAttribution"))
        });
        Assert.DoesNotContain(notes.Shown.Concat(notes.Details), note => note.Contains("MuscleInline_Calves", StringComparison.Ordinal));
        Assert.Contains("Workout_Generation_Reason_MissingReviewedAttribution", notes.Shown.Concat(notes.Details));
    }

    [Fact]
    public void Safety_limits_come_first_and_neither_they_nor_a_smaller_volume_move_to_the_details()
    {
        var notes = StrengthPlanNotes.From(OneDay() with
        {
            AdvisoryCodes =
            [
                .. StoredCodes, "MovementOmitted:KneeDominant", "SessionWithheld:B", "NoEquivalentMovement",
                "RestrictionOrSymptomRequiresReview"
            ]
        }, sessionMinutes: 30);

        Assert.Equal(["Workout_Generation_MovementOmitted", "Workout_Generation_SessionWithheldOne",
            "Workout_Generation_Reason_NoEquivalentMovement", "Workout_Generation_Reason_RestrictionReview",
            "Workout_Generation_VolumeFitsMinutesOnDayFormat:30,Workout_Generation_OnMonday"], notes.Shown);
        Assert.Contains("Workout_Generation_MissingKneeFlexion", notes.Details);
    }

    [Fact]
    public void A_medical_stop_names_itself_beside_the_disabled_button()
    {
        var preview = OneDay() with { Status = "Limited", LimitationCodes = ["SystemicRedFlagRequiresMedicalAdvice"] };
        Assert.Equal("Workout_Generation_Reason_SystemicStop", StrengthPlanGenerationDisplayMapper.GetPreviewLimitationMessage(preview));
    }

    [Fact]
    public void An_unknown_code_is_never_put_on_the_screen()
    {
        Assert.Empty(StrengthPlanGenerationDisplayMapper.ScheduleReasonMessage("CodeFromANewerServer"));
        var known = StrengthPlanNotes.From(OneDay());
        var notes = StrengthPlanNotes.From(OneDay() with { AdvisoryCodes = [.. StoredCodes, "CodeFromANewerServer"] });
        Assert.Equal(known.Shown.Concat(known.Details), notes.Shown.Concat(notes.Details));
    }

    /// <summary>Every code-like name in the planning rules is a text, a deliberate silence with its reason, or listed here
    /// as something that is not a reason code. A new one fails until somebody decides which it is.</summary>
    [Theory]
    [MemberData(nameof(PlanningSources))]
    public void Every_reason_code_has_a_text_or_a_reason_to_stay_silent(string file)
    {
        var codes = File.ReadLines(Path.Combine(SourceRoot(), file))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
            .SelectMany(line => CodeLiteral().Matches(line)).Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal);
        Assert.Empty(codes.Where(code => StrengthPlanReasonTexts.KeyFor(code) is null &&
            !StrengthPlanReasonTexts.IsSilent(code) &&
            !NotReasonCodes.Contains(StrengthPlanReasonTexts.Family(code))));
        Assert.All(StrengthPlanReasonTexts.Silent, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value)));
        Assert.All(StrengthPlanReasonTexts.Silent.Keys, code => Assert.Null(StrengthPlanReasonTexts.KeyFor(code)));
    }

    public static TheoryData<string> PlanningSources()
    {
        var root = SourceRoot();
        var data = new TheoryData<string>();
        foreach (var name in new[]
                 {
                     "WorkoutGenerationEngineV2", "GenerationPlanV2Mapper", "GoalProgrammingRule", "StrengthPlanPreviewRule",
                     "StrengthPlanPreviewMapperV020", "PreviewStrengthPlanV020UseCase", "MixedActivityWeekScheduleRule",
                     "MixedActivitySessionDurationRule", "ActivityPrescriptionRule", "ActivityExperienceRule",
                     "ActivitySafetyAnswersRule", "StrengthScheduleAssignmentRule", "StrengthWeekdayAssignmentRule",
                     "StrengthStyleSelectionRule", "StrengthTemplateResolver", "TemplateVolumeFloorRule",
                     "TenRegionMuscleCoverageRule", "LowerBodyCoverageRule", "WeeklyMovementCoverageRule",
                     "WeeklyCoverageProjection", "WeeklyHypertrophyVolumeRule", "HiitEligibilityEvidenceRule",
                     "YogaClassificationRule", "WorkoutPopulationScopeRule", "ProfileTrainingExperiencePlanningRule",
                     "WorkoutScheduleValidationRule"
                 })
            data.Add(Assert.Single(Directory.EnumerateFiles(root, name + ".cs", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path)),
                path => !path.Contains("obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)));
        return data;
    }

    private static readonly HashSet<string> NotReasonCodes = new(StringComparer.Ordinal)
    {
        // Rule trace of the engine: kept with the plan for support, in no list the app reads.
        "NoClaim", "CardioFinisherAttached", "CardioProgression", "CardioScheduledStandalone", "CompatibleAlternativeSelected",
        "ContinuityAnchorReused", "DurationTrimmedForBudget", "Experience", "InconsistentResolvedSafety",
        "ObservedTimingApplied", "PopulationScopeBlocked", "ReadinessReducedOptionalSet", "RecoveryAwareExerciseSelection",
        "Rolling7DayInitialLowerVolumeCapped", "Rolling7DayLoadAccounted", "SafeAlternativeForTimeBudget", "SafetyStop",
        "SelectionRestrictionExcluded", "SetReducedForBudget", "SingleSetFallback", "SingleVariableDurationStepRecommended",
        "SupersetAppliedForBudget", "SupersetPaired", "TrimmedAccessory", "TrimmedExercise", "TrimmedSets",
        "UnselectedActivitiesNotScheduled", "WeekCandidates", "WeeklyDirectAccessoryOccurrenceRemoved", "WeeklyDirectSetAdded",
        "WeeklyDirectVolumeCapped", "WeeklySplit",
        // Status words, code prefixes and answers to a request, handled by their own flow.
        "Limited", "Resolved", "Infeasible", "Invalid", "Configured", "Unreviewed", "Scheduled", "WeeklyCoverage",
        "WeeklyMovementCoverage", "GeneralStrengthFallback", "SavedWorkoutAvailabilityChanged", "NoStrengthStyleSelected",
        "MultipleFittingStylesIdentified", "CLIMBING_HARD_DAY_CONFLICT",
        // Why one exercise was picked over another: the row's own selection reason.
        "CompatibleAcceptedPlanSelection", "EligibleUserPreference", "FamiliarExercise", "FamiliarWithUsablePerformanceHistory",
        "GoalPriorityCatalogMatch", "StableCatalogExerciseIdTieBreak", "StudyBasedEvidenceRanking", "UsablePerformanceHistory",
        // Movement and muscle names.
        "HipDominant", "KneeDominant", "UpperPull", "UpperPush", "Abdominals", "Abductors", "Adductor", "Adductors",
        "AnteriorDeltoid", "AntiExtension", "AntiLateralFlexion", "AntiRotation", "Biceps", "BicepsBrachii", "BicepsFemoris",
        "CalfRaise", "Calves", "Deltoids", "ElbowExtension", "ElbowFlexion", "Gastrocnemius", "GluteMax", "GluteMaximus",
        "GluteMed", "GluteMedius", "Glutes", "GluteusMaximus", "Hamstring", "Hamstrings", "HipAbduction", "HipAbductors",
        "HipAdductors", "HipHinge", "HipThrust", "HorizontalPull", "HorizontalPush", "KneeExtension", "KneeFlexion",
        "LateralDeltoid", "LateralRaise", "LatissimusDorsi", "PectoralisMajor", "Pectorals", "PosteriorDeltoid", "Quadriceps",
        "RearDelt", "RearShoulders", "RectusFemoris", "Rhomboids", "RomanianDeadlift", "Shoulders", "SideShoulders", "Soleus",
        "SquatPattern", "Trapezius", "Triceps", "TricepsBrachii", "UpperBack", "VastusLateralis", "VastusMedialis",
        "VerticalPull", "VerticalPush"
    };

    private static StrengthPlanPreviewResponseV020 OneDay() => new("synthetic", "1", "1", "Feasible", 1,
        [new StrengthPlanPreviewSessionV020("synthetic", "1", 0, 29.085m, [], [], new Dictionary<string, string>(), DayOfWeek.Monday)],
        [], [], StoredCodes, RequiresReducedVolumeAcknowledgment: true)
    {
        WeeklyCoverage = Coverage(
            new RegionCoverageV020("GluteusMaximus", 4m, 0m, 1, "FewerThanTwoDeliveredOccurrences"),
            new RegionCoverageV020("Chest", 1m, 0m, 0, "FewerThanTwoDeliveredOccurrences"),
            new RegionCoverageV020("RearDelts", 0m, 0m, 0, "FewerThanTwoDeliveredOccurrences"),
            new RegionCoverageV020("Calves", 0m, 0m, 0, "FewerThanTwoDeliveredOccurrences"),
            new RegionCoverageV020("HipAbductors", 0m, 0m, 0, null))
    };

    private static WeeklyCoverageV020 Coverage(params RegionCoverageV020[] regions) => new(1, 6, regions, 0, "2.1.0", "MC-CATALOG-V2.0");

    private static string SourceRoot([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "src"));

    [GeneratedRegex("\"([A-Z][A-Za-z0-9]{5,}(?:[_:][^\" ]*)?)\"")]
    private static partial Regex CodeLiteral();
}
