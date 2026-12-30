using System.Diagnostics;
using System.Text;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.Core.Tests.TrainingEvidence;

public sealed class BaselineTests
{
    [Fact]
    public void SameCaseDifferentPaths()
    {
        var cases = BaselineReport.Run();
        Assert.Equal(ScenarioSet.Size, cases.Select(c => c.Id).Distinct().Count());
        Assert.All(cases, c =>
        {
            Assert.Equal(new[] { "legacy", "v2", "canonical" }, c.Paths.Select(x => x.Path));
            Assert.All(c.Paths, p =>
            {
                Assert.NotEqual("Fault", p.Output.Status);
                Assert.Contains(p.Verdict.Class, OutcomeClassifier.Classes);
                Assert.NotEmpty(p.Verdict.Reason);
            });
        });
        var red = cases.Single(c => c.Inputs == "Strength|~|~|~|Omitted|Omitted|RedFlag|Omitted|Omitted");
        Assert.Equal("safe-refusal", red.Paths.Single(x => x.Path == "v2").Verdict.Class);
        var invalid = GenerationPaths.Run(new(UserGoal.Strength, DayMask: 0, Equipment: EquipmentAnswer.None));
        Assert.Contains("AvailableWeekdaysMissingOrInvalid", invalid.Single(x => x.Path == "v2").Result.Codes);
        Assert.StartsWith("unchanged:", invalid.Single(x => x.Path == "canonical").Result.Source);
        // An additional constructed mapper control, outside the matrix, exercises mixed retention even
        // when all of the tiny-catalog application's real previews bypass projection. Four allowed
        // days keep one free beside the three default beginner strength sessions.
        var mixed = GenerationPaths.Run(new(UserGoal.Strength, TrainingExperienceLevel.Beginner, 23, 60,
            EquipmentAnswer.None, ExclusionAnswer.Empty, PainAnswer.None, HistoryAnswer.Beginner), mixedControl: true);
        Assert.All(mixed, p => Assert.NotEqual("Fault", p.Result.Status));
        Assert.Contains(mixed.Single(p => p.Path == "v2").Result.Sessions, s => s.Activity == nameof(WorkoutActivityType.Walking));
        var walk = new MixedActivityScheduleSessionV020((int)WorkoutActivityType.Walking, DayOfWeek.Tuesday, 20, false);
        var envelope = new StrengthPlanPreviewResponseV020("fixture", "1", "1", "Feasible", 0, [], [], [], [],
            new([walk], [], []))
        { GenerationV2 = new("Feasible", "1", "1", "fixture", 0, "", [], [], []) };
        var projected = GenerationPlanV2Mapper.ForCanonicalUse(envelope);
        Assert.NotSame(envelope, projected);
        Assert.Contains(projected.MixedActivitySchedule!.Sessions, x => x.ActivityTypeId == walk.ActivityTypeId && x.Weekday == walk.Weekday);
        Assert.DoesNotContain(projected.Sessions, s => s.Slots.Any(x => x.ExerciseId.HasValue));
        var none = envelope with { GenerationV2 = null };
        Assert.Same(none, GenerationPlanV2Mapper.ForCanonicalUse(none));
    }

    [Fact]
    public void TinyCatalogOutcomes()
    {
        Assert.All(TinyCatalogCases.All, t => Assert.Equal(t.Expected, OutcomeClassifier.For(t).Class));
        var fault = GenerationPaths.Capture(() => throw new InvalidOperationException("synthetic fault"));
        var impossible = new Scenario(UserGoal.Strength, Exclusions: ExclusionAnswer.All);
        Assert.Equal("unresolved", OutcomeClassifier.For(impossible, fault, "v2").Class);
        Assert.Equal(new[] { "InvalidOperationException" }, fault.Codes);
        Assert.Equal("unresolved", OutcomeClassifier.For(new(UserGoal.Strength),
            new("Limited", "constructed", [], [], false, false), "v2").Class);
        var badGear = new Observation("Feasible", "constructed", [],
            [new("GeneralStrength", DayOfWeek.Monday, 10, [TinyCatalogCases.MachinePress])], true, false);
        Assert.Equal("unsafe-output", OutcomeClassifier.For(new(UserGoal.Strength, Equipment: EquipmentAnswer.None), badGear, "v2").Class);
        Assert.Equal("safe-refusal", OutcomeClassifier.Decide(false, true, false, true, false, false, false, "", "explicit-stop").Class);
    }

