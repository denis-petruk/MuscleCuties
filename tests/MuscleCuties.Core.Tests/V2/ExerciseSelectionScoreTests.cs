using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.Core.Tests.V2;

public sealed class ExerciseSelectionScoreTests
{
    private static readonly DateOnly Today = new(2026, 11, 16);
    private static readonly IReadOnlySet<TrainingExperienceLevel> AllExperiences = new HashSet<TrainingExperienceLevel>
    {
        TrainingExperienceLevel.Beginner,
        TrainingExperienceLevel.Intermediate,
        TrainingExperienceLevel.Advanced
    };
    private static readonly IReadOnlySet<ExerciseEquipmentKind> AllEquipment =
        Enum.GetValues<ExerciseEquipmentKind>().ToHashSet();

    [Fact]
    public void Permuting_catalog_order_preserves_ranking_scores_and_reason_codes()
    {
        var catalog = new List<ExerciseCatalogItemV2>
        {
            Item(1, MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus, compound: true),
            Item(2, MovementPattern.SquatPattern, MuscleGroupV2.Quadriceps, compound: true, setup: 3m),
            Item(3, MovementPattern.KneeFlexion, MuscleGroupV2.Hamstrings, compound: false, setup: 1m),
            Item(6, MovementPattern.HorizontalPush, MuscleGroupV2.Chest, compound: true,
                varietyTag: ExerciseVarietyTag.HorizontalChestPress)
        };
        var context = Context(familiar: [1], existing: [1], priorWeek: [1, 2], priorSets: [Set(1, 3)]);
        var expected = Signature(ExerciseSelectionRankingV2.Rank(catalog, context));

        var reversed = ExerciseSelectionRankingV2.Rank(catalog.AsEnumerable().Reverse().ToArray(), context);
        var rotated = ExerciseSelectionRankingV2.Rank([.. catalog.Skip(2), .. catalog.Take(2)], context);
        var shuffled = ExerciseSelectionRankingV2.Rank([catalog[2], catalog[0], catalog[3], catalog[1]], context);

        Assert.Equal(expected, Signature(reversed));
        Assert.Equal(expected, Signature(rotated));
        Assert.Equal(expected, Signature(shuffled));
    }

    [Fact]
    public void Exact_tie_resolves_to_lower_id_only()
    {
        var first = Item(5, MovementPattern.HorizontalPull, MuscleGroupV2.Back, compound: true);
        var second = Item(2, MovementPattern.HorizontalPull, MuscleGroupV2.Back, compound: true);
        var context = Context();

        var ranked = ExerciseSelectionRankingV2.Rank([first, second], context);

        Assert.Equal([2, 5], ranked.Select(row => row.Exercise.ExerciseId).ToArray());
        Assert.Equal(ranked[0].Score, ranked[1].Score);
        Assert.All(ranked, row => Assert.Equal(
            ExerciseSelectionRankingV2.StableCatalogExerciseIdTieBreakCode, row.ReasonCode));
    }

    [Fact]
    public void Changing_ids_alone_cannot_displace_a_clearly_superior_candidate()
    {
        var strong = Item(100, MovementPattern.SquatPattern, MuscleGroupV2.Quadriceps,
            extraDirect: [MuscleGroupV2.GluteusMaximus, MuscleGroupV2.Hamstrings], compound: true);
        var weak = Item(1, MovementPattern.ElbowExtension, MuscleGroupV2.Triceps,
            compound: false, setup: 4m, isDirect: false);
        var context = Context(familiar: [100], existing: [100], priorSets: [Set(100, 4)]);

        var normal = ExerciseSelectionRankingV2.Rank([strong, weak], context);
        Assert.Equal(100, normal[0].Exercise.ExerciseId);

        var swappedIds = ExerciseSelectionRankingV2.Rank(
            [(strong with { ExerciseId = 1 }), (weak with { ExerciseId = 100 })], context);
        Assert.Equal(1, swappedIds[0].Exercise.ExerciseId);
        Assert.True(swappedIds[0].Score.Total > swappedIds[1].Score.Total);
    }

    [Fact]
    public void Excluded_high_scorer_always_loses_to_eligible_candidates()
    {
        var excludedHighScorer = Item(1, MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus,
            compound: true, review: CatalogReviewStatusV2.PendingOwnerReview);
        var excludedByUser = Item(2, MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus, compound: true);
        var eligible = Item(3, MovementPattern.KneeFlexion, MuscleGroupV2.Hamstrings, compound: false);
        var context = Context(familiar: [1, 2], existing: [1, 2], priorSets: [Set(1, 5), Set(2, 5)]);

        var safe = catalogEligible([excludedHighScorer, excludedByUser, eligible], context,
            excludedByUser: [2]);
        var ranked = ExerciseSelectionRankingV2.Rank(safe, context);

        Assert.Equal([3], ranked.Select(row => row.Exercise.ExerciseId).ToArray());
        Assert.DoesNotContain(ranked, row => row.Exercise.ExerciseId is 1 or 2);
    }

