using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout.Planning.V2;

/// <summary>Plan-level weights for the seven selection components; the total is their weighted sum over 100.</summary>
public sealed record ExerciseSelectionWeightsV2(
    decimal GoalFit = 25m,
    decimal Stimulus = 20m,
    decimal IndividualFit = 15m,
    decimal CompletionLikelihood = 15m,
    decimal Continuity = 10m,
    decimal Recovery = 10m,
    decimal Variety = 5m)
{
    public static ExerciseSelectionWeightsV2 Default { get; } = new();
}

/// <summary>Fixed evidence and already-used context for one deterministic selection decision.</summary>
public sealed record ExerciseSelectionContextV2(
    UserGoal Goal,
    TrainingFocus Focus,
    TrainingExperienceLevel EffectiveExperience,
    IReadOnlyDictionary<MuscleGroupV2, WeeklyDemandPreference> WeeklyDemandByRegion,
    IReadOnlySet<int> FamiliarExerciseIds,
    IReadOnlySet<int> PriorWeekExerciseIds,
    IReadOnlySet<int> ExistingAcceptedExerciseIds,
    IReadOnlyList<ObservedSetRecordV2> PriorObservedSets,
    IReadOnlySet<int> UsedExerciseIdsThisSession,
    IReadOnlySet<ExerciseVarietyTag> UsedVarietyTagsThisWeek,
    int RemainingSessionMinutes);

/// <summary>Seven 0-100 components and their weighted total; missing evidence scores the neutral 50.</summary>
public sealed record ExerciseSelectionScoreV2(
    decimal Total,
    decimal GoalFit,
    decimal Stimulus,
    decimal IndividualFit,
    decimal CompletionLikelihood,
    decimal Continuity,
    decimal Recovery,
    decimal Variety);

/// <summary>One ordered candidate with its score and concise selection reason.</summary>
public sealed record ExerciseSelectionCandidateV2(
    ExerciseCatalogItemV2 Exercise,
    ExerciseSelectionScoreV2 Score,
    string ReasonCode);

/// <summary>
/// Ranks eligible exercises with reviewed catalog metadata only. Catalog order and IDs never
/// inform a score; IDs only break exact score ties. No station or separate stability field is
/// reviewed, so setup minutes, unilateral time and lateral/hip patterns carry the space cost.
/// </summary>
public static class ExerciseSelectionRankingV2
{
    public const string GoalFitMatchCode = "GoalFitMatch";
    public const string MarginalStimulusCode = "MarginalStimulus";
    public const string IndividualFitReviewedCode = "IndividualFitReviewed";
    public const string CompletionLikelihoodFitCode = "CompletionLikelihoodFit";
    public const string ContinuityActivePlanCode = "ContinuityActivePlan";
    public const string ContinuityPriorWeekCode = "ContinuityPriorWeek";
    public const string RecoveryRecentLoadBalancedCode = "RecoveryRecentLoadBalanced";
    public const string VarietyWithinWeekDistinctCode = "VarietyWithinWeekDistinct";
    public const string StableCatalogExerciseIdTieBreakCode = "StableCatalogExerciseIdTieBreak";

    private const decimal Neutral = 50m;

    /// <summary>Returns candidates in total-descending order, then stable ID and review version.</summary>
    public static IReadOnlyList<ExerciseSelectionCandidateV2> Rank(
        IReadOnlyList<ExerciseCatalogItemV2> candidates,
        ExerciseSelectionContextV2 context,
        ExerciseSelectionWeightsV2? weights = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(context);
        var applied = weights ?? ExerciseSelectionWeightsV2.Default;

        var scored = new List<(ExerciseCatalogItemV2 Exercise, ExerciseSelectionScoreV2 Score, string Reason)>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var score = Score(candidate, context, applied);
            var reason = ReasonFor(candidate, score, context, applied);
            scored.Add((candidate, score, reason));
        }

        var ordered = scored
            .OrderByDescending(row => row.Score.Total)
            .ThenBy(row => row.Exercise.ExerciseId)
            .ThenBy(row => row.Exercise.ReviewVersion, StringComparer.Ordinal)
            .ToList();

