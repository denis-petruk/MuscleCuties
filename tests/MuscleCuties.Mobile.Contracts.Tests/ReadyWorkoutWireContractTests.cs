using System.Text.Json;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class ReadyWorkoutWireContractTests
{
    [Theory]
    [InlineData("Ready", "StartSession")]
    [InlineData("Adapted", "ViewSequence")]
    [InlineData("Adapted", "ViewNextDate")]
    [InlineData("NoFit", "ViewConstraints")]
    [InlineData("InvalidData", "ReviewInvalidData")]
    [InlineData("UnknownSafety", "ReviewSafety")]
    [InlineData("StaleSafety", "RevalidateSafety")]
    [InlineData("HardStop", "SafetyHold")]
    [InlineData("SearchFailure", "Retry")]
    [InlineData("ServiceUnavailable", "Retry")]
    public void SharedDecisionRoundTripsWithoutLosingActionOrNullDates(string outcome, string action)
    {
        var start = action == "StartSession"; var date = start || action == "ViewNextDate" ? new DateOnly(2026, 1, 5) : (DateOnly?)null;
        var reply = new ReadyWorkoutPreview(outcome, action, ["FixtureReason"], date,
            outcome is "Ready" or "Adapted" ? [new(1,date,10.25m,[new(71,
                [new("Working","StraightSets",8,12,null,0,3,"BodyweightZeroAddedLoad",0)],1,1,3)])] : []);
        var json = JsonSerializer.Serialize(reply, JsonSerializerOptions.Web);
        var result = JsonSerializer.Deserialize<ReadyWorkoutPreview>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(outcome, result.Outcome); Assert.Equal(action, result.NextAction);
        Assert.Equal(new[] { "FixtureReason" }, result.Reasons); Assert.Equal(date, result.NextPermittedDate);
        if (result.Sessions.Count == 0) Assert.False(start);
        else
        {
            var s = Assert.Single(result.Sessions); Assert.Equal(date, s.LocalDate);
            Assert.Equal(12, Assert.Single(Assert.Single(s.Movements).Sets).RepsMax);
        }
    }

    [Theory]
    [InlineData("GoalFatLoss")]
    [InlineData("GoalMuscleTone")]
    [InlineData("GoalStrength")]
    [InlineData("GoalMaintainHealth")]
    [InlineData("GoalPriorityLimited")]
    [InlineData("SelectedActivityFocus")]
    [InlineData("DefaultsApplied")]
    [InlineData("WeeklySequenceReduced")]
    [InlineData("PartialMovementCoverage")]
    [InlineData("StrengthDaysReduced")]
    [InlineData("FewerThanTwoDeliveredOccurrences")]
    [InlineData("InsufficientDeliveredDirectWork")]
    [InlineData("MissingReviewedAttribution")]
    [InlineData("BelowVolumeTarget")]
    public void StableReasonUsesExistingWireAndResolvesToPairedResourceKey(string code)
    {
        var original = new ReadyWorkoutPreview("Ready","ViewSequence",[code],null,[]);
        var result = JsonSerializer.Deserialize<ReadyWorkoutPreview>(JsonSerializer.Serialize(original, JsonSerializerOptions.Web),JsonSerializerOptions.Web)!;
        var reason = Assert.Single(result.Reasons);
        Assert.Equal("Workout_Generation_Reason_" + code,
            MuscleCuties.UI.ViewModels.Workout.StrengthPlanGenerationDisplayMapper.ScheduleReasonMessage(reason));
    }

    private sealed record LegacySession(int Sequence, DateOnly? LocalDate, decimal EstimatedMinutes,
        IReadOnlyList<ReadyWorkoutMovement> Movements, decimal PreparationSeconds, decimal CooldownSeconds, decimal FinisherSeconds);
    private sealed record LegacyPreview(string Outcome, string NextAction, IReadOnlyList<string> Reasons,
        DateOnly? NextPermittedDate, IReadOnlyList<LegacySession> Sessions);

    private static ReadyWorkoutSession DatedStrength(DateOnly? date, Guid? occurrence = null) => new(1, date, 10m,
        [new(71, [new("Working", "StraightSets", 8, 12, null, 0, 3, "BodyweightZeroAddedLoad", 0)], 1, 1, 3)],
        AcceptedOccurrenceId: occurrence);

    [Fact]
    public void WeeklyCoverageAndAcceptedIdentityAreAdditiveAndAbsentSummaryDiffersFromPresentZero()
    {
        var occasion = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var day = new DateOnly(2026, 1, 5);
        var zero = new WeeklyCoverageV020(0, 0,
            [new RegionCoverageV020("Back", 0m, 0m, 0, "FewerThanTwoDeliveredOccurrences")], 0, "2.1.0", "MC-CATALOG-V2.0");
        var preview = new ReadyWorkoutPreview("Ready", "StartSession", [], day, [DatedStrength(day, occasion)])
        {
            WeeklyCoverage = zero,
            SourceActivePlanId = plan,
            SourceActiveRevisionId = revision
        };
        var json = JsonSerializer.Serialize(preview, JsonSerializerOptions.Web);
        var decoded = JsonSerializer.Deserialize<ReadyWorkoutPreview>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(plan, decoded.SourceActivePlanId);
        Assert.Equal(revision, decoded.SourceActiveRevisionId);
        Assert.Equal(occasion, Assert.Single(decoded.Sessions).AcceptedOccurrenceId);
        Assert.NotNull(decoded.WeeklyCoverage);
        Assert.Equal(0, decoded.WeeklyCoverage!.StrengthOccurrences);
        Assert.Equal("FewerThanTwoDeliveredOccurrences", Assert.Single(decoded.WeeklyCoverage.Regions).GapReason);
        var legacy = JsonSerializer.Deserialize<LegacyPreview>(json, JsonSerializerOptions.Web)!;
        Assert.Equal("Ready", legacy.Outcome);
        Assert.Equal(day, Assert.Single(legacy.Sessions).LocalDate);

        var absent = new ReadyWorkoutPreview("NoFit", "ViewConstraints", ["RequestInvalid"], null, []);
        var absentJson = JsonSerializer.Serialize(absent, JsonSerializerOptions.Web);
        Assert.DoesNotContain("weeklyCoverage", absentJson);
        Assert.DoesNotContain("sourceActivePlanId", absentJson);
        Assert.DoesNotContain("sourceActiveRevisionId", absentJson);
        Assert.DoesNotContain("acceptedOccurrenceId", absentJson);
        var restored = JsonSerializer.Deserialize<ReadyWorkoutPreview>(absentJson, JsonSerializerOptions.Web)!;
        Assert.Null(restored.WeeklyCoverage);
        Assert.Null(restored.SourceActivePlanId);
        Assert.Null(restored.SourceActiveRevisionId);
        var empty = JsonSerializer.Deserialize<ReadyWorkoutPreview>(
            """{"outcome":"Adapted","nextAction":"ViewSequence","reasons":[],"sessions":[],"weeklyCoverage":{"strengthOccurrences":0,"physicalWorkingSets":0,"regions":[],"unattributedPhysicalWorkingSets":0,"policyVersion":"2.1.0","catalogVersion":"MC-CATALOG-V2.0"}}""",
            JsonSerializerOptions.Web)!;
        Assert.NotNull(empty.WeeklyCoverage);
        Assert.Equal(0, empty.WeeklyCoverage!.StrengthOccurrences);
        var oldJson = json.Replace(",\"acceptedOccurrenceId\":\"" + occasion + "\"", string.Empty);
        Assert.Equal("Ready", JsonSerializer.Deserialize<LegacyPreview>(oldJson, JsonSerializerOptions.Web)!.Outcome);
    }

    [Fact]
    public void UnavailableRequiredFieldsAndUndatedSequencesNeverAllowStartOrAcquireInventedIdentity()
    {
        var day = new DateOnly(2026, 1, 5);
        var valid = new ReadyWorkoutPreview("Ready", "StartSession", [], day, [DatedStrength(day)]);
        Assert.True(valid.CanStart(null));
        Assert.False((valid with { NextAction = "ViewSequence" }).CanStart(null));
        Assert.False((valid with { Outcome = "NoFit" }).CanStart(null));
        Assert.True((valid with { Outcome = "Adapted" }).CanStart(null));
        Assert.False((valid with { NextPermittedDate = null }).CanStart(null));
        Assert.False((valid with { Sessions = [] }).CanStart(null));
        Assert.False((valid with { Sessions = null! }).CanStart(null));
        Assert.False((valid with { Sessions = [DatedStrength(null)] }).CanStart(null));
        Assert.False((valid with { Sessions = [DatedStrength(day.AddDays(1))] }).CanStart(null));
        Assert.False((valid with { Sessions = [DatedStrength(day), DatedStrength(day) with { Sequence = 2 }] }).CanStart(null));
        Assert.False((valid with { Sessions = [DatedStrength(day) with { Movements = [] }] }).CanStart(null));
        var timed = valid with { Sessions = [new(1, day, 30, [], TimedActivity: new(9, 300, 1200, 300))] };
        Assert.False(timed.CanStart(null));
        Assert.True(timed.CanStart("1"));

        var malformed = JsonSerializer.Deserialize<ReadyWorkoutPreview>(
            """{"outcome":"Ready","nextAction":"StartSession","reasons":[],"nextPermittedDate":"2026-01-05"}""",
            JsonSerializerOptions.Web)!;
        Assert.Null(malformed.Sessions);
        Assert.False(malformed.CanStart(null));
        var noMovements = JsonSerializer.Deserialize<ReadyWorkoutPreview>(
            """{"outcome":"Ready","nextAction":"StartSession","reasons":[],"nextPermittedDate":"2026-01-05","sessions":[{"sequence":1,"localDate":"2026-01-05","estimatedMinutes":10}]}""",
            JsonSerializerOptions.Web)!;
        Assert.False(noMovements.CanStart(null));

        var undated = new ReadyWorkoutPreview("Adapted", "ViewSequence", ["WeeklySequenceReduced"], null,
            [DatedStrength(null) with { Sequence = 1 }, DatedStrength(null) with { Sequence = 2 }]);
        var json = JsonSerializer.Serialize(undated, JsonSerializerOptions.Web);
        Assert.DoesNotContain("acceptedOccurrenceId", json);
        var restored = JsonSerializer.Deserialize<ReadyWorkoutPreview>(json, JsonSerializerOptions.Web)!;
        Assert.Null(restored.NextPermittedDate);
        Assert.Null(restored.WeeklyCoverage);
        Assert.All(restored.Sessions, session =>
        {
            Assert.Null(session.LocalDate);
            Assert.Null(session.AcceptedOccurrenceId);
        });
        Assert.False(restored.CanStart(null));
    }

    [Fact]
    public void ReadyNotesShowOnlyBoundedReasonsAndDeliveredCoverageGaps()
    {
        var coverage = new WeeklyCoverageV020(1, 2,
            [new RegionCoverageV020("Back", 2m, 0m, 1, "FewerThanTwoDeliveredOccurrences"),
             new RegionCoverageV020("Chest", 2m, 0m, 1, null)], 0, "2.1.0", "MC-CATALOG-V2.0");
        var preview = new ReadyWorkoutPreview("Adapted", "ViewSequence",
            ["GoalMaintainHealth", "DefaultsApplied", "WeeklySequenceReduced"], null, [])
        {
            WeeklyCoverage = coverage
        };
        Assert.Equal(new[]
        {
            "Workout_Generation_Reason_DefaultsApplied",
            "Workout_Generation_Reason_WeeklySequenceReduced",
            "Workout_Generation_Reason_FewerThanTwoDeliveredOccurrences"
        }, MuscleCuties.UI.ViewModels.Workout.StrengthPlanGenerationDisplayMapper.ReadyNotes(preview));
        Assert.Empty(MuscleCuties.UI.ViewModels.Workout.StrengthPlanGenerationDisplayMapper.ReadyNotes(null));
        Assert.Empty(MuscleCuties.UI.ViewModels.Workout.StrengthPlanGenerationDisplayMapper.ReadyNotes(
            preview with { Reasons = ["GoalMaintainHealth"], WeeklyCoverage = null }));
    }

    [Fact]
    public void ExactEchoAndAnExclusiveExecutableShapeAreRequiredForTimedContent()
    {
        var dose = new ReadyTimedActivity(9,300,1200,300);
        var timed = new ReadyWorkoutSession(1,new DateOnly(2026,1,5),30,[],TimedActivity:dose);
        var decoded = JsonSerializer.Deserialize<ReadyWorkoutSession>(JsonSerializer.Serialize(timed, JsonSerializerOptions.Web),
            JsonSerializerOptions.Web)!;
        Assert.True(decoded.HasSupportedContent("1"));
        foreach (var echo in new string?[]{ null, "", "2", "1, 1" }) Assert.False(decoded.HasSupportedContent(echo));

        ReadyWorkoutMovement strength = new(71, [new("Working","StraightSets",8,12,null,0,3,"BodyweightZeroAddedLoad",0)],1,1,3);
        var strict = new JsonSerializerOptions(JsonSerializerOptions.Web) {
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        };
        var legacy = timed with { TimedActivity=null, Movements=[strength], PreparationSeconds=15, CooldownSeconds=30, FinisherSeconds=45 };
        Assert.True(legacy.HasSupportedContent(null));
        var old = JsonSerializer.Deserialize<LegacySession>(JsonSerializer.Serialize(legacy, strict), strict)!;
        Assert.Equal(71,Assert.Single(old.Movements).ExerciseId);
        Assert.Throws<JsonException>(()=> JsonSerializer.Deserialize<LegacySession>(JsonSerializer.Serialize(timed, strict), strict));
        foreach (var malformed in new[] {
            timed with { TimedActivity=null }, timed with { Movements=null! }, timed with { Movements=[strength] },
            timed with { PreparationSeconds=1 }, timed with { CooldownSeconds=1 }, timed with { FinisherSeconds=1 },
            timed with { EstimatedMinutes=29 }, timed with { TimedActivity=dose with { ActivityId=8 } },
            timed with { TimedActivity=dose with { MainSeconds=0 } }, timed with { TimedActivity=dose with { CooldownSeconds=-1 } },
            timed with { TimedActivity=dose with { WarmupSeconds=decimal.MaxValue } },
            legacy with { Movements=[strength with { Sets=[] }] }
        }) Assert.False(malformed.HasSupportedContent("1"));
    }

    [Fact]
    public void EveryStrengthMovementNeedsValidSetsAndPositiveWorkingDoseAfterRoundTrip()
    {
        ReadySet reps = new("Working","StraightSets",8,10,null,0,3,"BodyweightZeroAddedLoad",0);
        ReadySet warm = new("WarmUp","Timed",null,null,30,0,null,"Unspecified",null);
        var timed = reps with { TimingMethod="Timed", RepsMin=null, RepsMax=null, WorkSeconds=40, TargetRir=null };
        ReadyWorkoutMovement move = new(71,[reps],1,1,3);
        bool Read(params ReadyWorkoutMovement[] moves)
        {
            var json = JsonSerializer.Serialize(new ReadyWorkoutSession(1,null,15,moves), JsonSerializerOptions.Web);
            return JsonSerializer.Deserialize<ReadyWorkoutSession>(json, JsonSerializerOptions.Web)!.HasSupportedContent(null);
        }
        Assert.True(Read(move with { Sets=[warm,reps] }));
        Assert.True(Read(move with { SecondsPerRep=null, Sets=[timed] }));
        Assert.True(Read(move with { Sets=[reps with { TimingMethod="Rounds" }] }));
        Assert.True(Read(move with { SecondsPerRep=null, Sets=[timed with { TimingMethod="Rounds" }] }));
        foreach (var bad in new ReadySet[][] {
            [null!], [reps, null!], [warm], [reps with { Kind="Other" }], [reps with { RepsMin=0 }],
            [reps with { RepsMax=3 }], [reps with { RepsMax=null }], [reps with { WorkSeconds=20 }],
            [reps with { LoadMode="Other" }], [reps with { LoadKg=-1 }], [reps with { TimingMethod="Other" }],
            [warm with { WorkSeconds=0 }, reps], [reps with { RestSeconds=-1 }]
        })
            Assert.False(Read(move, move with { ExerciseId=72, Sets=bad }));
        Assert.False(Read(move with { SecondsPerRep=null, Sets=[timed with { WorkSeconds=0 }] }));
        Assert.False(Read(move with { SecondsPerRep=null, Sets=[reps] }));
        Assert.True(Read(move with { Sets=[reps with { LoadMode="CalibrationRequired", LoadKg=null }] }));
    }

    [Fact]
    public void MissingAndEmptyPreferencesAreNotInterchangeable()
    {
        var missing = JsonSerializer.Deserialize<ReadyWorkoutRequest>("{}", JsonSerializerOptions.Web)!;
        var empty = JsonSerializer.Deserialize<ReadyWorkoutRequest>("""{"weekdays":[],"activityIds":[],"maximumMinutes":0}""", JsonSerializerOptions.Web)!;
        Assert.Null(missing.ActivityIds); Assert.Null(missing.Weekdays); Assert.Null(missing.MaximumMinutes);
        Assert.Empty(empty.ActivityIds!); Assert.Empty(empty.Weekdays!); Assert.Equal(0, empty.MaximumMinutes);
    }
}
