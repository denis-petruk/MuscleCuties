using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Workout;
using static MuscleCuties.Core.Domain.Workout.Planning.ExerciseEquipmentKind;
using static MuscleCuties.Core.Models.Enums.Workout.MovementPattern;

namespace MuscleCuties.Core.Tests;

/// <summary>The session she gets: chosen for her equipment and experience, never merely the shortest one.</summary>
public sealed class ReadySessionComposerTests
{
    private static readonly string[] Week = ["MC-FB-3D-A", "MC-FB-3D-B", "MC-FB-3D-C"];

    // Id, pattern, equipment, skill, fatigue, setup minutes. Same values as the reviewed catalog rows.
    private static readonly StrengthExerciseCatalogEntry[] Gym =
    [
        Row(18, SquatPattern, Barbell, 3, 5, 3m), Row(20, SquatPattern, Machine, 1, 3, 1m), Row(21, SquatPattern, Dumbbell, 1, 2, .75m),
        Row(26, SquatPattern, Bodyweight, 1, 2, .25m), Row(5, HipHinge, Cable, 1, 2, 1m), Row(11, HipHinge, Dumbbell, 2, 3, 1m),
        Row(2, HipThrust, Machine, 1, 3, 1m), Row(8, HipThrust, Bodyweight, 1, 1, .3m), Row(47, HorizontalPush, Machine, 1, 2, .75m),
        Row(46, HorizontalPush, Dumbbell, 2, 3, 1m), Row(48, HorizontalPush, Bodyweight, 1, 2, .25m), Row(45, VerticalPush, Machine, 1, 2, .75m),
        Row(36, VerticalPull, PullUpBar, 2, 3, .5m), Row(37, VerticalPull, Cable, 1, 2, .75m), Row(39, HorizontalPull, Cable, 1, 2, .75m),
        Row(58, AntiExtension, Bodyweight, 1, 1, .25m), Row(62, AntiRotation, Cable, 1, 1, .75m),
        Row(13, KneeFlexion, Machine, 1, 2, .75m), Row(50, LateralRaise, Dumbbell, 1, 1, .5m)
    ];

    private static StrengthExerciseCatalogEntry Row(int id, MovementPattern pattern, ExerciseEquipmentKind gear, int skill,
        int fatigue, decimal setup) => new("fixture", new(id, "review", pattern, new HashSet<ExerciseEquipmentKind> { gear },
        new HashSet<ActivityExperience> { ActivityExperience.Beginner }, new HashSet<ActivityDemandTag>(), true, true,
        new HashSet<ActivityDemandTag>(), new HashSet<ExerciseTimingMethod> { ExerciseTimingMethod.StraightSets }, setup,
        new HashSet<int>(), InjuryFlag.None) { SkillDemand = skill, FatigueCost = fatigue }, []);

    private static IEnumerable<ReadyTemplate> Templates(IReadOnlyCollection<StrengthExerciseCatalogEntry> rows) =>
        StrengthTemplateCatalog.Templates.Where(t => Week.Contains(t.TemplateId)).Select(t => new ReadyTemplate(
            new(t.TemplateId, 8, 4, t.Slots.Where(s => s.IsRequired).ToDictionary(s => s.SlotId, _ => 2),
                TemplateVolumeFloorRule.ReviewedStatus), WorkoutActivityType.GeneralStrength, 300, 0, 0,
            t.Slots.Select(slot => new ReadySlot(slot.SlotId, rows.Where(r => slot.AcceptedPatterns.Contains(r.Candidate.Pattern))
                .Select(r => new ReadyDose(r.Candidate.ExerciseId, "goal-2", ExerciseTimingMethod.StraightSets, 2, 8, 12, 4, null, 120, 1, 75, 3,
                    r.Candidate.RequiredEquipment!.Contains(Bodyweight) ? SessionLoadStatusV2.BodyweightZeroAddedLoad : SessionLoadStatusV2.CalibrationRequired,
                    r.Candidate.RequiredEquipment!.Contains(Bodyweight) ? 0 : null)).ToArray())).ToArray()));

