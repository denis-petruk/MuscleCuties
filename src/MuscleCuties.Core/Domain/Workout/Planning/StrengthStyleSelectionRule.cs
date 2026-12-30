using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Core.Models.Enums.Users;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>How one strength style scores against her answers.</summary>
public sealed record StrengthStyleEvaluation(
    WorkoutActivityType Activity,
    bool IsFeasible,
    bool IsUnreduced,
    int OriginalPlannedWorkingSets,
    int ActualWorkingSets,
    decimal RetentionRatio,
    StrengthPlanPreviewResult PreviewResult);

/// <summary>The style the answers select, with the runner-up kept so the offer can explain itself.</summary>
public sealed record StrengthStyleSelectionResult(
    WorkoutActivityType? ChosenStyle,
    IReadOnlyList<WorkoutActivityType> FittingUnreducedStyles,
    IReadOnlyList<WorkoutActivityType> FittingReducedStyles,
    IReadOnlyList<StrengthStyleEvaluation> Evaluations,
    bool RequiresReducedVolumeAcknowledgment,
    string? LimitationCode = null);

/// <summary>
/// Evaluates selected strength styles according to Product Decision 3:
/// - Evaluates all selected strength styles.
/// - Prefers an unreduced safe fit; identifies multiple fitting styles without requiring a style interview.
/// - If none fits unreduced, evaluates safe reduced-volume options within selected styles,
///   preferring the option retaining highest proportion of original planned working sets,
///   breaking ties by lower demand: General Strength -> High Volume Strength -> High Intensity Strength.
/// - Prohibits switching to an unselected style as an implicit fallback.
/// </summary>
public static class StrengthStyleSelectionRule
{
    public const string NoStrengthStyleSelectedCode = "NoStrengthStyleSelected";
    public const string NoSafeStrengthStyleFitCode = "NoSafeStrengthStyleFit";
    public const string MultipleFittingStylesIdentifiedCode = "MultipleFittingStylesIdentified";

    public const int GeneralStrengthDemandRank = 1;
    public const int HighVolumeDemandRank = 2;
    public const int HighIntensityDemandRank = 3;

    public const decimal FullRetentionRatio = 1.0m;
    public const decimal ZeroRetentionRatio = 0.0m;
    public const int ZeroWorkingSets = 0;

    /// <summary>True when the activity is a strength style.</summary>
    public static bool IsStrengthStyle(WorkoutActivityType activity) => activity is
        WorkoutActivityType.GeneralStrength or
        WorkoutActivityType.HighVolumeStrength or
        WorkoutActivityType.StrengthHighIntensity;

    /// <summary>How demanding the strength style is.</summary>
    public static int GetDemandRank(WorkoutActivityType activity) => activity switch
    {
        WorkoutActivityType.GeneralStrength => GeneralStrengthDemandRank,
        WorkoutActivityType.HighVolumeStrength => HighVolumeDemandRank,
        WorkoutActivityType.StrengthHighIntensity => HighIntensityDemandRank,
        _ => int.MaxValue
    };

