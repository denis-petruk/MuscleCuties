using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Domain.Workout.Planning;

/// <summary>Verified catalog identity and import evidence are prerequisites, not a substitute for individual eligibility.</summary>
public static class ReadyWorkoutEligibility
{
    private static readonly InjuryFlag KnownSites = Enum.GetValues<InjuryFlag>().Aggregate(InjuryFlag.None, (a, b) => a | b);

    internal static ReadyInputFailure? RestrictionFailure(ReadyWorkoutFacts facts, ReadyWorkoutEvidence evidence)
    {
        static bool UnknownSite(InjuryFlag site) => (site & ~KnownSites) != InjuryFlag.None;
        if (UnknownSite(facts.ActiveInjuries) || facts.BlockedPatterns.Any(p => !Enum.IsDefined(p)) ||
            facts.BlockedDemands.Any(t => !Enum.IsDefined(t)) ||
            evidence.Injuries.Any(i => i.Site == InjuryFlag.None || UnknownSite(i.Site)) ||
            facts.Pain.Any(p => !p.IsResolved && (p.ExerciseId is <= 0 || UnknownSite(p.SiteFlag) ||
                p.BlockedPattern is { } pattern && !Enum.IsDefined(pattern))))
            return new(ReadyFailureKind.InvalidData, "RestrictionInvalid");
        // Pain without a named site does not stop the day: the plan keeps every exercise and the user picks the area.
        return null;
    }

    internal static ExerciseEligibilityContext Context(ReadyWorkoutIntent intent, ReadyWorkoutEvidence evidence,
        ReadyWorkoutFacts facts, ActivityExperience experience, IReadOnlySet<ExerciseEquipmentKind> equipment)
    {
        var excluded = new HashSet<int>(facts.RestrictedExerciseIds);
        if (intent.ExcludedExerciseIds is not null) excluded.UnionWith(intent.ExcludedExerciseIds);
        if (evidence.Profile.ExcludedExerciseIds.Value is { } saved) excluded.UnionWith(saved);
        var patterns = facts.BlockedPatterns.ToHashSet();
        var sites = facts.ActiveInjuries;
        foreach (var item in facts.Pain.Where(p => !p.IsResolved))
        {
            if (item.ExerciseId is { } id) excluded.Add(id);
            if (item.BlockedPattern is { } pattern) patterns.Add(pattern);
            sites |= item.SiteFlag;
        }
        sites |= RestrictedSites(evidence.Injuries, evidence.Safety.AccountDate);
        return new(equipment, experience, excluded, patterns, facts.BlockedDemands,
            facts.HasUnmappedBodyZoneLimitation, sites, AcknowledgedSubstitutionPairKeys: facts.AcknowledgedSubstitutionPairs);
    }

    /// <summary>The areas of the injuries that still count. A cleared injury restricts nothing, also when a professional
    /// once advised to avoid the movement: that advice belongs to the injury and ends with it.</summary>
    public static InjuryFlag RestrictedSites(IEnumerable<ReadyInjuryEvidence> injuries, DateOnly? accountDate) =>
        injuries.Where(injury => WorkoutInjuryClearanceRule.RequiresConservativeRestriction(
                injury.Clearance == ReadyFieldState.Present, injury.ClaimedClearance, accountDate))
            .Aggregate(InjuryFlag.None, (sites, injury) => sites | injury.Site);

    public static ExerciseSelectionResult Filter(IReadOnlyList<StrengthExerciseCatalogEntry> catalog,
        ReadyResolvedInputs inputs, ReadyWorkoutEvidence evidence)
    {
        var eligibleForFilter = new List<ReviewedExerciseCandidate>();
        var missing = new List<ExerciseEligibilityDecision>();
        foreach (var group in catalog.GroupBy(e => e.Candidate.ExerciseId))
        {
            // Neither duplicate can be attributed to this id unambiguously.
            foreach (var entry in group)
            {
                if (group.Count() == 1 && Reviewed(entry, evidence) is { } candidate)
                    eligibleForFilter.Add(candidate);
                else missing.Add(Unverified(entry.Candidate));
            }
        }
        var checkedRows = ExerciseEligibilityRule.Filter(eligibleForFilter, inputs.Eligibility);
        if (missing.Count == 0) return checkedRows;
        var decisions = missing.Concat(checkedRows.Decisions.Where(x => x.Candidate is not null))
            .OrderBy(d => d.Candidate!.ExerciseId).ThenBy(d => d.Candidate!.CatalogVersion, StringComparer.Ordinal).ToArray();
        return checkedRows with { Decisions = decisions };
    }

    public static ExerciseEligibilityDecision Substitute(IReadOnlyList<StrengthExerciseCatalogEntry> catalog, int originalId, int replacementId,
        ReadyResolvedInputs inputs, ReadyWorkoutEvidence evidence)
    {
        ReviewedExerciseCandidate? UniqueReviewed(int id)
        {
            var matches = catalog.Where(entry => entry.Candidate.ExerciseId == id).Take(2).ToArray();
            return matches.Length == 1 ? Reviewed(matches[0], evidence) : null;
        }
        var from = UniqueReviewed(originalId);
        var to = UniqueReviewed(replacementId);
        if (from is null || to is null || originalId == replacementId) return Unverified(to);
        return ExerciseEligibilityRule.EvaluateSubstitution(from, to, inputs.Eligibility);
    }

    private static ReviewedExerciseCandidate? Reviewed(StrengthExerciseCatalogEntry entry, ReadyWorkoutEvidence e)
    {
        var row = entry.Candidate;
        return entry.MetadataGaps is { Count: 0 } && row.ReviewEvidencePresent && e.MatchedReviewExerciseIds.Contains(row.ExerciseId) &&
            e.ReviewedExerciseConditions.TryGetValue(row.ExerciseId, out var conditions) && !string.IsNullOrWhiteSpace(conditions)
            ? row with { ReviewConditions = conditions } : null;
    }

    private static ExerciseEligibilityDecision Unverified(ReviewedExerciseCandidate? c) =>
        new(c, ExerciseEligibilityStatus.Blocked, [ExerciseEligibilityReason.UnreviewedCatalogMetadata]);
}
