using System.Text.Json;
using MuscleCuties.Core.Domain.Workout.Planning;

namespace MuscleCuties.Core.Tests.V2;

public sealed class TrainingResponsePolicyTests
{
    private static readonly Guid S1 = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid S2 = Guid.Parse("10000000-0000-0000-0000-000000000002");
    private static readonly Guid S3 = Guid.Parse("10000000-0000-0000-0000-000000000003");
    private static readonly DateOnly Nov1 = new(2026, 11, 1);
    private static readonly DateOnly Nov11 = new(2026, 11, 11);
    private static readonly DateOnly Nov22 = new(2026, 11, 22);
    private static readonly DateOnly Nov9 = new(2026, 11, 9);
    private static readonly DateOnly Nov16 = new(2026, 11, 16);

    [Fact]
    public void Replay_40kg_10_9_8_to_12_12_12_holds_then_uses_available_increment()
    {
        var first = Exposure(S1, Nov9, [10, 9, 8]);
        var second = Exposure(S2, Nov16, [12, 12, 12]);
        var third = Exposure(S3, Nov22, [12, 12, 12]);

        var afterOne = Evaluate(Session(Input(exposures: [first])));
        Assert.Equal(TrainingResponseAction.Hold, afterOne.Exercises[0].Action);
        Assert.Equal(40m, afterOne.Exercises[0].PrescribedLoadKg!.Value);
        Assert.Equal(TrainingResponsePolicy.HoldExplanationCode, afterOne.Exercises[0].ExplanationCode);

        var afterTwo = Evaluate(Session(Input(exposures: [first, second])));
        Assert.Equal(TrainingResponseAction.Hold, afterTwo.Exercises[0].Action);
        Assert.Equal(40m, afterTwo.Exercises[0].PrescribedLoadKg!.Value);

        var afterThree = Evaluate(Session(Input(exposures: [first, second, third])));
        Assert.Equal(TrainingResponseAction.IncreaseLoad, afterThree.Exercises[0].Action);
        Assert.Equal(42.5m, afterThree.Exercises[0].PrescribedLoadKg!.Value);
        Assert.Equal(TrainingResponsePolicy.EarnedExplanationCode, afterThree.Exercises[0].ExplanationCode);
        Assert.Equal(3, afterThree.SetPlan.BeforeWorkingSets);
        Assert.Equal(3, afterThree.SetPlan.AfterWorkingSets);
    }

    [Fact]
    public void First_session_bodyweight_and_changed_machine_are_conservative()
    {
        var first = Evaluate(Session(Input(load: null)));
        Assert.Equal(TrainingResponseAction.Calibrate, first.Exercises[0].Action);
        Assert.Null(first.Exercises[0].PrescribedLoadKg);

        var bodyweight = Evaluate(Session(new TrainingResponseExerciseInput(
            Exercise(bodyweight: true, increment: null, equipment: ["Bodyweight"]),
            Prescription(),
            null,
            [])));
        Assert.Equal(TrainingResponseAction.Hold, bodyweight.Exercises[0].Action);
        Assert.Equal(0m, bodyweight.Exercises[0].PrescribedLoadKg!.Value);

        var changedMachine = Evaluate(Session(new TrainingResponseExerciseInput(
            Exercise(equipment: ["MachineB"]),
            Prescription(),
            40m,
            [Exposure(S1, Nov9, [12, 12, 12], equipmentCodes: ["MachineA"]),
                Exposure(S2, Nov16, [12, 12, 12], equipmentCodes: ["MachineA"])])));
        Assert.Equal(TrainingResponseAction.Hold, changedMachine.Exercises[0].Action);
        Assert.Equal(40m, changedMachine.Exercises[0].PrescribedLoadKg!.Value);
    }

