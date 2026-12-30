using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using static MuscleCuties.Core.Domain.Workout.Planning.V2.MuscleGroupV2;

namespace MuscleCuties.Core.Tests.V2;

public class DeliveredWeeklyLedgerTests
{
    private static readonly DateOnly Monday = new(2026, 1, 5);
    private static readonly ExerciseCatalogItemV2 Row = new(1, "Row", MovementPattern.HorizontalPull,
        [ExerciseMuscleContributionV2.Indirect(Back), ExerciseMuscleContributionV2.Direct(Back),
         ExerciseMuscleContributionV2.Direct(Back), ExerciseMuscleContributionV2.Indirect(Biceps),
         ExerciseMuscleContributionV2.Indirect(Biceps, .25m), ExerciseMuscleContributionV2.Indirect(Triceps, 0)],
        new HashSet<ExerciseEquipmentKind>(), new HashSet<TrainingExperienceLevel>(), InjuryFlag.None,
        IsCompound: true, IsUnilateral: true, IsBodyweightOnly: false, SetupMinutes: 0,
        SecondsPerRep: 3, MinimumLoadIncrementKg: null);
    private static readonly PlannedExercisePrescriptionV2 Work = new(0, 1, "Row", MovementPattern.HorizontalPull,
        true, 3, 2, 8, 12, 3, 90, SessionLoadStatusV2.CalibrationRequired, null, 5, null, "Selected");
    private static MuscleAccountingSummaryV2 Ledger(params DeliveredStrengthOccurrenceV2[] slots) =>
        MuscleAccountingRuleV2.EvaluateDelivered(slots, new Dictionary<int,ExerciseCatalogItemV2> { [1] = Row },
            TrainingExperienceLevel.Beginner, TrainingFocus.Balanced);

    [Fact]
    public void TwoWorkingSetsAreNotWarmupsSidesOrMultipleCreditsForTheSameMuscle()
    {
        var session = new PlannedSessionV2(0, Monday.DayOfWeek, Monday, WorkoutActivityType.GeneralStrength,
            SplitKindV2.FullBody, 5, 30, 2, [Work],
            new(WorkoutActivityType.Walking, 20, CardioIntensityBandV2.Light, 2, 3));
        var result = MuscleAccountingRuleV2.Evaluate([session,
            session with { Activity = WorkoutActivityType.Walking, LocalDate = Monday.AddDays(1) }],
            new Dictionary<int, ExerciseCatalogItemV2> { [1] = Row }, TrainingExperienceLevel.Beginner,
            TrainingFocus.Balanced);
        Assert.Equal(2, result.TotalPhysicalWorkingSets);
        Assert.Equal(1, result.StrengthOccurrences);
        var back = result.Muscles.Single(x => x.Muscle == Back);
        Assert.Equal((2m, 0m, 1), (back.DirectSets, back.IndirectSets, back.MeaningfulDirectDays));
        Assert.Equal(ExposureShortfallV2.FewerThanTwoDeliveredOccurrences, back.ExposureShortfall);
        var biceps = result.Muscles.Single(x => x.Muscle == Biceps);
        Assert.Equal((0m, 1m, 0), (biceps.DirectSets, biceps.IndirectSets, biceps.MeaningfulDirectDays));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DistinctDatesOrUndatedPositionsCombineBeforeApplyingThreshold(bool undated)
    {
        var first = new WeeklyCalendarSlotV2(undated ? null : Monday, 0);
        var same = undated ? first : first with { SplitPosition = 1 };
        var second = new WeeklyCalendarSlotV2(undated ? null : Monday.AddDays(2), 1);
        var result = Ledger(new(first,[Work with { WorkingSets = 1 }]), new(same,[Work with { WorkingSets = 1 }]),
            new(second,[Work]), new(new(null, 2), [Work with { WorkingSets = 0 }]));
        var back = result.Muscles.Single(x => x.Muscle == Back);
        Assert.Equal((4, 2, 2), (result.TotalPhysicalWorkingSets, result.StrengthOccurrences, back.MeaningfulDirectDays));
        Assert.Null(back.ExposureShortfall);
        Assert.Equal(ExposureShortfallV2.InsufficientDeliveredDirectWork,
            result.Muscles.Single(x => x.Muscle == Biceps).ExposureShortfall);
    }

    [Fact]
    public void MissingCatalogEvidenceDoesNotEraseWorkingSetsOrProveMuscleCredit()
    {
        var unknown = Work with { ExerciseId = 99 };
        var result = Ledger(new(new(null,0),[unknown]),new(new(null,1),[unknown]));
        Assert.Equal((4, 4, 2), (result.TotalPhysicalWorkingSets, result.UnattributedPhysicalWorkingSets,
            result.StrengthOccurrences));
        Assert.All(result.Muscles, x => Assert.Equal((0m, 0m), (x.DirectSets, x.IndirectSets)));
        Assert.Equal(ExposureShortfallV2.MissingReviewedAttribution,
            result.Muscles.Single(x => x.Muscle == Back).ExposureShortfall);
    }

    [Fact]
    public void SourceAdapterDoesNotPromoteNamesOrPatternFallbackToReviewedCredits()
    {
        var source = Gate60V2GenerationTests.BuildCatalogSource(Equipment.FullGym, gluteFocus: false) with
        { MuscleContributionsByExerciseId = null, AvailableWeekdays = new HashSet<DayOfWeek> { DayOfWeek.Monday } };
        var request = new StrengthPlanPreviewRequestV020(WorkoutActivityDto.GeneralStrength, Monday, null,
            WarmupMinutes: 5, CooldownMinutes: 5);
        var summary = WorkoutGenerationV2Service.GenerateFromPreviewSource(request, source).CoverageSummary;
        Assert.NotNull(summary);
        Assert.True(summary.TotalPhysicalWorkingSets > 0);
        Assert.Equal(summary.TotalPhysicalWorkingSets, summary.UnattributedPhysicalWorkingSets);
        Assert.All(summary.Muscles, x => Assert.Equal(0m, x.DirectSets + x.IndirectSets));
    }
}
