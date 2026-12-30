using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Xunit;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyFieldState;

namespace MuscleCuties.Registration.Integration.Tests;

// Exercises the same materializer used by creation, replacement and new Start. No database or network.
public sealed class RollingEligiblePrescriptionTests
{
    private const string Template = "MC-FB-1D-A";
    private static readonly DateOnly Monday = new(2026, 1, 5);
    private static readonly string[] Slots = ["knee-dominant", "hip-dominant", "upper-push", "upper-pull"];
    private static readonly int[] SourceIds = [129, 108, 155, 145, 143, 148, 141];
    private static readonly MovementPattern[] Patterns = [MovementPattern.SquatPattern, MovementPattern.HipHinge,
        MovementPattern.HorizontalPush, MovementPattern.HorizontalPull, MovementPattern.HorizontalPull,
        MovementPattern.HorizontalPull, MovementPattern.VerticalPull];

    private static StrengthPlanPreviewSourceV020 Source(ReadyField<Equipment?> gear, bool hasDumbbells = true)
    {
        var ids = Enumerable.Range(11, SourceIds.Length).ToHashSet();
        var rows = SourceIds.Select((id,i) => new StrengthExerciseCatalogEntry("fixture",
            new(i + 11, "fixture", Patterns[i], id switch
            {
                145 => new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Dumbbell },
                143 => new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Dumbbell, ExerciseEquipmentKind.Machine },
                148 => new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.ResistanceBand, ExerciseEquipmentKind.BandAnchor },
                141 => new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.PullUpBar },
                _ => new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Bodyweight }
            }, new HashSet<ActivityExperience> { ActivityExperience.Beginner }, new HashSet<ActivityDemandTag>(),
            true, true, new HashSet<ActivityDemandTag>(), new HashSet<ExerciseTimingMethod> { ExerciseTimingMethod.StraightSets },
            1, new HashSet<int>(), InjuryFlag.None, UnilateralDoublesTime: false), [])).ToArray();
        var profile = new ReadyProfileEvidence(1, new(Absent), gear, new(Absent), new(Absent), new(Absent), new(Absent));
        var evidence = new ReadyWorkoutEvidence(profile, new(Monday, 1, Present, Absent, null, null, new(Absent), null),
            ids, ids.ToDictionary(i => i, _ => "reviewed synthetic witness"), new HashSet<string> { Template }, []);
        return new(UserGoal.MaintainHealth, gear.Value ?? Equipment.Bodyweight, InjuryFlag.None, false, rows, new Dictionary<int,int>(),
            new HashSet<int>(), new Dictionary<int,int>(), new HashSet<int>(), ids.ToDictionary(i => i, _ => 3),
            new Dictionary<int,string>(), Slots.Select((slot,i) => (slot,i)).ToDictionary(x => Template + "|" + x.slot,
                x => (IReadOnlySet<int>)(x.i == 3 ? new HashSet<int>{14,15,16,17} : [11 + x.i])), new Dictionary<string,string>())
        {
            ReadyEvidence = evidence, CurrentAccountLocalDate = Monday, BirthDate = new(1990,1,1),
            SavedAnswers = new(1, [], new(null,null,null)) { EquipmentCapabilities = new(HasDumbbells:hasDumbbells, HasBands:false, HasConfirmedBandAnchor:false) },
            TemplateVolumeFloors = new Dictionary<string,ReviewedTemplateFloorDto>
            { [Template] = new(Template, 8, 4, Slots.ToDictionary(s => s, _ => 2)) }
        };
    }

    private static IReadOnlyDictionary<int,int> Map(bool missingWeighted = false, bool duplicateWeighted = false) =>
        RollingEligiblePrescriptionReader.MapIdentities(SourceIds.Select((id,i) => (11 + i, id)),
            SourceIds.Select((id,i) => (Id: 900 - i, Code: "ENGINE_" + id)).Where(p => !missingWeighted || p.Code != "ENGINE_145")
                .Concat(duplicateWeighted ? [(13, "ENGINE_145")] : [(14, "unrelated")]));

    [Fact]
    public void ConfirmedWeightedPullSurvivesAlongsideEveryRequiredSlotAndFreezesFullDose()
    {
        var reader = new RollingEligiblePrescriptionReader(Source(new(Present, Equipment.HomeDumbbellsBands)), Map());
        var decision = reader.Select(Monday, 60, WorkoutActivityType.GeneralStrength, default);
        Assert.True(decision.Prescription is not null, string.Join(",", decision.Reasons));
        var p = decision.Prescription!;
        Assert.Equal(Template, p.TemplateId);
        Assert.Equal(897, Assert.Single(p.Movements, m => m.SlotId == "upper-pull").Dose.ExerciseId);
        Assert.Equal(Slots.Order(), p.Movements.Select(m => m.SlotId).Order());
        var owner = Guid.NewGuid(); var day = Guid.NewGuid();
        var rows = RollingEligiblePrescriptionReader.Rows(p, owner, day).Reverse().ToArray();
        Assert.All(rows, r => { Assert.Equal(owner,r.UserId); Assert.Equal(day,r.WorkoutDayId); });
        var checkedAgain = reader.Select(Monday, 60, WorkoutActivityType.GeneralStrength, default, rows);
        Assert.NotNull(checkedAgain.Prescription);
        var frozen = RollingEligiblePrescriptionReader.Freeze(checkedAgain.Prescription!, rows);
        Assert.Equal(4, frozen.Count);
        var pull = Assert.Single(frozen, r => r.ExerciseId == 897);
        var dose = p.Movements.Single(m => m.SlotId == "upper-pull").Dose;
        Assert.Equal(dose.RestSeconds, pull.RestSeconds); Assert.Equal(dose.RepsMin,pull.MinRepetitions);
        Assert.Equal(dose.RepsMax,pull.MaxRepetitions); Assert.Equal(dose.LoadMode.ToString(),pull.LoadStatus);
        Assert.Equal(dose.WorkingSets, pull.Sets); Assert.True(p.TotalSeconds <= 3600);
        var lostGear = new RollingEligiblePrescriptionReader(Source(new(Present, Equipment.Bodyweight)), Map());
        // Without the gear the day goes on with what still fits it; the weighted pull is not among it.
        var fitting = lostGear.Select(Monday,60,WorkoutActivityType.GeneralStrength,default,rows).Prescription!;
        Assert.InRange(fitting.Movements.Count, 1, rows.Length - 1);
        Assert.DoesNotContain(fitting.Movements, m => m.Dose.ExerciseId == 897);
        var oldRows = RollingEligiblePrescriptionReader.Rows(p, owner, day).ToArray();
        foreach (var row in oldRows) { row.PlanningTemplateId = "ROLLING-PLAN"; row.PlanningTemplateVersion = null; row.PlanningSlotId = null; }
        Assert.NotNull(reader.Select(Monday,60,WorkoutActivityType.GeneralStrength,default,oldRows).Prescription);
        oldRows.Single(row => row.ExerciseId == 897).ExerciseId = 14; // overlapping definition ID is not a public mirror
        Assert.Null(reader.Select(Monday,60,WorkoutActivityType.GeneralStrength,default,oldRows).Prescription);
        rows[0].Sets += 20;
        Assert.Null(reader.Select(Monday,60,WorkoutActivityType.GeneralStrength,default,rows).Prescription);
    }

    // Symptoms with no named site stop nothing: the same day is still planned.
    [Fact]
    public void SymptomsWithoutANamedSiteStillPlanTheDay()
    {
        var s = Source(new(Present, Equipment.HomeDumbbellsBands));
        var result = new RollingEligiblePrescriptionReader(s with { HasCurrentSymptoms = true }, Map())
            .Select(Monday, 60, WorkoutActivityType.GeneralStrength, default);
        Assert.NotNull(result.Prescription);
    }

    // A shoulder injury restricts the stored pull. Only that slot changes, to a safe exercise with the same dose.
    [Fact]
    public void AnInjuredStoredExerciseIsSwappedForASameDoseSafeOneAndTheRestStays()
    {
        var source = Source(new(Present, Equipment.FullGym));
        var map = Map();
        var planned = new RollingEligiblePrescriptionReader(source, map).Select(Monday, 60, WorkoutActivityType.GeneralStrength, default)
            .Prescription!;
        var rows = RollingEligiblePrescriptionReader.Rows(planned, Guid.NewGuid(), Guid.NewGuid()).ToArray();
        var injuredPull = planned.Movements.Single(m => m.SlotId == "upper-pull").Dose.ExerciseId;
        var injuredDefinition = map.Single(pair => pair.Value == injuredPull).Key;
        var restricted = source with
        {
            ActiveInjuryFlags = InjuryFlag.Shoulder,
            Catalog = source.Catalog.Select(entry => entry.Candidate.ExerciseId == injuredDefinition
                ? entry with { Candidate = entry.Candidate with { Contraindications = InjuryFlag.Shoulder } }
                : entry).ToArray()
        };

        var swapped = new RollingEligiblePrescriptionReader(restricted, map)
            .Select(Monday, 60, WorkoutActivityType.GeneralStrength, default, rows);

        Assert.True(swapped.Prescription is not null, string.Join(",", swapped.Reasons));
        var prescription = swapped.Prescription!;
        var pull = Assert.Single(prescription.Movements, m => m.SlotId == "upper-pull");
        Assert.NotEqual(injuredPull, pull.Dose.ExerciseId);
        Assert.Equal(planned.Movements.Single(m => m.SlotId == "upper-pull").Dose.WorkingSets, pull.Dose.WorkingSets);
        foreach (var other in planned.Movements.Where(m => m.SlotId != "upper-pull"))
            Assert.Equal(other.Dose.ExerciseId, prescription.Movements.Single(m => m.SlotId == other.SlotId).Dose.ExerciseId);
    }

    // Owner rule: a movement an injury blocks costs only its own slot. The plan is made from everything else.
    [Fact]
    public void ABlockedMovementLeavesOnlyItsOwnSlotOutOfANewPlan()
    {
        var source = Source(new(Present, Equipment.HomeDumbbellsBands)) with
            { BlockedMovementPatterns = new HashSet<MovementPattern> { MovementPattern.HorizontalPull } };
        var planned = new RollingEligiblePrescriptionReader(source, Map()).Select(Monday, 60, WorkoutActivityType.GeneralStrength, default);
        Assert.True(planned.Prescription is not null, string.Join(",", planned.Reasons));
        Assert.Equal(Slots.Where(slot => slot != "upper-pull").Order(), planned.Prescription!.Movements.Select(m => m.SlotId).Order());
    }

    // The injury comes after the plan was saved, and nothing in the slot is safe: that row alone is left out.
    [Fact]
    public void AStoredExerciseWithNoSafeSwapIsLeftOutAndEveryOtherRowStays()
    {
        var source = Source(new(Present, Equipment.FullGym));
        var planned = new RollingEligiblePrescriptionReader(source, Map()).Select(Monday, 60, WorkoutActivityType.GeneralStrength, default).Prescription!;
        var rows = RollingEligiblePrescriptionReader.Rows(planned, Guid.NewGuid(), Guid.NewGuid()).ToArray();
        StrengthPlanPreviewSourceV020 Hurt(Func<int, bool> loads) => source with
        {
            ActiveInjuryFlags = InjuryFlag.Shoulder,
            Catalog = source.Catalog.Select(entry => entry with { Candidate = entry.Candidate with
                { Contraindications = loads(entry.Candidate.ExerciseId) ? InjuryFlag.Shoulder : InjuryFlag.None } }).ToArray()
        };

        var kept = new RollingEligiblePrescriptionReader(Hurt(id => id >= 14), Map())
            .Select(Monday, 60, WorkoutActivityType.GeneralStrength, default, rows).Prescription!;
        Assert.Equal(planned.Movements.Where(m => m.SlotId != "upper-pull").Select(m => m.Dose.ExerciseId).Order(),
            kept.Movements.Select(m => m.Dose.ExerciseId).Order());
        Assert.Empty(RollingEligiblePrescriptionReader.Swaps(kept, rows));

        var light = new RollingEligiblePrescriptionReader(Hurt(_ => true), Map())
            .Select(Monday, 60, WorkoutActivityType.GeneralStrength, default, rows).Prescription!;
        Assert.Equal(RollingEligiblePrescriptionReader.LightDayTemplateId, light.TemplateId);
        Assert.Empty(light.Movements);
    }

    // No signed production floor: the planner's own volume is offered with no floor claim (not refused).
    [Fact]
    public void WithoutAReviewedFloorTheRollingStrengthPlanStillMaterializes()
    {
        var s = Source(new(Present, Equipment.HomeDumbbellsBands));
        var e = s.ReadyEvidence!;
        // The production state today: no signed floor row, so no proven floor id and no reviewed floor map entry.
        var noFloor = s with { ReadyEvidence = e with { ProvenFloorTemplateIds = new HashSet<string>() },
            TemplateVolumeFloors = new Dictionary<string, ReviewedTemplateFloorDto>() };

        var result = new RollingEligiblePrescriptionReader(noFloor, Map(false, false))
            .Select(Monday, 60, WorkoutActivityType.GeneralStrength, default);

        Assert.NotEqual(ReadyWorkoutOutcome.NoFit, result.Outcome);
        Assert.NotNull(result.Prescription);
    }

    [Theory]
    [InlineData("bodyweight")][InlineData("absent")][InlineData("invalid")][InlineData("none")]
    [InlineData("no-mirror")][InlineData("ambiguous-mirror")][InlineData("stale-answers")]
    [InlineData("excluded")][InlineData("zero-cap")][InlineData("hold")]
    public void NoMissingEvidenceBecomesAMachineOrShell(string scenario)
    {
        ReadyField<Equipment?> gear = scenario switch
        {
            "bodyweight" => new(Present, Equipment.Bodyweight), "absent" => new(Absent), "invalid" => new(Invalid),
            _ => new(Present, Equipment.HomeDumbbellsBands)
        };
        var s = Source(gear, scenario != "none"); var e = s.ReadyEvidence!;
        if (scenario == "stale-answers") s = s with { ReadyEvidence = e with { Safety = e.Safety with { ActivityAnswers = Stale } } };
        if (scenario == "excluded") s = s with { ReadyEvidence = e with { Profile = e.Profile with { ExcludedExerciseIds = new(Present, new HashSet<int>{14}) } } };
        if (scenario == "hold") s = s with { ReadyEvidence = e with { Safety = e.Safety with { SystemicHold = new(Present, true) } } };
        var result = new RollingEligiblePrescriptionReader(s, Map(scenario=="no-mirror", scenario=="ambiguous-mirror"))
            .Select(Monday, scenario == "zero-cap" ? 0 : 60, WorkoutActivityType.GeneralStrength, default);
        Assert.Equal(scenario == "invalid" ? ReadyWorkoutOutcome.InvalidData : scenario == "hold" ? ReadyWorkoutOutcome.HardStop :
            ReadyWorkoutOutcome.NoFit, result.Outcome);
        Assert.Null(result.Prescription);
    }
}
