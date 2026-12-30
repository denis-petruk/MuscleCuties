using System.Diagnostics;
using System.Text.RegularExpressions;
using MuscleCuties.Core.Domain.Health;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Domain.Workout.Planning.V2;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using static System.DayOfWeek;

namespace MuscleCuties.Core.Tests.V2;

public sealed class WeeklyGoalCompositionTests
{
    private static readonly DateOnly Today = new(2026, 11, 16); // Monday
    private static readonly DayOfWeek[] MonToFri = [Monday, Tuesday, Wednesday, Thursday, Friday];
    private static readonly DayOfWeek[] MonToSun = Enum.GetValues<DayOfWeek>();

    private static WorkoutGenerationInputV2 Base(params DayOfWeek[] days) =>
        WorkoutGenerationEngineV2Tests.CreateBaseInput(days, TrainingFocus.Balanced, StrengthStyleV2.GeneralStrength);

    private static WorkoutGenerationInputV2 Base(DayOfWeek[] days, TrainingFocus focus,
        StrengthStyleV2 style = StrengthStyleV2.GeneralStrength,
        TrainingExperienceLevel experience = TrainingExperienceLevel.Beginner) =>
        WorkoutGenerationEngineV2Tests.CreateBaseInput(days, focus, style, experience);

    private static ExerciseCatalogItemV2 Lunge => new(
        14, "Walking Lunge", MovementPattern.Lunge,
        [ExerciseMuscleContributionV2.Direct(MuscleGroupV2.Quadriceps),
         ExerciseMuscleContributionV2.Indirect(MuscleGroupV2.GluteusMaximus)],
        new HashSet<ExerciseEquipmentKind> { ExerciseEquipmentKind.Dumbbell },
        new HashSet<TrainingExperienceLevel>
        {
            TrainingExperienceLevel.Beginner, TrainingExperienceLevel.Intermediate, TrainingExperienceLevel.Advanced
        },
        InjuryFlag.None, IsCompound: true, IsUnilateral: true, IsBodyweightOnly: false,
        SetupMinutes: 1.0m, SecondsPerRep: 3, MinimumLoadIncrementKg: 2.5m);

