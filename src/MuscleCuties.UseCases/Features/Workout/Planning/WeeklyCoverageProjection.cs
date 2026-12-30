using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.UseCases.Features.Workout.Planning;

/// <summary>Single projection owner for the delivered strength ledger, shared by saved and Ready previews.</summary>
internal static class WeeklyCoverageProjection
{
    public static IReadOnlyDictionary<int, ExerciseCatalogItemV2> CatalogById(StrengthPlanPreviewSourceV020 source) =>
        WorkoutGenerationV2Service.MapCatalog(source)
            .GroupBy(item => item.ExerciseId).ToDictionary(group => group.Key, group => group.First());

    public static (TrainingExperienceLevel Experience, TrainingFocus Focus) Context(
        StrengthPlanPreviewSourceV020 source) =>
        (WorkoutExperiencePromotionRule.Resolve(
            source.ProfileTrainingExperience ?? TrainingExperienceLevel.Beginner,
            source.DistinctCompletedWorkoutDays),
         source.GluteFocus ? TrainingFocus.GluteSpecialization : TrainingFocus.Balanced);

    public static WeeklyCoverageV020 Project(MuscleAccountingSummaryV2 summary, string policyVersion,
        string catalogVersion)
    {
        var regions = summary.Muscles.Select(entry => new RegionCoverageV020(
            entry.Muscle.ToString(), entry.DirectSets, entry.IndirectSets, entry.MeaningfulDirectDays,
            entry.ExposureShortfall is { } shortfall ? shortfall.ToString() :
                summary.UnattributedPhysicalWorkingSets > 0 && entry.DirectSets == 0m
                    ? "MissingReviewedAttribution" :
                entry.MeetsTargetVolume ? null : "BelowVolumeTarget")).ToArray();
        return new WeeklyCoverageV020(summary.StrengthOccurrences, summary.TotalPhysicalWorkingSets,
            regions, summary.UnattributedPhysicalWorkingSets, policyVersion, catalogVersion);
    }
}