    private static ReadyPrescription Compose(int day, int minutes = 45, bool novice = true, StrengthExerciseCatalogEntry[]? rows = null,
        Func<ReadyTemplate, ReadyTemplate>? constrain = null, IReadOnlySet<int>? current = null)
    {
        var all = new HashSet<ExerciseEquipmentKind> { Bodyweight, Dumbbell, Barbell, Cable, Machine, PullUpBar };
        var ids = (rows ?? Gym).Select(r => r.Candidate.ExerciseId).ToHashSet();
        var evidence = ReadyWorkoutInputResolverTests.Evidence() with
        {
            ProvenFloorTemplateIds = Week.ToHashSet(), MatchedReviewExerciseIds = ids,
            ReviewedExerciseConditions = ids.ToDictionary(id => id, _ => "reviewed")
        };
        var input = ReadyWorkoutInputResolver.Resolve(new(MaximumMinutes: minutes,
            Equipment: Equipment.FullGym), evidence, new());
        input = input with { Inputs = input.Inputs! with { Eligibility = input.Inputs.Eligibility with { AvailableEquipment = all } } };
        var templates = Templates(rows ?? Gym);
        var result = ReadyWorkoutMinimumSearch.Decide(input, evidence, rows ?? Gym,
            constrain is null ? templates : templates.Select(constrain), preference: new(Week, day, novice) { Current = current ?? new HashSet<int>() });
        Assert.True(result.Prescription is not null, string.Join(',', result.Reasons));
        return result.Prescription!;
    }

    private static int[] Ids(ReadyPrescription session) => [.. session.Movements.Select(m => m.Dose.ExerciseId)];

    [Fact]
    public void A_novice_at_the_gym_gets_three_different_loaded_days_with_the_trunk_last()
    {
        var days = Enumerable.Range(0, 3).Select(day => Compose(day)).ToArray();
        Assert.Equal(Week, days.Select(day => day.TemplateId));
        Assert.Equal(3, days.Select(day => string.Join(',', Ids(day))).Distinct().Count());
        int[] skillsSheMayLack = [18, 36, 48];
        Assert.All(days, day =>
        {
            Assert.Empty(Ids(day).Intersect(skillsSheMayLack));
            Assert.Equal("knee-dominant", day.Movements[0].SlotId);
            Assert.Equal("trunk", day.Movements[^1].SlotId);
            Assert.InRange(day.TotalSeconds, 45 * 60 * 0.7m, 45 * 60);
        });
        Assert.Equal([20, 5, 47, 39], Ids(days[0])[..4]);
    }

    [Fact]
    public void A_different_plan_changes_equal_choices_and_keeps_every_rule()
    {
        var before = Enumerable.Range(0, 3).SelectMany(day => Ids(Compose(day))).ToHashSet();
        var days = Enumerable.Range(0, 3).Select(day => Compose(day, current: before)).ToArray();
        Assert.NotEmpty(days.SelectMany(Ids).Except(before));
        Assert.Equal(days.SelectMany(Ids), Enumerable.Range(0, 3).SelectMany(day => Ids(Compose(day, current: before))));
        int[] skillsSheMayLack = [18, 36, 48];
        Assert.All(days, day =>
        {
            Assert.Empty(Ids(day).Intersect(skillsSheMayLack));
            Assert.InRange(day.TotalSeconds, 45 * 60 * 0.7m, 45 * 60);
            Assert.Superset(new HashSet<string> { "knee-dominant", "hip-dominant", "upper-push", "upper-pull" },
                day.Movements.Select(m => m.SlotId).ToHashSet());
        });
    }

    [Fact]
    public void Without_another_choice_the_same_session_stays()
    {
        StrengthExerciseCatalogEntry[] only = [.. Gym.Where(r => r.Candidate.ExerciseId is 20 or 5 or 47 or 39 or 58 or 13)];
        var before = Ids(Compose(0, rows: only));
        Assert.Equal(before, Ids(Compose(0, rows: only, current: before.ToHashSet())));
    }

    [Fact]
    public void Less_time_never_adds_time_or_drops_a_main_movement()
    {
        foreach (var minutes in new[] { 30, 35, 40, 60 })
        {
            var session = Compose(0, minutes);
            Assert.True(session.TotalSeconds <= minutes * 60);
            Assert.Superset(new HashSet<string> { "knee-dominant", "hip-dominant", "upper-push", "upper-pull" },
                session.Movements.Select(m => m.SlotId).ToHashSet());
        }
    }

    [Fact]
    public void Her_own_weight_stays_the_answer_when_nothing_else_is_eligible()
    {
        var home = Gym.Where(r => r.Candidate.RequiredEquipment!.Contains(Bodyweight) || r.Candidate.ExerciseId == 36).ToArray();
        Assert.Equal([26, 8, 48, 36, 58], Ids(Compose(1, rows: home)));
    }

    [Fact]
    public void A_stored_session_is_reproduced_exactly_on_any_later_day()
    {
        var stored = Compose(2);
        var again = Compose(0, constrain: t => t with { Slots = [.. t.Slots.Select(slot => slot with
        {
            Options = slot.Options.Where(dose => t.Floor.TemplateId == stored.TemplateId &&
                stored.Movements.Any(m => m.SlotId == slot.Id && m.Dose == dose)).ToArray()
        })] });
        Assert.Equal(stored.TemplateId, again.TemplateId);
        Assert.Equal(stored.Movements, again.Movements);
        Assert.Equal(stored.TotalSeconds, again.TotalSeconds);
    }
}