    [Fact]
    public void Missing_increment_holds_and_missing_rir_is_not_fabricated_while_low_rir_holds()
    {
        var topOne = Exposure(S1, Nov9, [12, 12, 12], rir: null);
        var topTwo = Exposure(S2, Nov16, [12, 12, 12], rir: null);

        var noIncrement = Evaluate(Session(Input(exercise: Exercise(increment: null), exposures: [topOne, topTwo])));
        Assert.Equal(TrainingResponseAction.Hold, noIncrement.Exercises[0].Action);
        Assert.Equal(40m, noIncrement.Exercises[0].PrescribedLoadKg!.Value);

        var missingRir = Evaluate(Session(Input(exposures: [topOne, topTwo])));
        Assert.Equal(TrainingResponseAction.IncreaseLoad, missingRir.Exercises[0].Action);
        Assert.Equal(42.5m, missingRir.Exercises[0].PrescribedLoadKg!.Value);

        var lowRir = Evaluate(Session(Input(exposures:
        [
            Exposure(S1, Nov9, [12, 12, 12], rir: 1),
            Exposure(S2, Nov16, [12, 12, 12], rir: 1)
        ])));
        Assert.Equal(TrainingResponseAction.Hold, lowRir.Exercises[0].Action);
        Assert.Equal(40m, lowRir.Exercises[0].PrescribedLoadKg!.Value);
    }

    [Fact]
    public void Incomplete_latest_exposure_blocks_older_earned_increase()
    {
        var topOne = Exposure(S1, Nov9, [12, 12, 12]);
        var topTwo = Exposure(S2, Nov16, [12, 12, 12]);
        var incomplete = Exposure(S3, Nov22, [12], prescribedSets: 3);

        var decision = Evaluate(Session(Input(exposures: [topOne, topTwo, incomplete])));
        Assert.Equal(TrainingResponseAction.Hold, decision.Exercises[0].Action);
        Assert.Equal(40m, decision.Exercises[0].PrescribedLoadKg!.Value);
    }

    [Fact]
    public void Good_recovery_plateau_adds_one_target_set()
    {
        var plateau = Evaluate(Session(new TrainingResponseExerciseInput(
            Exercise(glute: true),
            Prescription(sets: 2, baseline: 2),
            40m,
            [Exposure(S1, Nov1, [10, 10], prescribedSets: 2),
                Exposure(S2, Nov11, [10, 10], prescribedSets: 2),
                Exposure(S3, Nov22, [10, 10], prescribedSets: 2)])));

        Assert.Equal(TrainingResponseAction.AddTargetSet, plateau.Exercises[0].Action);
        Assert.Equal(3, plateau.Exercises[0].WorkingSets);
        Assert.Equal(2, plateau.SetPlan.BeforeWorkingSets);
        Assert.Equal(3, plateau.SetPlan.AfterWorkingSets);
        Assert.Equal(TrainingResponsePolicy.AddSetExplanationCode, plateau.SetPlan.ExplanationCode);
    }

    [Fact]
    public void One_weak_day_holds_and_two_comparable_deficits_reduce_only_that_lift()
    {
        var oneWeak = Evaluate(Session(Input(exposures:
        [
            Exposure(S1, Nov9, [12, 12, 12]),
            Exposure(S2, Nov16, [7, 7, 7])
        ])));
        Assert.Equal(TrainingResponseAction.Hold, oneWeak.Exercises[0].Action);
        Assert.Equal(40m, oneWeak.Exercises[0].PrescribedLoadKg!.Value);

        var repeated = Evaluate(Session(Input(exposures:
        [
            Exposure(S1, Nov9, [7, 7, 7]),
            Exposure(S2, Nov16, [7, 7, 7])
        ])));
        Assert.Equal(TrainingResponseAction.DecreaseLoad, repeated.Exercises[0].Action);
        Assert.Equal(37.5m, repeated.Exercises[0].PrescribedLoadKg!.Value);
        Assert.Equal(TrainingResponsePolicy.ReduceExplanationCode, repeated.Exercises[0].ExplanationCode);
    }