    private static ObservedSetRecordV2[] ObservedSetsFor(int daysAgo, int exercise, string slot,
        int actualSets, int requiredSets, decimal load = 30m)
    {
        var id = Guid.NewGuid();
        var day = Today.AddDays(-daysAgo);
        var link = new ObservedPrescriptionV2(Guid.NewGuid(), slot, requiredSets, 8);
        return Enumerable.Range(1, actualSets).Select(number => new ObservedSetRecordV2(
            id, exercise, day, new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero),
            number, SetKindV2.Working, 8, load, 3) { Prescription = link }).ToArray();
    }

    private static ObservedSetRecordV2[] LinkedSets(int daysAgo, int actualSets, int requiredSets,
        decimal load = 25m, int exercise = 2, int fatigue = 3)
    {
        var id = Guid.NewGuid();
        var day = Today.AddDays(-daysAgo);
        var link = new ObservedPrescriptionV2(Guid.NewGuid(), "v2-leg-press", requiredSets, 8);
        return Enumerable.Range(1, actualSets).Select(number => new ObservedSetRecordV2(
            id, exercise, day, new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero),
            number, SetKindV2.Working, 8, load, fatigue) { Prescription = link }).ToArray();
    }

    private static WorkoutGenerationInputV2 PriorityInput(TrainingFocus focus, int minutes,
        bool includeLunge = true, bool poorReadiness = false)
    {
        var input = Base([Monday, Wednesday, Friday], focus, StrengthStyleV2.GeneralStrength,
            TrainingExperienceLevel.Intermediate) with
        {
            RequestedStrengthDaysPerWeek = 3,
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>
            {
                [WorkoutActivityType.GeneralStrength] = minutes
            }
        };
        if (includeLunge)
            input = input with { Catalog = [.. input.Catalog, Lunge] };
        if (poorReadiness)
            input = input with
            {
                DailyReadiness = new DailyReadinessInputV2(EnergyLevel: 1, FatigueLevel: 3, SleepQuality: 1, SleepHours: 5.5m)
            };
        return input;
    }

    private static int PhysicalWorkingSets(WorkoutGenerationResultV2 result) =>
        result.AdaptedSessions.SelectMany(session => session.Exercises).Sum(exercise => exercise.WorkingSets);

    private static decimal DirectSets(WorkoutGenerationInputV2 input, WorkoutGenerationResultV2 result,
        MuscleGroupV2 muscle)
    {
        var catalog = input.Catalog.ToDictionary(item => item.ExerciseId);
        return result.AdaptedSessions.SelectMany(session => session.Exercises).Sum(exercise =>
        {
            var credit = catalog[exercise.ExerciseId].MuscleContributions
                .Where(contribution => contribution.Muscle == muscle &&
                    contribution.Kind == MuscleContributionKind.Direct && contribution.CreditPerWorkingSet > 0m)
                .Select(contribution => contribution.CreditPerWorkingSet)
                .DefaultIfEmpty(0m).Max();
            return exercise.WorkingSets * credit;
        });
    }

    private static HashSet<MuscleGroupV2> MuscleGroups(WorkoutGenerationInputV2 input,
        PlannedSessionV2 session)
    {
        var catalog = input.Catalog.ToDictionary(item => item.ExerciseId);
        return session.Exercises
            .Where(exercise => catalog.ContainsKey(exercise.ExerciseId) &&
                catalog[exercise.ExerciseId].HasReviewedMuscleContributions)
            .SelectMany(exercise => catalog[exercise.ExerciseId].MuscleContributions
                .Where(contribution => contribution.CreditPerWorkingSet > 0m)
                .Select(contribution => contribution.Muscle))
            .ToHashSet();
    }

    private static void AssertNoConsecutiveOverlap(WorkoutGenerationInputV2 input,
        WorkoutGenerationResultV2 result)
    {
        var sessions = result.AdaptedSessions.Where(session => session.Exercises.Count > 0).ToArray();
        Assert.Equal(sessions.Length, sessions.Select(session => session.Weekday).Distinct().Count());
        foreach (var first in sessions)
        foreach (var second in sessions)
        {
            if ((int)first.Weekday != (int)second.Weekday &&
                ((int)first.Weekday + 1) % 7 == (int)second.Weekday)
                Assert.Empty(MuscleGroups(input, first).Intersect(MuscleGroups(input, second)));
        }
    }

    // Independent circular-gap oracle over DayOfWeek numeric order (Sunday = 0 .. Saturday = 6).
    private static long GapPenalty(IEnumerable<DayOfWeek> days)
    {
        var selected = days.Distinct().OrderBy(day => (int)day).ToArray();
        long total = 0;
        for (var index = 0; index < selected.Length; index++)
        {
            var next = selected[(index + 1) % selected.Length];
            var gap = (int)next - (int)selected[index];
            if (gap <= 0) gap += 7;
            var error = (long)gap * selected.Length - 7;
            total += error * error;
        }
        return total;
    }

    [Fact]
    public void RealCalendarGapsPreferTueSunOverMonTueAndMondayFirstTieBreak()
    {
        var first = Base(Monday, Tuesday, Sunday) with { RequestedStrengthDaysPerWeek = 2 };
        var result = WorkoutGenerationEngineV2.Generate(first);

        Assert.Equal([Tuesday, Sunday], result.AdaptedSessions.Select(session => session.Weekday).ToArray());
        Assert.Equal([Today.AddDays(1), Today.AddDays(6)],
            result.AdaptedSessions.Select(session => session.LocalDate).ToArray());
        Assert.Equal(18L, GapPenalty(result.AdaptedSessions.Select(session => session.Weekday)));
        Assert.Equal(50L, GapPenalty([Monday, Tuesday]));
        Assert.Equal(18L, GapPenalty([Tuesday, Sunday]));
        var pairs = new[] { (Monday, Tuesday), (Monday, Sunday), (Tuesday, Sunday) };
        Assert.Equal(18L, pairs.Min(pair => GapPenalty([pair.Item1, pair.Item2])));
        var back = result.CoverageSummary!.Muscles.Single(muscle => muscle.Muscle == MuscleGroupV2.Back);
        Assert.True(back.MeaningfulDirectDays >= 2);
        Assert.Null(back.ExposureShortfall);

        var control = Base(Monday, Tuesday, Thursday, Sunday) with { RequestedStrengthDaysPerWeek = 2 };
        var spaced = WorkoutGenerationEngineV2.Generate(control);
        Assert.Equal([Monday, Thursday], spaced.AdaptedSessions.Select(session => session.Weekday).ToArray());
        Assert.Equal(2L, GapPenalty(spaced.AdaptedSessions.Select(session => session.Weekday)));
        Assert.Equal(2L, GapPenalty([Thursday, Sunday]));
        Assert.Equal(2L, new[] { (Monday, Tuesday), (Monday, Thursday), (Monday, Sunday),
            (Tuesday, Thursday), (Tuesday, Sunday), (Thursday, Sunday) }.Min(pair => GapPenalty([pair.Item1, pair.Item2])));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ExplicitCountWithinAvailabilityIsACompatibleCeiling(int count)
    {
        var input = Base(MonToFri, TrainingFocus.Balanced, experience: TrainingExperienceLevel.Intermediate) with
        {
            RequestedStrengthDaysPerWeek = count
        };
        var result = WorkoutGenerationEngineV2.Generate(input);

        Assert.NotEqual(WorkoutGenerationStatusV2.InvalidInput, result.Status);
        Assert.NotEqual(WorkoutGenerationStatusV2.SafetyBlocked, result.Status);
        Assert.Equal(count, result.AdaptedSessions.Count);
        Assert.Equal(count, result.CoverageSummary!.StrengthOccurrences);
        Assert.All(result.AdaptedSessions, session =>
        {
            Assert.Contains(session.Weekday, MonToFri);
            Assert.InRange(session.LocalDate, Today, Today.AddDays(6));
            Assert.True(session.EstimatedTotalMinutes <= 90m);
            Assert.NotEmpty(session.Exercises);
        });
        Assert.Equal(result.AdaptedSessions.Count,
            result.AdaptedSessions.Select(session => session.LocalDate).Distinct().Count());
        Assert.Equal(PhysicalWorkingSets(result), result.CoverageSummary.TotalPhysicalWorkingSets);
        var family = count switch
        {
            4 => "UpperLower",
            >= 5 => "Distributed",
            _ => "RotatingFullBody"
        };
        Assert.Contains($"WeeklySplit:{family}", result.RuleTrace);
        if (count == 1)
        {
            Assert.Contains(WorkoutGenerationEngineV2.OneDayFullBodyAdvisoryCode, result.AdvisoryCodes);
        }
        else
        {
            foreach (var muscle in new[] { MuscleGroupV2.Back, MuscleGroupV2.Chest,
                         MuscleGroupV2.GluteusMaximus, MuscleGroupV2.Quadriceps })
            {
                var entry = result.CoverageSummary.Muscles.Single(item => item.Muscle == muscle);
                Assert.True(entry.MeaningfulDirectDays >= 2, $"{muscle} has {entry.MeaningfulDirectDays} exposures.");
                Assert.Null(entry.ExposureShortfall);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void InvalidRequestedCountIsRejectedInsteadOfEscalated(int count)
    {
        var input = Base(MonToFri) with { RequestedStrengthDaysPerWeek = count };
        var result = WorkoutGenerationEngineV2.Generate(input);

        Assert.Equal(WorkoutGenerationStatusV2.InvalidInput, result.Status);
        Assert.Contains("InvalidStrengthDayCount", result.LimitationCodes);
        Assert.Empty(result.AdaptedSessions);
    }

    [Fact]
    public void SingleDayStillAttemptsFullBodyAndExplainsSecondExposureGap()
    {
        var input = Base(Monday) with { RequestedStrengthDaysPerWeek = 1 };
        var result = WorkoutGenerationEngineV2.Generate(input);

        var session = Assert.Single(result.AdaptedSessions);
        Assert.Equal(Monday, session.Weekday);
        Assert.Equal(Today, session.LocalDate);
        Assert.Contains(session.Exercises, exercise => exercise.Pattern is MovementPattern.SquatPattern or MovementPattern.Lunge);
        Assert.Contains(session.Exercises, exercise => exercise.Pattern is MovementPattern.HorizontalPush or MovementPattern.VerticalPush);
        Assert.Contains(session.Exercises, exercise => exercise.Pattern is MovementPattern.HorizontalPull or MovementPattern.VerticalPull);
        Assert.Contains(WorkoutGenerationEngineV2.OneDayFullBodyAdvisoryCode, result.AdvisoryCodes);
        Assert.NotEqual(WorkoutGenerationStatusV2.InvalidInput, result.Status);
        Assert.NotEqual(WorkoutGenerationStatusV2.SafetyBlocked, result.Status);
        var back = result.CoverageSummary!.Muscles.Single(muscle => muscle.Muscle == MuscleGroupV2.Back);
        Assert.Equal(1, back.MeaningfulDirectDays);
        Assert.Equal(ExposureShortfallV2.FewerThanTwoDeliveredOccurrences, back.ExposureShortfall);
    }

    [Theory]
    [InlineData(TrainingExperienceLevel.Beginner, 3)]
    [InlineData(TrainingExperienceLevel.Intermediate, 4)]
    [InlineData(TrainingExperienceLevel.Advanced, 5)]
    public void MissingCountKeepsTierDefaultAndNeverFillsEveryAvailableDay(
        TrainingExperienceLevel experience, int expected)
    {
        var input = Base(MonToSun, TrainingFocus.Balanced, experience: experience);
        var result = WorkoutGenerationEngineV2.Generate(input);

        Assert.Equal(expected, result.AdaptedSessions.Count);
        Assert.True(result.AdaptedSessions.Count < MonToSun.Length);
        Assert.All(result.AdaptedSessions, session =>
        {
            Assert.Contains(session.Weekday, MonToSun);
            Assert.InRange(session.LocalDate, Today, Today.AddDays(6));
        });
        AssertNoConsecutiveOverlap(input, result);
    }

    [Fact]
    public void ReturningMissingCountStartsWithTwoSessions()
    {
        var input = Base(MonToFri, TrainingFocus.Balanced, experience: TrainingExperienceLevel.Intermediate) with
        {
            IsReturningAfterDetraining = true
        };

        var result = WorkoutGenerationEngineV2.Generate(input);

        Assert.Equal(2, result.AdaptedSessions.Count);
        AssertNoConsecutiveOverlap(input, result);
    }

    [Fact]
    public void AdjacentDifferentMuscleLoadsArePermittedAndHostileRecoveryIsRejected()
    {
        var fourDays = Base([Monday, Tuesday, Thursday, Friday], TrainingFocus.Balanced,
            experience: TrainingExperienceLevel.Intermediate) with { RequestedStrengthDaysPerWeek = 4 };
        var fourDayResult = WorkoutGenerationEngineV2.Generate(fourDays);
        Assert.Equal(4, fourDayResult.AdaptedSessions.Count);
        Assert.Contains("WeeklySplit:UpperLower", fourDayResult.RuleTrace);
        AssertNoConsecutiveOverlap(fourDays, fourDayResult);
        Assert.Equal([Monday, Tuesday, Thursday, Friday],
            fourDayResult.AdaptedSessions.Select(session => session.Weekday).ToArray());

        var hostile = Base(Monday, Tuesday, Wednesday) with { RequestedStrengthDaysPerWeek = 3 };
        var hostileResult = WorkoutGenerationEngineV2.Generate(hostile);
        Assert.Equal(2, hostileResult.AdaptedSessions.Count);
        Assert.Equal([Monday, Wednesday], hostileResult.AdaptedSessions.Select(session => session.Weekday).ToArray());
        Assert.Contains(StrengthScheduleAssignmentRule.SessionsReducedForMuscleRecovery, hostileResult.AdvisoryCodes);
        AssertNoConsecutiveOverlap(hostile, hostileResult);

        var boundary = Base(Sunday, Monday) with { RequestedStrengthDaysPerWeek = 2 };
        var boundaryResult = WorkoutGenerationEngineV2.Generate(boundary);
        Assert.Single(boundaryResult.AdaptedSessions);
        Assert.Equal(Monday, boundaryResult.AdaptedSessions[0].Weekday);
        Assert.Contains(StrengthScheduleAssignmentRule.SessionsReducedForMuscleRecovery, boundaryResult.AdvisoryCodes);

        var weekend = Base(Saturday, Sunday) with { RequestedStrengthDaysPerWeek = 2 };
        var weekendResult = WorkoutGenerationEngineV2.Generate(weekend);
        Assert.Single(weekendResult.AdaptedSessions);
        Assert.Equal(Saturday, weekendResult.AdaptedSessions[0].Weekday);
        Assert.Contains(StrengthScheduleAssignmentRule.SessionsReducedForMuscleRecovery, weekendResult.AdvisoryCodes);
    }

    [Fact]
    public void AdjacentUnreviewedMuscleDataIsRejectedWithoutBlockingSingleSession()
    {
        var input = Base(Monday, Tuesday) with { RequestedStrengthDaysPerWeek = 2 };
        input = input with
        {
            Catalog = input.Catalog.Select(item => item with { HasReviewedMuscleContributions = false }).ToArray()
        };

        var result = WorkoutGenerationEngineV2.Generate(input);

        var session = Assert.Single(result.AdaptedSessions);
        Assert.Equal(Monday, session.Weekday);
        Assert.NotEmpty(session.Exercises);
        Assert.Equal(PhysicalWorkingSets(result), result.CoverageSummary!.UnattributedPhysicalWorkingSets);
        Assert.All(result.CoverageSummary.Muscles, muscle => Assert.Equal(0m, muscle.DirectSets));
    }

    [Fact]
    public void FiveLawfulShortBeginnerDaysDifferFromRestrictedVariants()
    {
        var input = Base(MonToFri) with
        {
            RequestedStrengthDaysPerWeek = 5,
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>
            {
                [WorkoutActivityType.GeneralStrength] = 20
            }
        };
        var result = WorkoutGenerationEngineV2.Generate(input);

        Assert.Equal(5, result.AdaptedSessions.Count);
        Assert.Equal(MonToFri, result.AdaptedSessions.Select(session => session.Weekday).ToArray());
        Assert.All(result.AdaptedSessions, session =>
        {
            Assert.True(session.EstimatedTotalMinutes <= 20m);
            Assert.NotEmpty(session.Exercises);
        });
        Assert.Equal(5, result.CoverageSummary!.StrengthOccurrences);
        Assert.Equal(PhysicalWorkingSets(result), result.CoverageSummary.TotalPhysicalWorkingSets);
        Assert.Contains(WorkoutGenerationEngineV2.PartialCoverageTimeLimitedCode, result.LimitationCodes);
        AssertNoConsecutiveOverlap(input, result);

        var lowerOnly = input with
        {
            Catalog = input.Catalog.Where(item => item.Pattern is not (MovementPattern.HorizontalPush or
                MovementPattern.VerticalPush or MovementPattern.VerticalPull or MovementPattern.HorizontalPull or
                MovementPattern.RearDelt or MovementPattern.LateralRaise or MovementPattern.ElbowFlexion or
                MovementPattern.ElbowExtension)).ToArray()
        };
        var restricted = WorkoutGenerationEngineV2.Generate(lowerOnly);
        Assert.Equal(3, restricted.AdaptedSessions.Count);
        Assert.Equal([Monday, Wednesday, Friday],
            restricted.AdaptedSessions.Select(session => session.Weekday).ToArray());
        Assert.Contains(StrengthScheduleAssignmentRule.SessionsReducedForMuscleRecovery, restricted.AdvisoryCodes);
        Assert.All(restricted.AdaptedSessions, session => Assert.True(session.EstimatedTotalMinutes <= 20m));
        AssertNoConsecutiveOverlap(lowerOnly, restricted);

        var tooShort = input with
        {
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>
            {
                [WorkoutActivityType.GeneralStrength] = 8
            }
        };
        var exhausted = WorkoutGenerationEngineV2.Generate(tooShort);
        Assert.Empty(exhausted.AdaptedSessions);
        Assert.Null(exhausted.CoverageSummary);
        Assert.Equal(WorkoutGenerationStatusV2.Limited, exhausted.Status);
        Assert.Contains(WorkoutGenerationEngineV2.PartialCoverageTimeLimitedCode, exhausted.LimitationCodes);
        Assert.DoesNotContain(exhausted.AdaptedSessions, session => session.AttachedFinisher is not null);
    }

    [Theory]
    [InlineData(Monday)]
    [InlineData(Tuesday)]
    [InlineData(Wednesday)]
    [InlineData(Thursday)]
    [InlineData(Friday)]
    [InlineData(Saturday)]
    [InlineData(Sunday)]
    public void FiveWeekdaysKeepFiveSessionsWhicheverDayThePlanStarts(DayOfWeek start)
    {
        var input = Base(MonToFri, TrainingFocus.Balanced, experience: TrainingExperienceLevel.Advanced) with
        {
            AccountLocalDate = Today.AddDays(((int)start - (int)Today.DayOfWeek + 7) % 7)
        };
        Assert.Equal(start, input.AccountLocalDate.DayOfWeek);

        var result = WorkoutGenerationEngineV2.Generate(input);

        Assert.Equal(5, result.AdaptedSessions.Count);
        Assert.Equal(MonToFri, result.AdaptedSessions.Select(session => session.Weekday).Order().ToArray());
        Assert.DoesNotContain(StrengthScheduleAssignmentRule.SessionsReducedForMuscleRecovery, result.AdvisoryCodes);
        AssertNoConsecutiveOverlap(input, result);
    }

    [Fact]
    public void ForbiddenDaysAreRespectedAndPermutedCatalogKeepsPlanAndBoundedSearch()
    {
        var allowed = Base(Monday, Wednesday, Friday) with { RequestedStrengthDaysPerWeek = 2 };
        var result = WorkoutGenerationEngineV2.Generate(allowed);
        Assert.Equal([Monday, Friday], result.AdaptedSessions.Select(session => session.Weekday).ToArray());
        Assert.All(result.AdaptedSessions, session =>
            Assert.Contains(session.LocalDate.DayOfWeek, new[] { Monday, Wednesday, Friday }));
        Assert.DoesNotContain(result.AdaptedSessions, session =>
            session.LocalDate == Today.AddDays(1) || session.LocalDate == Today.AddDays(3) ||
            session.LocalDate == Today.AddDays(5) || session.LocalDate == Today.AddDays(6));

        var wide = Base(MonToSun, TrainingFocus.Balanced, experience: TrainingExperienceLevel.Intermediate) with
        {
            RequestedStrengthDaysPerWeek = 5,
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>
            {
                [WorkoutActivityType.GeneralStrength] = 60
            }
        };
        var stopwatch = Stopwatch.StartNew();
        var baseline = WorkoutGenerationEngineV2.Generate(wide);
        stopwatch.Stop();
        Assert.Equal(5, baseline.AdaptedSessions.Count);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Generation took {stopwatch.Elapsed}.");

        var permuted = wide with { Catalog = FixedShuffle(wide.Catalog, seed: 20261116u) };
        Assert.NotEqual(wide.Catalog.Select(item => item.ExerciseId),
            permuted.Catalog.Select(item => item.ExerciseId));
        var shuffled = WorkoutGenerationEngineV2.Generate(permuted);
        Assert.Equal(baseline.NormalizedPrescriptionHash, shuffled.NormalizedPrescriptionHash);
        Assert.Equal(baseline.AdaptedSessions.Select(session => (session.Weekday, session.LocalDate)),
            shuffled.AdaptedSessions.Select(session => (session.Weekday, session.LocalDate)));

        var trace = baseline.RuleTrace.Single(line => line.StartsWith("WeekCandidates:", StringComparison.Ordinal));
        var match = Regex.Match(trace, @"^WeekCandidates:(\d+);Templates:(\d+)$");
        Assert.True(match.Success, trace);
        var candidates = int.Parse(match.Groups[1].Value);
        var templates = int.Parse(match.Groups[2].Value);
        Assert.InRange(candidates, 1, 189);
        Assert.InRange(templates, 1, candidates);
    }

    [Fact]
    public void BalancedAndGluteFocusDifferInOrderProtectedWorkAndOptionalAbduction()
    {
        foreach (var minutes in new[] { 90, 35 })
        {
            var balancedInput = PriorityInput(TrainingFocus.Balanced, minutes);
            var gluteInput = PriorityInput(TrainingFocus.GluteSpecialization, minutes);
            var balanced = WorkoutGenerationEngineV2.Generate(balancedInput);
            var glute = WorkoutGenerationEngineV2.Generate(gluteInput);

            Assert.All(balanced.AdaptedSessions.Concat(glute.AdaptedSessions), session =>
            {
                Assert.True(session.EstimatedTotalMinutes <= minutes, $"{session.EstimatedTotalMinutes} > {minutes}");
                Assert.NotEmpty(session.Exercises);
            });
            Assert.Equal(PhysicalWorkingSets(balanced), balanced.CoverageSummary!.TotalPhysicalWorkingSets);
            Assert.Equal(PhysicalWorkingSets(glute), glute.CoverageSummary!.TotalPhysicalWorkingSets);
            Assert.Equal(DirectSets(balancedInput, balanced, MuscleGroupV2.GluteusMaximus),
                balanced.CoverageSummary.Muscles.Single(muscle => muscle.Muscle == MuscleGroupV2.GluteusMaximus).DirectSets);
            Assert.Equal(DirectSets(gluteInput, glute, MuscleGroupV2.GluteusMaximus),
                glute.CoverageSummary.Muscles.Single(muscle => muscle.Muscle == MuscleGroupV2.GluteusMaximus).DirectSets);

            var gluteFirst = glute.AdaptedSessions[0];
            var balancedFirst = balanced.AdaptedSessions[0];
            Assert.Equal(MovementPattern.HipThrust, gluteFirst.Exercises[0].Pattern);
            Assert.Contains(gluteFirst.Exercises, exercise => exercise.Pattern == MovementPattern.HipAbduction);
            Assert.True(glute.CoverageSummary.CoversDirectHipAbduction);
            Assert.Equal(MovementPattern.SquatPattern, balancedFirst.Exercises[0].Pattern);
            Assert.DoesNotContain(balanced.AdaptedSessions.SelectMany(session => session.Exercises),
                exercise => exercise.Pattern == MovementPattern.HipAbduction);
            Assert.False(balanced.CoverageSummary.CoversDirectHipAbduction);

            foreach (var plan in new[] { balanced, glute })
            {
                var exercises = plan.AdaptedSessions.SelectMany(session => session.Exercises).ToArray();
                var summary = plan.CoverageSummary!;
                Assert.Contains(exercises, exercise => exercise.Pattern is MovementPattern.HipThrust or MovementPattern.HipHinge);
                Assert.Contains(exercises, exercise => exercise.Pattern is MovementPattern.SquatPattern or MovementPattern.Lunge);
                Assert.Contains(exercises, exercise => exercise.Pattern == MovementPattern.Lunge);
                Assert.True(summary.CoversKneeDominant);
                Assert.True(summary.CoversHipExtension);
            }
        }

        var tired = WorkoutGenerationEngineV2.Generate(PriorityInput(TrainingFocus.GluteSpecialization, 90,
            poorReadiness: true));
        Assert.True(tired.ReadinessAdaptationApplied);
        Assert.Equal(MovementPattern.HipThrust, tired.AdaptedSessions[0].Exercises[0].Pattern);
        Assert.Contains(tired.AdaptedSessions[0].Exercises, exercise => exercise.Pattern == MovementPattern.HipAbduction);
        Assert.Equal(PhysicalWorkingSets(tired), tired.CoverageSummary!.TotalPhysicalWorkingSets);

        var gluteCatalogs = PriorityInput(TrainingFocus.GluteSpecialization, 90).Catalog;
        var noAbductionInput = PriorityInput(TrainingFocus.GluteSpecialization, 90) with
        {
            Catalog = gluteCatalogs.Where(item => item.Pattern != MovementPattern.HipAbduction).ToArray()
        };
        var noAbduction = WorkoutGenerationEngineV2.Generate(noAbductionInput);
        Assert.NotEqual(WorkoutGenerationStatusV2.SafetyBlocked, noAbduction.Status);
        Assert.NotEqual(WorkoutGenerationStatusV2.InvalidInput, noAbduction.Status);
        Assert.NotEmpty(noAbduction.AdaptedSessions);
        Assert.DoesNotContain(noAbduction.AdaptedSessions.SelectMany(session => session.Exercises),
            exercise => exercise.Pattern == MovementPattern.HipAbduction);
        Assert.Contains("WeeklyCoverageMissing_GluteFocusHipAbduction", noAbduction.AdvisoryCodes);
        Assert.Equal(PhysicalWorkingSets(noAbduction), noAbduction.CoverageSummary!.TotalPhysicalWorkingSets);

        var noHipExtensionInput = PriorityInput(TrainingFocus.GluteSpecialization, 90) with
        {
            Catalog = gluteCatalogs.Where(item =>
                item.Pattern is not (MovementPattern.HipThrust or MovementPattern.HipHinge)).ToArray()
        };
        var noHipExtension = WorkoutGenerationEngineV2.Generate(noHipExtensionInput);
        Assert.NotEqual(WorkoutGenerationStatusV2.SafetyBlocked, noHipExtension.Status);
        Assert.NotEqual(WorkoutGenerationStatusV2.InvalidInput, noHipExtension.Status);
        Assert.NotEmpty(noHipExtension.AdaptedSessions);
        Assert.DoesNotContain(noHipExtension.AdaptedSessions.SelectMany(session => session.Exercises),
            exercise => exercise.Pattern is MovementPattern.HipThrust or MovementPattern.HipHinge);
        Assert.False(noHipExtension.CoverageSummary!.CoversHipExtension);
        Assert.Contains(WeeklyMovementCoverageRule.MissingHipExtension, noHipExtension.AdvisoryCodes);
        Assert.Equal(PhysicalWorkingSets(noHipExtension), noHipExtension.CoverageSummary.TotalPhysicalWorkingSets);
    }

    [Fact]
    public void StableObservedVolumeIsKeptWhileRepeatedShortfallLowersDemandAndLoneShortfallDoesNot()
    {
        var stableInput = Base([Monday, Thursday]) with
        {
            RequestedStrengthDaysPerWeek = 2,
            PriorObservedSets = [.. LinkedSets(2, 3, 3), .. LinkedSets(5, 3, 3)]
        };
        var stable = WorkoutGenerationEngineV2.Generate(stableInput);
        var stableQuads = stable.CoverageSummary!.Muscles.Single(muscle => muscle.Muscle == MuscleGroupV2.Quadriceps);
        Assert.Equal(6m, stableQuads.DirectSets);
        Assert.Equal(6m, DirectSets(stableInput, stable, MuscleGroupV2.Quadriceps));
        Assert.Equal(PhysicalWorkingSets(stable), stable.CoverageSummary.TotalPhysicalWorkingSets);
        Assert.DoesNotContain(stable.LimitationCodes, code => code.StartsWith("WeeklyDirectVolumeAboveTarget:",
            StringComparison.Ordinal));

        var shortfallInput = Base([Monday, Thursday]) with
        {
            RequestedStrengthDaysPerWeek = 2,
            PriorObservedSets = [.. LinkedSets(2, 2, 3), .. LinkedSets(5, 2, 3)]
        };
        var shortfall = WorkoutGenerationEngineV2.Generate(shortfallInput);
        var shortfallQuads = shortfall.CoverageSummary!.Muscles.Single(muscle => muscle.Muscle == MuscleGroupV2.Quadriceps);
        Assert.Equal(4m, shortfallQuads.DirectSets);
        Assert.Equal(4m, DirectSets(shortfallInput, shortfall, MuscleGroupV2.Quadriceps));
        Assert.True(shortfallQuads.DirectSets < stableQuads.DirectSets);
        Assert.Contains("WeeklyDirectVolumeAboveTarget:Quadriceps", shortfall.LimitationCodes);
        Assert.DoesNotContain(shortfall.RuleTrace, line => line == "WeeklyDirectSetAdded:Quadriceps:2");
        Assert.All(shortfall.AdaptedSessions.SelectMany(session => session.Exercises)
                .Where(exercise => exercise.ExerciseId == 2),
            exercise => Assert.True(exercise.WorkingSets >= WorkoutPolicyV2.MinimumRoutineWorkingSetsPerExercise));
        Assert.Equal(PhysicalWorkingSets(shortfall), shortfall.CoverageSummary.TotalPhysicalWorkingSets);

        var loneInput = Base([Monday, Thursday]) with
        {
            RequestedStrengthDaysPerWeek = 2,
            PriorObservedSets = [.. LinkedSets(2, 2, 3), .. LinkedSets(5, 3, 3)]
        };
        var lone = WorkoutGenerationEngineV2.Generate(loneInput);
        var loneQuads = lone.CoverageSummary!.Muscles.Single(muscle => muscle.Muscle == MuscleGroupV2.Quadriceps);
        Assert.Equal(4m, loneQuads.DirectSets);
        Assert.DoesNotContain(lone.LimitationCodes, code => code.StartsWith("WeeklyDirectVolumeAboveTarget:",
            StringComparison.Ordinal));
        Assert.DoesNotContain(lone.RuleTrace, line => line == "WeeklyDirectSetAdded:Quadriceps:2");
    }

    [Fact]
    public void StableEvidenceDoesNotLowerPolicyMinimums()
    {
        var input = Base([Monday, Thursday]) with
        {
            RequestedStrengthDaysPerWeek = 2,
            PriorObservedSets =
            [
                .. ObservedSetsFor(2, 7, "v2-lat-pulldown", 2, 2),
                .. ObservedSetsFor(5, 7, "v2-lat-pulldown", 2, 2)
            ]
        };
        var result = WorkoutGenerationEngineV2.Generate(input);

        var policyFloor = WorkoutPolicyV2.GetWeeklyVolumeTarget(MuscleGroupV2.Back,
            TrainingExperienceLevel.Beginner, TrainingFocus.Balanced).MinimumSets;
        Assert.True(policyFloor > 4);
        Assert.Equal((decimal)policyFloor, DirectSets(input, result, MuscleGroupV2.Back));
        Assert.Contains("WeeklyDirectSetAdded:Back:7", result.RuleTrace);
        Assert.Equal(PhysicalWorkingSets(result), result.CoverageSummary!.TotalPhysicalWorkingSets);
    }

    [Fact]
    public void RepeatedShortfallZeroTargetKeepsExercisesInsteadOfEmptyingSessions()
    {
        var input = Base(Monday) with
        {
            RequestedStrengthDaysPerWeek = 1,
            Catalog = Base(Monday).Catalog.Where(item => item.ExerciseId == 10).ToArray(),
            PriorObservedSets =
            [
                .. ObservedSetsFor(2, 10, "v2-curl", 1, 5, 10m),
                .. ObservedSetsFor(5, 10, "v2-curl", 1, 5, 10m)
            ]
        };
        var result = WorkoutGenerationEngineV2.Generate(input);

        Assert.NotEqual(WorkoutGenerationStatusV2.InvalidInput, result.Status);
        var session = Assert.Single(result.AdaptedSessions);
        Assert.NotEmpty(session.Exercises);
        Assert.Contains("WeeklyDirectVolumeAboveTarget:Biceps", result.LimitationCodes);
        Assert.Equal(2m, DirectSets(input, result, MuscleGroupV2.Biceps));
        Assert.Equal(PhysicalWorkingSets(result), result.CoverageSummary!.TotalPhysicalWorkingSets);
    }

    [Fact]
    public void TimeReturningAndActiveRestrictionOverrideObservedDemandWithoutUnsafeWork()
    {
        var history = new[] { LinkedSets(2, 3, 3), LinkedSets(5, 3, 3) }.SelectMany(sets => sets).ToArray();

        var timedInput = Base([Monday, Thursday]) with
        {
            RequestedStrengthDaysPerWeek = 2,
            PriorObservedSets = history,
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>
            {
                [WorkoutActivityType.GeneralStrength] = 18
            }
        };
        var timed = WorkoutGenerationEngineV2.Generate(timedInput);
        Assert.All(timed.AdaptedSessions, session => Assert.True(session.EstimatedTotalMinutes <= 18m));
        Assert.Equal(4m, DirectSets(timedInput, timed, MuscleGroupV2.Quadriceps));
        Assert.Contains("WeeklyDirectVolumeBelowTarget:Quadriceps", timed.LimitationCodes);
        Assert.All(timed.AdaptedSessions, session => Assert.True(session.EstimatedTotalMinutes <= 18m));
        Assert.Contains(timed.RuleTrace, line => line.StartsWith("DurationTrimmedForBudget:", StringComparison.Ordinal));

        var returningInput = Base([Monday, Thursday]) with
        {
            RequestedStrengthDaysPerWeek = 2,
            PriorObservedSets = history,
            IsReturningAfterDetraining = true
        };
        var returning = WorkoutGenerationEngineV2.Generate(returningInput);
        Assert.Equal(4m, DirectSets(returningInput, returning, MuscleGroupV2.Quadriceps));
        Assert.DoesNotContain(returning.RuleTrace, line => line == "WeeklyDirectSetAdded:Quadriceps:2");
        Assert.All(returning.AdaptedSessions, session => Assert.NotEmpty(session.Exercises));

        var returningIntermediateInput = Base([Monday, Thursday], TrainingFocus.Balanced,
            experience: TrainingExperienceLevel.Intermediate) with
        {
            RequestedStrengthDaysPerWeek = 2,
            PriorObservedSets = history,
            IsReturningAfterDetraining = true
        };
        var returningIntermediate = WorkoutGenerationEngineV2.Generate(returningIntermediateInput);
        Assert.Equal(4m, DirectSets(returningIntermediateInput, returningIntermediate, MuscleGroupV2.Quadriceps));
        Assert.DoesNotContain(returningIntermediate.RuleTrace, line => line == "WeeklyDirectSetAdded:Quadriceps:2");

        var restrictedInput = Base([Monday, Thursday]) with
        {
            RequestedStrengthDaysPerWeek = 2,
            PriorObservedSets = history,
            ActivePainRestrictions =
            [
                new PainRestrictionV2(null, MovementPattern.SquatPattern, InjuryFlag.None, null, IsResolved: false)
            ]
        };
        var restricted = WorkoutGenerationEngineV2.Generate(restrictedInput);
        Assert.NotEqual(WorkoutGenerationStatusV2.SafetyBlocked, restricted.Status);
        Assert.NotEqual(WorkoutGenerationStatusV2.InvalidInput, restricted.Status);
        Assert.NotEmpty(restricted.AdaptedSessions);
        Assert.DoesNotContain(restricted.AdaptedSessions.SelectMany(session => session.Exercises),
            exercise => exercise.Pattern == MovementPattern.SquatPattern);
        Assert.Equal(0m, restricted.CoverageSummary!.Muscles.Single(muscle =>
            muscle.Muscle == MuscleGroupV2.Quadriceps).DirectSets);
        Assert.Equal(PhysicalWorkingSets(restricted), restricted.CoverageSummary.TotalPhysicalWorkingSets);
    }

    [Fact]
    public void OptionalWalkingStaysOutsideStrengthBudgetAndTotalStaysHonest()
    {
        const WorkoutActivityType walk = WorkoutActivityType.Walking;
        var input = Base([Monday, Thursday]) with
        {
            RequestedStrengthDaysPerWeek = 2,
            SelectedActivities = new HashSet<WorkoutActivityType> { WorkoutActivityType.GeneralStrength, walk },
            SessionDurationMinutesByActivity = new Dictionary<WorkoutActivityType, int>
            {
                [WorkoutActivityType.GeneralStrength] = 25,
                [walk] = 20
            }
        };
        var result = WorkoutGenerationEngineV2.Generate(input);

        Assert.Equal(2, result.AdaptedSessions.Count);
        var hosted = result.AdaptedSessions[0];
        Assert.Equal(walk, hosted.AttachedFinisher?.Activity);
        Assert.Equal(20, hosted.AttachedFinisher!.DurationMinutes);
        Assert.True(hosted.EstimatedTotalMinutes > 25m);
        Assert.True(hosted.EstimatedTotalMinutes - 20m <= 25m);
        Assert.Equal("GoalStrength", Assert.Single(result.AdvisoryCodes,
            code => code.StartsWith("Goal", StringComparison.Ordinal)));
        Assert.Contains("CardioAttachedAsPostStrengthFinisher", result.AdvisoryCodes);
        Assert.Equal(2, result.CoverageSummary!.StrengthOccurrences);
        Assert.Equal(PhysicalWorkingSets(result), result.CoverageSummary.TotalPhysicalWorkingSets);
        Assert.All(result.AdaptedSessions, session =>
        {
            var walkMinutes = session.AttachedFinisher?.Activity == walk
                ? session.AttachedFinisher.DurationMinutes : 0;
            Assert.True(session.EstimatedTotalMinutes - walkMinutes <= 25m);
        });
    }

    private static ExerciseCatalogItemV2[] FixedShuffle(IReadOnlyList<ExerciseCatalogItemV2> source, uint seed)
    {
        var items = source.ToArray();
        var state = seed;
        for (var index = items.Length - 1; index > 0; index--)
        {
            state = unchecked(state * 1664525u + 1013904223u);
            var swap = (int)(state % (uint)(index + 1));
            (items[index], items[swap]) = (items[swap], items[index]);
        }
        return items;
    }
}