        // An exact total tie is decided only by the stable identity, never by input order.
        foreach (var group in ordered.GroupBy(row => row.Score.Total).Where(group => group.Count() > 1))
        {
            var tied = group.Select(row => (row.Exercise, row.Score, Reason: StableCatalogExerciseIdTieBreakCode)).ToList();
            foreach (var row in tied)
            {
                var index = ordered.FindIndex(existing => existing.Exercise.ExerciseId == row.Exercise.ExerciseId &&
                    string.Equals(existing.Exercise.ReviewVersion, row.Exercise.ReviewVersion, StringComparison.Ordinal));
                if (index >= 0) ordered[index] = row;
            }
        }

        return ordered
            .Select(row => new ExerciseSelectionCandidateV2(row.Exercise, row.Score, row.Reason))
            .ToArray();
    }

    private static ExerciseSelectionScoreV2 Score(
        ExerciseCatalogItemV2 item,
        ExerciseSelectionContextV2 context,
        ExerciseSelectionWeightsV2 weights)
    {
        var goalFit = ScoreGoalFit(item, context);
        var stimulus = ScoreStimulus(item, context);
        var individualFit = ScoreIndividualFit(item, context);
        var completion = ScoreCompletionLikelihood(item, context);
        var continuity = ScoreContinuity(item, context);
        var recovery = ScoreRecovery(item, context);
        var variety = ScoreVariety(item, context);
        var total = (goalFit * weights.GoalFit + stimulus * weights.Stimulus +
            individualFit * weights.IndividualFit + completion * weights.CompletionLikelihood +
            continuity * weights.Continuity + recovery * weights.Recovery +
            variety * weights.Variety) / 100m;
        return new ExerciseSelectionScoreV2(total, goalFit, stimulus, individualFit,
            completion, continuity, recovery, variety);
    }

    private static decimal ScoreGoalFit(ExerciseCatalogItemV2 item, ExerciseSelectionContextV2 context)
    {
        if (!item.HasReviewedMuscleContributions) return Neutral;
        var direct = item.MuscleContributions
            .Where(contribution => contribution.Kind == MuscleContributionKind.Direct &&
                contribution.CreditPerWorkingSet > 0m)
            .ToArray();
        if (direct.Length == 0) return Neutral;

        var weighted = 0m;
        foreach (var contribution in direct)
        {
            var goalMuscle = IsGoalMuscle(contribution.Muscle, context.Goal, context.Focus);
            weighted += contribution.CreditPerWorkingSet * (goalMuscle ? 2m : 1m);
            if (context.WeeklyDemandByRegion.TryGetValue(contribution.Muscle, out var demand) &&
                demand.PreferredDirectSets is int preferred && demand.SuccessfulSetsInWindow < preferred)
                weighted += 0.25m;
        }
        return Clamp(Neutral + weighted * 15m);
    }

    private static decimal ScoreStimulus(ExerciseCatalogItemV2 item, ExerciseSelectionContextV2 context)
    {
        if (!item.HasReviewedMuscleContributions) return Neutral;
        var credited = item.MuscleContributions.Where(contribution => contribution.CreditPerWorkingSet > 0m).ToArray();
        if (credited.Length == 0) return Neutral;

        var direct = credited.Where(contribution => contribution.Kind == MuscleContributionKind.Direct)
            .Sum(contribution => contribution.CreditPerWorkingSet);
        var indirect = credited.Where(contribution => contribution.Kind == MuscleContributionKind.Indirect)
            .Sum(contribution => contribution.CreditPerWorkingSet);
        var baseScore = Neutral + direct * 22m + indirect * 8m +
            (item.IsCompound ? 14m : 0m);
        // Repeating a movement already chosen earlier in the week adds less marginal stimulus.
        if (context.UsedExerciseIdsThisSession.Contains(item.ExerciseId)) baseScore -= 60m;

        var recent = RecentWorkingSets(context.PriorObservedSets);
        if (recent.Length > 0 && credited.Any(contribution => contribution.Kind == MuscleContributionKind.Direct))
        {
            var sameExercise = recent.Count(set => set.ExerciseId == item.ExerciseId);
            baseScore -= Math.Min(20m, sameExercise * 2m);
        }
        return Clamp(baseScore);
    }

    private static decimal ScoreIndividualFit(ExerciseCatalogItemV2 item, ExerciseSelectionContextV2 context)
    {
        var hasHistory = context.FamiliarExerciseIds.Count > 0 || context.PriorObservedSets.Count > 0;
        if (!hasHistory) return Neutral;

        var familiar = context.FamiliarExerciseIds.Contains(item.ExerciseId) ||
            context.PriorObservedSets.Any(set => set.ExerciseId == item.ExerciseId &&
                set.SetKind == SetKindV2.Working && set.RepsCompleted > 0 &&
                set.TechniqueAcceptable && !set.IsDeloadSession);
        var score = familiar ? 75m : 45m;
        var observed = context.PriorObservedSets.Count(set => set.ExerciseId == item.ExerciseId &&
            set.SetKind == SetKindV2.Working && set.RepsCompleted > 0 &&
            set.TechniqueAcceptable && !set.IsDeloadSession);
        score += Math.Min(15m, observed * 3m);
        if (item.SupportedExperiences.Count > 0 &&
            item.SupportedExperiences.Contains(context.EffectiveExperience)) score += 5m;
        if (item.SupportedExperiences.Count > 0 &&
            !item.SupportedExperiences.Contains(context.EffectiveExperience)) score = Math.Min(score, 20m);
        return Clamp(score);
    }

    private static decimal ScoreCompletionLikelihood(ExerciseCatalogItemV2 item, ExerciseSelectionContextV2 context)
    {
        if (context.RemainingSessionMinutes <= 0 || item.SetupMinutes < 0m) return Neutral;
        var cost = item.SetupMinutes + (item.IsUnilateral ? 1m : 0m) +
            (item.Pattern is MovementPattern.LateralRaise or MovementPattern.HipAbduction ? 0.5m : 0m);
        var score = cost > context.RemainingSessionMinutes ? 20m : Clamp(90m - cost * 8m, 30m, 90m);
        var observed = context.PriorObservedSets.Where(set => set.ExerciseId == item.ExerciseId &&
            set.SetKind == SetKindV2.Working).ToArray();
        if (observed.Length > 0)
        {
            var success = observed.Count(set => set.RepsCompleted > 0 && set.TechniqueAcceptable &&
                !set.IsDeloadSession) / (decimal)observed.Length;
            score += (success - 0.5m) * 20m;
        }
        return Clamp(score);
    }

    private static decimal ScoreContinuity(ExerciseCatalogItemV2 item, ExerciseSelectionContextV2 context)
    {
        var existing = context.ExistingAcceptedExerciseIds.Contains(item.ExerciseId);
        var prior = context.PriorWeekExerciseIds.Contains(item.ExerciseId);
        if (existing) return prior ? 100m : 90m;
        return prior ? 70m : Neutral;
    }

    private static decimal ScoreRecovery(ExerciseCatalogItemV2 item, ExerciseSelectionContextV2 context)
    {
        var recent = RecentWorkingSets(context.PriorObservedSets);
        if (recent.Length == 0) return Neutral;
        if (item.MuscleContributions.All(contribution => contribution.Kind != MuscleContributionKind.Direct)) return Neutral;

        var sameExercise = recent.Count(set => set.ExerciseId == item.ExerciseId);
        var overreached = item.MuscleContributions
            .Where(contribution => contribution.CreditPerWorkingSet > 0m &&
                contribution.Kind == MuscleContributionKind.Direct)
            .Select(contribution => contribution.Muscle)
            .Distinct()
            .Count(muscle => context.WeeklyDemandByRegion.TryGetValue(muscle, out var demand) &&
                demand.StartingBand is { } band && demand.SuccessfulSetsInWindow >= band.MaximumSets);
        return Clamp(85m - sameExercise * 10m - overreached * 8m, 20m, 95m);
    }

    private static decimal ScoreVariety(ExerciseCatalogItemV2 item, ExerciseSelectionContextV2 context)
    {
        if (context.UsedExerciseIdsThisSession.Contains(item.ExerciseId)) return 20m;
        if (item.VarietyTag == ExerciseVarietyTag.None) return Neutral;
        if (context.UsedVarietyTagsThisWeek.Count == 0 && context.UsedExerciseIdsThisSession.Count == 0) return Neutral;
        return context.UsedVarietyTagsThisWeek.Contains(item.VarietyTag) ? 30m : 75m;
    }

    private static string ReasonFor(
        ExerciseCatalogItemV2 item,
        ExerciseSelectionScoreV2 score,
        ExerciseSelectionContextV2 context,
        ExerciseSelectionWeightsV2 weights)
    {
        var candidates = new (decimal Weight, decimal Component, string Code)[]
        {
            (weights.GoalFit, score.GoalFit, GoalFitMatchCode),
            (weights.Stimulus, score.Stimulus, MarginalStimulusCode),
            (weights.IndividualFit, score.IndividualFit, IndividualFitReviewedCode),
            (weights.CompletionLikelihood, score.CompletionLikelihood, CompletionLikelihoodFitCode),
            (weights.Continuity, score.Continuity,
                context.ExistingAcceptedExerciseIds.Contains(item.ExerciseId) ? ContinuityActivePlanCode :
                context.PriorWeekExerciseIds.Contains(item.ExerciseId) ? ContinuityPriorWeekCode :
                ContinuityActivePlanCode),
            (weights.Recovery, score.Recovery, RecoveryRecentLoadBalancedCode),
            (weights.Variety, score.Variety, VarietyWithinWeekDistinctCode)
        };
        var positive = candidates.Where(candidate => candidate.Component > Neutral).ToArray();
        if (positive.Length == 0) return StableCatalogExerciseIdTieBreakCode;
        var best = positive
            .Select((candidate, index) => (candidate, index))
            .OrderByDescending(pair => pair.candidate.Weight * (pair.candidate.Component - Neutral))
            .ThenBy(pair => pair.index)
            .First().candidate;
        return best.Code;
    }

    private static ObservedSetRecordV2[] RecentWorkingSets(IReadOnlyList<ObservedSetRecordV2> sets)
    {
        var working = sets.Where(set => set.SetKind == SetKindV2.Working && set.RepsCompleted > 0 &&
            !set.IsDeloadSession).ToArray();
        if (working.Length == 0) return [];
        var latest = working.Max(set => set.LocalDate);
        var earliest = latest.AddDays(-(WorkoutPolicyV2.RollingLoadWindowDays - 1));
        return working.Where(set => set.LocalDate >= earliest && set.LocalDate <= latest).ToArray();
    }

    private static bool IsGoalMuscle(MuscleGroupV2 muscle, UserGoal goal, TrainingFocus focus)
    {
        if (focus == TrainingFocus.GluteSpecialization &&
            muscle is MuscleGroupV2.GluteusMaximus or MuscleGroupV2.HipAbductors) return true;
        return goal switch
        {
            UserGoal.FatLoss => muscle is MuscleGroupV2.Quadriceps or MuscleGroupV2.Hamstrings or
                MuscleGroupV2.Back or MuscleGroupV2.Chest or MuscleGroupV2.GluteusMaximus,
            UserGoal.MuscleTone => muscle is MuscleGroupV2.GluteusMaximus or MuscleGroupV2.Quadriceps or
                MuscleGroupV2.Hamstrings or MuscleGroupV2.Back or MuscleGroupV2.LateralDelts or
                MuscleGroupV2.HipAbductors,
            UserGoal.Strength => muscle is MuscleGroupV2.GluteusMaximus or MuscleGroupV2.Quadriceps or
                MuscleGroupV2.Hamstrings or MuscleGroupV2.Back or MuscleGroupV2.Chest or
                MuscleGroupV2.AnteriorDelts,
            UserGoal.MaintainHealth => true,
            _ => false
        };
    }

    private static decimal Clamp(decimal value, decimal minimum = 0m, decimal maximum = 100m) =>
        Math.Clamp(value, minimum, maximum);
}