    [Fact]
    public void Multi_lift_decline_reduces_recoverable_demand_once_without_load_cuts()
    {
        var first = new TrainingResponseExerciseInput(
            Exercise(id: 101),
            Prescription(order: 0, slot: "v2-1"),
            40m,
            [Exposure(S1, Nov9, [7, 7, 7], exerciseId: 101, orderIndex: 0, slotId: "v2-1"),
                Exposure(S2, Nov16, [7, 7, 7], exerciseId: 101, orderIndex: 0, slotId: "v2-1")]);
        var second = new TrainingResponseExerciseInput(
            Exercise(id: 102),
            Prescription(order: 1, slot: "v2-2"),
            40m,
            [Exposure(S2, Nov16, [7, 7, 7], exerciseId: 102, orderIndex: 1, slotId: "v2-2"),
                Exposure(S3, Nov22, [7, 7, 7], exerciseId: 102, orderIndex: 1, slotId: "v2-2")]);

        var decision = Evaluate(new TrainingResponseSessionInput([first, second], false, true, false));

        Assert.All(decision.Exercises, item =>
        {
            Assert.Equal(TrainingResponseAction.ReduceRecoveryDemand, item.Action);
            Assert.Equal(TrainingResponsePolicy.SystemicRecoveryExplanationCode, item.ExplanationCode);
            Assert.Equal(40m, item.PrescribedLoadKg!.Value);
        });
        Assert.Equal(6, decision.SetPlan.BeforeWorkingSets);
        Assert.Equal(4, decision.SetPlan.AfterWorkingSets);
        Assert.Equal(TrainingResponsePolicy.SystemicRecoveryExplanationCode, decision.SetPlan.ExplanationCode);
    }

    [Fact]
    public void Absence_reduces_twelve_to_eight_and_restore_steps_toward_baseline()
    {
        var absentExercises = FourExercises(sets: 3, baseline: 3, returning: true, recovery: true);
        var absent = Evaluate(new TrainingResponseSessionInput(absentExercises, true, true, false));

        Assert.Equal(12, absent.SetPlan.BeforeWorkingSets);
        Assert.Equal(8, absent.SetPlan.AfterWorkingSets);
        Assert.Equal(TrainingResponsePolicy.ReturnReduceExplanationCode, absent.SetPlan.ExplanationCode);
        Assert.All(absent.Exercises, item =>
        {
            Assert.Equal(TrainingResponseAction.ReduceRecoveryDemand, item.Action);
            Assert.InRange(item.WorkingSets, 1, 3);
            Assert.Equal(40m, item.PrescribedLoadKg!.Value);
        });
        Assert.Equal(8, absent.Exercises.Sum(item => item.WorkingSets));

        var restoreExercises = FourExercises(sets: 2, baseline: 3, returning: false, recovery: true,
            includeMidRangeExposure: true);
        var restore = Evaluate(new TrainingResponseSessionInput(restoreExercises, false, true, false));

        Assert.Equal(8, restore.SetPlan.BeforeWorkingSets);
        Assert.Equal(10, restore.SetPlan.AfterWorkingSets);
        Assert.Equal(TrainingResponsePolicy.RestoreExplanationCode, restore.SetPlan.ExplanationCode);
        Assert.All(restore.Exercises, item =>
        {
            Assert.Equal(TrainingResponseAction.RestoreDemand, item.Action);
            Assert.Equal(40m, item.PrescribedLoadKg!.Value);
        });
        Assert.Equal(10, restore.Exercises.Sum(item => item.WorkingSets));
    }

    [Fact]
    public void Effort_guidance_uses_trial_return_beginner_and_familiar_ranges()
    {
        var trial = Evaluate(Session(Input(load: null)) with { ReturningAfterDetraining = true });
        Assert.Equal(3, trial.Exercises[0].TargetRir);
        Assert.Equal(4, trial.Exercises[0].MaxRir);

        var beginner = Evaluate(Session(Input(load: null)) with { IsBeginner = true });
        Assert.Equal(3, beginner.Exercises[0].TargetRir);
        Assert.Equal(3, beginner.Exercises[0].MaxRir);

        var beginnerHigh = Evaluate(Session(Input(load: null, prescription: Prescription(targetRir: 1))) with { IsBeginner = true });
        Assert.Equal(2, beginnerHigh.Exercises[0].TargetRir);
        Assert.Equal(3, beginnerHigh.Exercises[0].MaxRir);

        var familiar = Evaluate(Session(Input(load: null, prescription: Prescription(targetRir: 1))));
        Assert.Equal(1, familiar.Exercises[0].TargetRir);
        Assert.Equal(3, familiar.Exercises[0].MaxRir);
    }