    /// <summary>Chooses the strength style for the profile's experience and preferences.</summary>
    public static StrengthStyleSelectionResult Select(
        StrengthPlanPreviewChoices? choices,
        StrengthPlanPreviewData? data,
        bool isReturningAfterDetraining = false)
    {
        if (choices is null || data is null)
        {
            return new StrengthStyleSelectionResult(
                ChosenStyle: null,
                FittingUnreducedStyles: Array.Empty<WorkoutActivityType>(),
                FittingReducedStyles: Array.Empty<WorkoutActivityType>(),
                Evaluations: Array.Empty<StrengthStyleEvaluation>(),
                RequiresReducedVolumeAcknowledgment: false,
                LimitationCode: StrengthPlanPreviewRule.InvalidInputCode);
        }

        // Selected strength styles: strictly from data.SelectedActivities (or choices.Activity if selected).
        // Never evaluate or fall back to an unselected style.
        var selectedStyles = (data.SelectedActivities ?? new HashSet<WorkoutActivityType>())
            .Where(style => IsStrengthStyle(style) && data.RestrictedActivities?.Contains(style) != true)
            .Distinct()
            .ToArray();

        if (selectedStyles.Length == 0)
        {
            return new StrengthStyleSelectionResult(
                ChosenStyle: null,
                FittingUnreducedStyles: Array.Empty<WorkoutActivityType>(),
                FittingReducedStyles: Array.Empty<WorkoutActivityType>(),
                Evaluations: Array.Empty<StrengthStyleEvaluation>(),
                RequiresReducedVolumeAcknowledgment: false,
                LimitationCode: NoStrengthStyleSelectedCode);
        }

        var evaluations = new List<StrengthStyleEvaluation>(selectedStyles.Length);

        foreach (var style in selectedStyles)
        {
            var styleChoices = choices with { Activity = style };
            var previewResult = StrengthPlanPreviewRule.EvaluateDirect(styleChoices, data);

            var isFeasible = previewResult.Status == StrengthPlanPreviewStatus.Feasible &&
                             previewResult.LimitationCodes.Count == 0;

            var hasOriginalSets = previewResult.OriginalPlannedWorkingSets.HasValue ||
                                  (previewResult.Sessions.Count > 0 &&
                                   previewResult.Sessions.All(session => session.OriginalPlannedWorkingSets.HasValue));
            var originalSets = previewResult.OriginalPlannedWorkingSets ??
                               (hasOriginalSets ? previewResult.Sessions.Sum(session => session.OriginalPlannedWorkingSets!.Value)
                                   : ZeroWorkingSets);

            var actualSets = previewResult.ActualWorkingSets ??
                             previewResult.Sessions.Sum(session => session.ActualWorkingSets ??
                                 session.Slots.Where(s => s.ExerciseId.HasValue).Sum(s => s.Sets.GetValueOrDefault()));

            var retentionRatio = originalSets > ZeroWorkingSets
                ? Math.Clamp((decimal)actualSets / originalSets, ZeroRetentionRatio, FullRetentionRatio)
                : ZeroRetentionRatio;

            var isUnreduced = isFeasible && hasOriginalSets && originalSets > ZeroWorkingSets &&
                              !previewResult.RequiresReducedVolumeAcknowledgment &&
                              actualSets >= originalSets;

            evaluations.Add(new StrengthStyleEvaluation(
                Activity: style,
                IsFeasible: isFeasible,
                IsUnreduced: isUnreduced,
                OriginalPlannedWorkingSets: originalSets,
                ActualWorkingSets: actualSets,
                RetentionRatio: retentionRatio,
                PreviewResult: previewResult));
        }

        var unreducedFits = evaluations.Where(e => e.IsUnreduced).ToArray();
        if (unreducedFits.Length > 0)
        {
            var fittingUnreducedStyles = unreducedFits.Select(e => e.Activity).ToArray();
            // Volume is a goal preference only for an already selected, fitting style with
            // recent established experience in that style. Otherwise prefer the gentler fit.
            var preferVolume = !isReturningAfterDetraining && data.Goal == UserGoal.MuscleTone &&
                data.ProfileTrainingExperience is TrainingExperienceLevel.Intermediate or TrainingExperienceLevel.Advanced &&
                ActivityExperienceRule.Classify(nameof(WorkoutActivityType.HighVolumeStrength),
                    choices.ActivityHistory, choices.LocalDate).Experience == ActivityExperience.Established;
            var chosen = fittingUnreducedStyles.OrderByDescending(style =>
                preferVolume && style == WorkoutActivityType.HighVolumeStrength).ThenBy(GetDemandRank).First();

            return new StrengthStyleSelectionResult(
                ChosenStyle: chosen,
                FittingUnreducedStyles: fittingUnreducedStyles,
                FittingReducedStyles: Array.Empty<WorkoutActivityType>(),
                Evaluations: evaluations,
                RequiresReducedVolumeAcknowledgment: false,
                LimitationCode: null);
        }

        // None fits unreduced: evaluate safe reduced-volume options within selected styles.
        var reducedFits = evaluations
            .Where(e => e.IsFeasible && e.OriginalPlannedWorkingSets > ZeroWorkingSets &&
                        e.PreviewResult.RequiresReducedVolumeAcknowledgment)
            .ToArray();

        if (reducedFits.Length > 0)
        {
            var bestReduced = reducedFits
                .OrderByDescending(e => e.RetentionRatio)
                .ThenBy(e => GetDemandRank(e.Activity))
                .First();

            var fittingReducedStyles = reducedFits.Select(e => e.Activity).ToArray();

            return new StrengthStyleSelectionResult(
                ChosenStyle: bestReduced.Activity,
                FittingUnreducedStyles: Array.Empty<WorkoutActivityType>(),
                FittingReducedStyles: fittingReducedStyles,
                Evaluations: evaluations,
                RequiresReducedVolumeAcknowledgment: true,
                LimitationCode: null);
        }

        // None fit even with reduced volume
        return new StrengthStyleSelectionResult(
            ChosenStyle: null,
            FittingUnreducedStyles: Array.Empty<WorkoutActivityType>(),
            FittingReducedStyles: Array.Empty<WorkoutActivityType>(),
            Evaluations: evaluations,
            RequiresReducedVolumeAcknowledgment: false,
            LimitationCode: NoSafeStrengthStyleFitCode);
    }
}