    [Fact]
    public void FinalMatrixHasNoUnsafeFalseUnsolvedEmptyOrOverCapOutcome()
    {
        var cases = BaselineReport.Run();
        var paths = cases.SelectMany(c => c.Paths).ToArray();
        Assert.Equal(ScenarioSet.Size * 3, paths.Length);
        Assert.DoesNotContain(paths, p => p.Verdict.Class == "unsafe-output");
        Assert.DoesNotContain(paths, p => p.Verdict.Class == "solver-miss");
        Assert.DoesNotContain(paths, p => p.Verdict.Reason == "ReturnedEstimateExceedsCap");
        Assert.DoesNotContain(paths, p => p.Output.Status == "Fault");

        static ObservedSession[] Active(Observation output) =>
            output.Sessions.Where(session => session.Exercises.Length > 0).ToArray();
        // No empty success: an offered or usable result always carries at least one exercise.
        Assert.DoesNotContain(paths, p => p.Verdict.Class is "usable" or "reduced" && Active(p.Output).Length == 0);
        Assert.DoesNotContain(paths, p => p.Output.Status == "Feasible" && Active(p.Output).Length == 0);
        Assert.DoesNotContain(paths, p => p.Output.Status == "Limited" && p.Output.OffersStrength &&
            Active(p.Output).Length == 0);
        // No mandatory follow-up decision on an offered result, and every known-feasible witness stays usable.
        Assert.All(paths.Where(p => Active(p.Output).Length > 0),
            p => Assert.True(p.Output.ExplicitDecisions is null or 0));
        Assert.All(paths.Where(p => p.IndependentPositiveWitness is not null),
            p => Assert.Contains(p.Verdict.Class, new[] { "usable", "reduced" }));
        // Every unsolved case carries a typed reason.
        var unsolved = paths.Where(p => p.Verdict.Class is "safe-refusal" or "impossible" or "solver-miss" or "unresolved").ToArray();
        Assert.NotEmpty(unsolved);
        Assert.All(unsolved, p => Assert.False(string.IsNullOrWhiteSpace(p.Verdict.Reason)));
    }

    [Fact]
    public void DeterministicReplay()
    {
        var full = BaselineReport.Run();
        var id = Environment.GetEnvironmentVariable("MC_TRAINING_PROFILE_ID") ?? full[^1].Id;
        var expected = full.Single(c => c.Id == id);
        var actual = BaselineReport.Evaluate(ScenarioSet.Replay(id));
        Assert.Equal(BaselineReport.Json(expected), BaselineReport.Json(actual));
        Console.WriteLine($"Replayed {id}: {string.Join(", ", actual.Paths.Select(p => p.Path + ":" + p.Verdict.Class))}");
    }

    [Fact]
    public void ExportBaseline()
    {
        var start = Stopwatch.StartNew();
        var rows = BaselineReport.Run();
        var json = BaselineReport.Export(rows);
        Assert.Equal(ScenarioSet.Size * 3, rows.Sum(c => c.Paths.Length));
        var path = Environment.GetEnvironmentVariable("MC_TRAINING_BASELINE_OUT");
        if (!string.IsNullOrEmpty(path))
        {
            Assert.True(Path.IsPathFullyQualified(path), "Supply an explicit absolute export path.");
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(Encoding.UTF8.GetBytes(json));
        }
        Console.WriteLine($"Baseline emission {start.Elapsed.TotalMilliseconds:F0} ms (not session duration/start latency); {rows[0].Id}");
    }
}