    [Fact]
    public void Weighted_ranking_keeps_eligibility_and_improves_goal_coverage_over_lexicographic_baseline()
    {
        var anchor = Item(1, MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus,
            compound: true, setup: 1m);
        var broaderGoal = Item(2, MovementPattern.Lunge, MuscleGroupV2.Quadriceps,
            extraDirect: [MuscleGroupV2.GluteusMaximus], compound: true, setup: 1m);
        var pending = Item(3, MovementPattern.SquatPattern, MuscleGroupV2.Quadriceps,
            extraDirect: [MuscleGroupV2.Hamstrings, MuscleGroupV2.GluteusMaximus],
            compound: true, review: CatalogReviewStatusV2.PendingOwnerReview);
        var context = Context(goal: UserGoal.MuscleTone, focus: TrainingFocus.Balanced,
            familiar: [1], existing: [1, 2], priorWeek: [1, 2]);
        var eligible = catalogEligible([anchor, broaderGoal, pending], context);
        var baseline = LexicographicBaseline(eligible, context);
        var ranked = ExerciseSelectionRankingV2.Rank(eligible, context);

        Assert.DoesNotContain(ranked, row => row.Exercise.ExerciseId == 3);
        Assert.Equal(2, ranked[0].Exercise.ExerciseId);
        Assert.NotEqual(baseline.ExerciseId, ranked[0].Exercise.ExerciseId);
        Assert.True(GoalDirectCredit(ranked[0].Exercise, context) >
            GoalDirectCredit(baseline, context));
        Assert.Contains(ranked[0].Exercise.ExerciseId, context.ExistingAcceptedExerciseIds);
    }

    [Fact]
    public void Beginner_and_competent_profiles_select_their_supported_movements_without_skill_escalation()
    {
        var beginnerOnly = Item(1, MovementPattern.SquatPattern, MuscleGroupV2.Quadriceps,
            compound: true, supported: [TrainingExperienceLevel.Beginner]);
        var advancedOnly = Item(2, MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus,
            compound: true, equipment: [ExerciseEquipmentKind.Barbell],
            supported: [TrainingExperienceLevel.Advanced]);
        var universal = Item(3, MovementPattern.KneeFlexion, MuscleGroupV2.Hamstrings, compound: false);

        var noviceContext = Context(experience: TrainingExperienceLevel.Beginner,
            familiar: [3], existing: [3], priorSets: [Set(3, 3)]);
        var noviceEligible = catalogEligible([beginnerOnly, advancedOnly, universal], noviceContext);
        var novice = ExerciseSelectionRankingV2.Rank(noviceEligible, noviceContext);

        Assert.DoesNotContain(novice, row => row.Exercise.ExerciseId == 2);
        Assert.Equal(3, novice[0].Exercise.ExerciseId);

        var competentContext = Context(experience: TrainingExperienceLevel.Advanced,
            familiar: [2], existing: [2], priorSets: [Set(2, 4)]);
        var competentEligible = catalogEligible([beginnerOnly, advancedOnly, universal], competentContext);
        var competent = ExerciseSelectionRankingV2.Rank(competentEligible, competentContext);

        Assert.DoesNotContain(competent, row => row.Exercise.ExerciseId == 1);
        Assert.Equal(2, competent[0].Exercise.ExerciseId);
    }

    [Fact]
    public void Successful_barbell_outranks_unfamiliar_machine_without_machine_or_cable_bonus()
    {
        var machine = Item(1, MovementPattern.HorizontalPush, MuscleGroupV2.Chest,
            compound: true, setup: 1m, equipment: [ExerciseEquipmentKind.Machine],
            varietyTag: ExerciseVarietyTag.HorizontalChestPress);
        var barbell = Item(2, MovementPattern.HorizontalPush, MuscleGroupV2.Chest,
            compound: true, setup: 1m, equipment: [ExerciseEquipmentKind.Barbell],
            varietyTag: ExerciseVarietyTag.HorizontalChestPress);
        var context = Context(goal: UserGoal.Strength, familiar: [2], existing: [2],
            priorSets: [Set(2, 4)]);

        var ranked = ExerciseSelectionRankingV2.Rank([machine, barbell], context);

        Assert.True(machine.PrefersMachineOrCable);
        Assert.False(barbell.PrefersMachineOrCable);
        Assert.Equal(2, ranked[0].Exercise.ExerciseId);
        Assert.Equal(ExerciseSelectionRankingV2.GoalFitMatchCode, ranked[0].ReasonCode);
        Assert.True(ranked[0].Score.IndividualFit > ranked[1].Score.IndividualFit);
    }