    [Fact]
    public void Optional_personal_evidence_requires_consent_never_changes_dose_and_never_surfaces_phase()
    {
        var item = Input(exposures:
        [
            Exposure(S1, Nov9, [12, 12, 12]),
            Exposure(S2, Nov16, [12, 12, 12])
        ]);
        var baseline = Evaluate(Session(item));
        var opted = Evaluate(Session(item) with
        {
            ConsentAllowsOptionalCycleSuggestion = true,
            HasRepeatedReliableCycleEvidence = true
        });

        Assert.Equal(TrainingResponseAction.IncreaseLoad, baseline.Exercises[0].Action);
        Assert.Equal(TrainingResponseAction.IncreaseLoad, opted.Exercises[0].Action);
        Assert.Equal(JsonSerializer.Serialize(baseline.Exercises), JsonSerializer.Serialize(opted.Exercises));
        Assert.Equal(baseline.SetPlan.BeforeWorkingSets, opted.SetPlan.BeforeWorkingSets);
        Assert.Equal(baseline.SetPlan.AfterWorkingSets, opted.SetPlan.AfterWorkingSets);
        Assert.Equal(TrainingResponsePolicy.OptionalPersonalSuggestionExplanationCode,
            opted.OptionalSuggestion!.ExplanationCode);

        var denied = Evaluate(Session(item) with { HasRepeatedReliableCycleEvidence = true });
        Assert.Null(denied.OptionalSuggestion);
        var unrepeated = Evaluate(Session(item) with { ConsentAllowsOptionalCycleSuggestion = true });
        Assert.Null(unrepeated.OptionalSuggestion);
        var concern = Evaluate(Session(item) with
        {
            ConsentAllowsOptionalCycleSuggestion = true,
            HasRepeatedReliableCycleEvidence = true,
            CycleSafetyConcern = true
        });
        Assert.Null(concern.OptionalSuggestion);

        var safety = Evaluate(Session(item) with
        {
            HasUnresolvedPainOrSafetyStop = true,
            ConsentAllowsOptionalCycleSuggestion = true,
            HasRepeatedReliableCycleEvidence = true
        });
        Assert.Equal(TrainingResponseAction.Hold, safety.Exercises[0].Action);
        Assert.Equal(40m, safety.Exercises[0].PrescribedLoadKg!.Value);
        Assert.Null(safety.OptionalSuggestion);

        Assert.DoesNotContain(typeof(TrainingResponseSessionInput).GetProperties(),
            property => property.Name.Contains("Phase", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(typeof(TrainingResponseExposure).GetProperties(),
            property => property.Name.Contains("Phase", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Invalid_negative_and_incomplete_input_fails_closed()
    {
        var invalidPrescription = Prescription(sets: -1);
        var invalid = Evaluate(new TrainingResponseSessionInput(
            [new TrainingResponseExerciseInput(Exercise(), invalidPrescription, 40m, [])],
            false, true, false,
            ConsentAllowsOptionalCycleSuggestion: true,
            HasRepeatedReliableCycleEvidence: true));

        Assert.Equal(TrainingResponseAction.Hold, invalid.Exercises[0].Action);
        Assert.Null(invalid.Exercises[0].PrescribedLoadKg);
        Assert.Equal(TrainingResponsePolicy.HoldExplanationCode, invalid.Exercises[0].ExplanationCode);
        Assert.Equal(0, invalid.SetPlan.BeforeWorkingSets);
        Assert.Equal(0, invalid.SetPlan.AfterWorkingSets);
        Assert.Null(invalid.OptionalSuggestion);

        var negativeExposure = Evaluate(Session(Input(exposures:
        [
            Exposure(S1, Nov9, [12, 12, 12], load: -5m),
            Exposure(S2, Nov16, [12, 12, 12])
        ])));
        Assert.Equal(TrainingResponseAction.Hold, negativeExposure.Exercises[0].Action);
        Assert.Equal(40m, negativeExposure.Exercises[0].PrescribedLoadKg!.Value);
    }

    [Fact]
    public void Policy_output_is_deterministic_across_100_runs()
    {
        var session = Session(Input(exposures:
        [
            Exposure(S1, Nov1, [10, 10, 10]),
            Exposure(S2, Nov11, [10, 10, 10]),
            Exposure(S3, Nov22, [10, 10, 10])
        ]));
        var hashes = Enumerable.Range(0, 100)
            .Select(_ => JsonSerializer.Serialize(Evaluate(session)))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.Single(hashes);
    }

    private static TrainingResponseSessionDecision Evaluate(TrainingResponseSessionInput input) =>
        TrainingResponsePolicy.EvaluateSession(input);

    private static TrainingResponseSessionInput Session(params TrainingResponseExerciseInput[] exercises) =>
        new(exercises, false, true, false);

    private static TrainingResponseExerciseInput Input(
        TrainingResponseExercise? exercise = null,
        TrainingResponsePrescription? prescription = null,
        decimal? load = 40m,
        params TrainingResponseExposure[] exposures) =>
        new(exercise ?? Exercise(), prescription ?? Prescription(), load, exposures);

    private static TrainingResponseExercise Exercise(
        int id = 101,
        bool bodyweight = false,
        decimal? increment = 2.5m,
        IReadOnlyList<string>? equipment = null,
        bool compound = true,
        bool glute = false,
        bool unilateral = false) =>
        new(id, "SquatPattern", compound, unilateral, bodyweight, increment,
            equipment ?? ["Barbell"], glute);

    private static TrainingResponsePrescription Prescription(
        int sets = 3,
        int min = 8,
        int max = 12,
        int targetRir = 3,
        int rest = 120,
        int order = 0,
        string? slot = "v2-squat",
        bool optional = false,
        int? baseline = null) =>
        new(sets, min, max, targetRir, rest, order, slot, optional, baseline);

    private static TrainingResponseExposure Exposure(
        Guid session,
        DateOnly date,
        int[] reps,
        decimal load = 40m,
        int? rir = null,
        bool technique = true,
        int exerciseId = 101,
        int? prescribedSets = null,
        int minReps = 8,
        int maxReps = 12,
        int targetRir = 3,
        int restSeconds = 120,
        int orderIndex = 0,
        string? slotId = "v2-squat",
        bool isOptional = false,
        IReadOnlyList<string>? equipmentCodes = null,
        bool prescriptionComplete = true,
        bool isDeload = false)
    {
        var sets = reps.Select((repetitions, index) =>
            new TrainingResponseSet(index + 1, repetitions, load, rir, technique)).ToArray();
        return new TrainingResponseExposure(
            session, date, new DateTimeOffset(date.Year, date.Month, date.Day, 10, 0, 0, TimeSpan.Zero),
            exerciseId, prescribedSets ?? reps.Length, minReps, maxReps, targetRir, restSeconds,
            orderIndex, slotId, isOptional, equipmentCodes ?? ["Barbell"], sets, prescriptionComplete, isDeload);
    }

    private static TrainingResponseExerciseInput[] FourExercises(
        int sets,
        int baseline,
        bool returning,
        bool recovery,
        bool includeMidRangeExposure = false)
    {
        _ = returning;
        _ = recovery;
        var result = new TrainingResponseExerciseInput[4];
        for (var index = 0; index < result.Length; index++)
        {
            var slot = $"v2-{index}";
            var exposures = includeMidRangeExposure
                ? new[] { Exposure(new Guid($"20000000-0000-0000-0000-00000000000{index + 1}"), Nov16,
                    [10, 10], prescribedSets: sets, exerciseId: 101 + index, orderIndex: index, slotId: slot) }
                : [];
            result[index] = new TrainingResponseExerciseInput(
                Exercise(id: 101 + index),
                Prescription(sets: sets, baseline: baseline, order: index, slot: slot),
                40m,
                exposures);
        }
        return result;
    }
}