    [Fact]
    public void Bodyweight_only_catalog_and_single_remaining_movement_stay_selectable()
    {
        var pushup = Item(1, MovementPattern.HorizontalPush, MuscleGroupV2.Chest,
            compound: true, equipment: [ExerciseEquipmentKind.Bodyweight]);
        var squat = Item(2, MovementPattern.SquatPattern, MuscleGroupV2.Quadriceps,
            compound: true, equipment: [ExerciseEquipmentKind.Bodyweight], setup: 0m);
        var context = Context(familiar: [2], existing: [2], priorSets: [Set(2, 4)]);

        var ranked = ExerciseSelectionRankingV2.Rank([pushup, squat], context);
        Assert.Equal(2, ranked[0].Exercise.ExerciseId);
        Assert.All(ranked, row => Assert.Equal(
            new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight },
            row.Exercise.RequiredEquipment.ToHashSet()));

        var single = ExerciseSelectionRankingV2.Rank([pushup], context);
        Assert.Single(single);
        Assert.Equal(1, single[0].Exercise.ExerciseId);
        Assert.InRange(single[0].Score.Total, 0m, 100m);
    }

    [Fact]
    public void Repeated_evidence_keeps_anchor_and_first_week_has_no_novelty_penalty()
    {
        var anchor = Item(1, MovementPattern.HipThrust, MuscleGroupV2.GluteusMaximus,
            compound: true, varietyTag: ExerciseVarietyTag.HorizontalChestPress);
        var other = Item(2, MovementPattern.HorizontalPush, MuscleGroupV2.Chest,
            compound: true, varietyTag: ExerciseVarietyTag.HorizontalChestPress);

        var firstWeekContext = Context();
        var secondWeekContext = Context(
            familiar: [1], existing: [1], priorWeek: [1, 2], priorSets: [Set(1, 3)]);

        var firstWeek = ExerciseSelectionRankingV2.Rank([anchor, other], firstWeekContext);
        var secondWeek = ExerciseSelectionRankingV2.Rank([anchor, other], secondWeekContext);
        var repeated = ExerciseSelectionRankingV2.Rank([anchor, other], secondWeekContext);

        Assert.Equal(1, secondWeek[0].Exercise.ExerciseId);
        Assert.Equal(secondWeek.Select(row => row.Exercise.ExerciseId).ToArray(),
            repeated.Select(row => row.Exercise.ExerciseId).ToArray());
        Assert.Equal(50m, firstWeek.Single(row => row.Exercise.ExerciseId == 1).Score.Variety);
        Assert.Equal(50m, firstWeek.Single(row => row.Exercise.ExerciseId == 1).Score.Continuity);

        var usedTagContext = secondWeekContext with
        {
            UsedVarietyTagsThisWeek = new HashSet<ExerciseVarietyTag> { ExerciseVarietyTag.HorizontalChestPress }
        };
        var afterUse = ExerciseSelectionRankingV2.Rank([anchor, other], usedTagContext);
        Assert.Equal(30m, afterUse.Single(row => row.Exercise.ExerciseId == 1).Score.Variety);
        Assert.Equal(1, afterUse[0].Exercise.ExerciseId);
    }

    private static ExerciseCatalogItemV2 Item(
        int id,
        MovementPattern pattern,
        MuscleGroupV2 primary,
        MuscleGroupV2[]? extraDirect = null,
        MuscleGroupV2[]? extraIndirect = null,
        bool compound = true,
        bool unilateral = false,
        bool isDirect = true,
        decimal setup = 1m,
        ExerciseVarietyTag varietyTag = ExerciseVarietyTag.None,
        CatalogReviewStatusV2 review = CatalogReviewStatusV2.ApprovedWithConditions,
        IEnumerable<TrainingExperienceLevel>? supported = null,
        IEnumerable<ExerciseEquipmentKind>? equipment = null)
    {
        var equipmentSet = equipment is null ? AllEquipment : new HashSet<ExerciseEquipmentKind>(equipment);
        var supportedSet = supported is null ? AllExperiences : new HashSet<TrainingExperienceLevel>(supported);
        var contributions = new List<ExerciseMuscleContributionV2>();
        if (isDirect)
            contributions.Add(ExerciseMuscleContributionV2.Direct(primary));
        else
            contributions.Add(ExerciseMuscleContributionV2.Indirect(primary));
        foreach (var muscle in extraDirect ?? []) contributions.Add(ExerciseMuscleContributionV2.Direct(muscle));
        foreach (var muscle in extraIndirect ?? []) contributions.Add(ExerciseMuscleContributionV2.Indirect(muscle));
        return new ExerciseCatalogItemV2(
            id,
            $"Exercise {id}",
            pattern,
            contributions,
            equipmentSet,
            supportedSet,
            InjuryFlag.None,
            compound,
            unilateral,
            equipment is not null && equipmentSet.Count == 1 && equipmentSet.Contains(ExerciseEquipmentKind.Bodyweight),
            setup,
            3,
            2.5m,
            VarietyTag: varietyTag,
            ReviewStatus: review);
    }

    private static ExerciseSelectionContextV2 Context(
        UserGoal goal = UserGoal.MuscleTone,
        TrainingFocus focus = TrainingFocus.Balanced,
        TrainingExperienceLevel experience = TrainingExperienceLevel.Intermediate,
        IEnumerable<int>? familiar = null,
        IEnumerable<int>? priorWeek = null,
        IEnumerable<int>? existing = null,
        IEnumerable<ObservedSetRecordV2>? priorSets = null,
        IEnumerable<int>? usedThisSession = null,
        IEnumerable<ExerciseVarietyTag>? usedTags = null,
        int remainingMinutes = 45) => new(
            goal,
            focus,
            experience,
            new Dictionary<MuscleGroupV2, WeeklyDemandPreference>(),
            new HashSet<int>(familiar ?? []),
            new HashSet<int>(priorWeek ?? []),
            new HashSet<int>(existing ?? []),
            (priorSets ?? []).ToArray(),
            new HashSet<int>(usedThisSession ?? []),
            new HashSet<ExerciseVarietyTag>(usedTags ?? []),
            remainingMinutes);

    private static ObservedSetRecordV2 Set(int exerciseId, int reps) =>
        new(Guid.NewGuid(), exerciseId, Today.AddDays(-2), new DateTimeOffset(Today.AddDays(-2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            1, SetKindV2.Working, reps, 40m);

    private static ExerciseCatalogItemV2[] catalogEligible(
        IReadOnlyList<ExerciseCatalogItemV2> items,
        ExerciseSelectionContextV2 context,
        IEnumerable<int>? excludedByUser = null)
    {
        var excluded = (excludedByUser ?? []).ToHashSet();
        return items.Where(item => item.ReviewStatus == CatalogReviewStatusV2.ApprovedWithConditions &&
                item.RequiredEquipment.IsSubsetOf(AllEquipment) &&
                (item.SupportedExperiences.Count == 0 ||
                    item.SupportedExperiences.Contains(context.EffectiveExperience)) &&
                !excluded.Contains(item.ExerciseId))
            .ToArray();
    }

    private static ExerciseCatalogItemV2 LexicographicBaseline(
        IReadOnlyList<ExerciseCatalogItemV2> eligible,
        ExerciseSelectionContextV2 context) =>
        eligible
            .OrderByDescending(item => (context.ExistingAcceptedExerciseIds.Contains(item.ExerciseId) ? 2 : 0) +
                (context.PriorWeekExerciseIds.Contains(item.ExerciseId) ? 1 : 0))
            .ThenByDescending(item => context.FamiliarExerciseIds.Contains(item.ExerciseId))
            .ThenByDescending(item => GoalDirectCredit(item, context) > 0m)
            .ThenBy(item => item.ExerciseId)
            .First();

    private static decimal GoalDirectCredit(ExerciseCatalogItemV2 item, ExerciseSelectionContextV2 context) =>
        item.MuscleContributions.Where(contribution => contribution.Kind == MuscleContributionKind.Direct &&
                contribution.CreditPerWorkingSet > 0m &&
                IsGoalMuscle(contribution.Muscle, context))
            .Sum(contribution => contribution.CreditPerWorkingSet);

    private static bool IsGoalMuscle(MuscleGroupV2 muscle, ExerciseSelectionContextV2 context) =>
        context.Goal switch
        {
            UserGoal.MuscleTone => muscle is MuscleGroupV2.GluteusMaximus or MuscleGroupV2.Quadriceps or
                MuscleGroupV2.Hamstrings or MuscleGroupV2.Back or MuscleGroupV2.LateralDelts or
                MuscleGroupV2.HipAbductors,
            UserGoal.Strength => muscle is MuscleGroupV2.GluteusMaximus or MuscleGroupV2.Quadriceps or
                MuscleGroupV2.Hamstrings or MuscleGroupV2.Back or MuscleGroupV2.Chest or
                MuscleGroupV2.AnteriorDelts,
            UserGoal.FatLoss => muscle is MuscleGroupV2.Quadriceps or MuscleGroupV2.Hamstrings or
                MuscleGroupV2.Back or MuscleGroupV2.Chest or MuscleGroupV2.GluteusMaximus,
            _ => true
        };

    private static (int Id, decimal Total, string Reason)[] Signature(
        IReadOnlyList<ExerciseSelectionCandidateV2> ranked) =>
        ranked.Select(row => (row.Exercise.ExerciseId, row.Score.Total, row.ReasonCode)).ToArray();
}
