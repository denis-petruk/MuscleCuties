using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Profile.ServerProfile;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Xunit;
using static MuscleCuties.Core.Domain.Workout.Planning.ReadyFieldState;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class ReadyWorkoutSnapshotTests
{
    [PostgresTheory]
    [InlineData(null, "[]", "", "{}", ReadyFieldState.LegacyAmbiguous, ReadyFieldState.LegacyAmbiguous, ReadyFieldState.Present)]
    [InlineData(null, "[1]", "Walking", "{\"Walking\":0}", ReadyFieldState.Present, ReadyFieldState.Present, ReadyFieldState.Present)]
    [InlineData(true, "[]", "[]", "{\"Walking\":-1}", ReadyFieldState.Present, ReadyFieldState.Present, ReadyFieldState.Invalid)]
    [InlineData(true, "[\"Tuesday\",8]", "Walking,999", "{\"Walking\":2147483648}", ReadyFieldState.Invalid, ReadyFieldState.Invalid, ReadyFieldState.Invalid)]
    [InlineData(false, "[1]", "Walking,", "{\"Walking\":\"3\"}", ReadyFieldState.Invalid, ReadyFieldState.Invalid, ReadyFieldState.Invalid)]
    [InlineData(true, "[{}]", "[\"Walking\",{}]", "{\"Walking\":1,\"unknown\":1}", ReadyFieldState.Invalid, ReadyFieldState.Invalid, ReadyFieldState.Invalid)]
    public async Task WholeFieldsBeforeFallback(bool? marker, string days, string activities, string durations,
        ReadyFieldState expectedDays, ReadyFieldState expectedActivities, ReadyFieldState expectedMinutes)
    {
        await using var db = Open();
        var owner = await CreateAccount(db);
        try
        {
            await db.UserProfiles.Where(row => row.UserId == owner).ExecuteUpdateAsync(s => s
                .SetProperty(row => row.WorkoutWeekdaysAnswered, marker)
                .SetProperty(row => row.AvailableWorkoutWeekdaysJson, days)
                .SetProperty(row => row.PreferredWorkoutActivityTypes, activities)
                .SetProperty(row => row.ActivitySessionDurationsJson, durations)
                .SetProperty(row => row.EquipmentLevel, "not-equipment")
                .SetProperty(row => row.Goal, "not-goal")
                .SetProperty(row => row.ExcludedStrengthExerciseIdsJson, "[1,-2]"));
            var snapshot = await Snapshot(db, owner);
            var fields = snapshot.ReadyEvidence!.Profile;
            Assert.Equal(expectedDays, fields.Weekdays.State);
            Assert.Equal(expectedActivities, fields.Activities.State);
            Assert.Equal(expectedMinutes, fields.Minutes.State);
            Assert.Equal(Invalid, fields.ExcludedExerciseIds.State);
            Assert.Equal(Invalid, fields.Goal.State);
            Assert.Equal(Invalid, fields.Equipment.State);
            Assert.Null(fields.Equipment.Value);
            Assert.True(snapshot.EquipmentAnswerMissing);
            if (expectedDays != Present) Assert.Null(fields.Weekdays.Value);
            else if (days == "[]") Assert.Empty(fields.Weekdays.Value!);
            else Assert.Equal(DayOfWeek.Monday, Assert.Single(fields.Weekdays.Value!));
            if (expectedActivities != Present) Assert.Null(fields.Activities.Value);
            else if (activities == "[]") Assert.Empty(fields.Activities.Value!);
            else Assert.Equal(WorkoutActivityType.Walking, Assert.Single(fields.Activities.Value!));
            if (durations.Contains(":0", StringComparison.Ordinal)) Assert.Equal(0, fields.Minutes.Value![WorkoutActivityType.Walking]);
            if (expectedMinutes == Invalid) Assert.Null(fields.Minutes.Value);
        }
        finally { await Delete(db, owner); }
    }

    [PostgresFact]
    public async Task ReadNeverBorrowsEvidenceFromOtherAccountAndDoesNotCreateDefaults()
    {
        await using var db = Open();
        var left = await CreateAccount(db);
        var right = await CreateAccount(db);
        try
        {
            await db.UserProfiles.Where(r => r.UserId == right).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.EquipmentLevel, "Bodyweight")
                .SetProperty(r => r.ReproductiveContextJson, "{\"Pregnancy\":2}"));
            var first = await Snapshot(db, left);
            Assert.Equal(Absent, first.ReadyEvidence!.Profile.Activities.State);
            Assert.Equal(Absent, first.ReadyEvidence.Profile.Weekdays.State);
            Assert.Equal(Absent, first.ReadyEvidence.Profile.Equipment.State);
            Assert.Equal(Absent, first.ReadyEvidence.Safety.SystemicHold.State);
            Assert.Null(first.ReadyEvidence.Safety.SystemicHold.Value);
            var other = await Snapshot(db, right);
            Assert.Equal(Equipment.Bodyweight, other.ReadyEvidence!.Profile.Equipment.Value);
            Assert.Equal(WorkoutPopulationScopeRule.PregnancyUnsupported, other.ReadyEvidence.Safety.PopulationLimitation);
            Assert.NotEqual(other.ReadyEvidence.Safety.PopulationLimitation, first.ReadyEvidence.Safety.PopulationLimitation);
            Assert.NotEmpty(first.Catalog);
            var unknown = Guid.NewGuid();
            var noProfile = await Snapshot(db, unknown);
            Assert.Null(noProfile.ReadyEvidence!.Profile.Revision);
            Assert.False(await db.UserProfiles.AnyAsync(r => r.UserId == unknown));
            Assert.False(await db.WorkoutPlans.AnyAsync(r => r.UserId == left || r.UserId == right));
            Assert.Equal(1, (await Snapshot(db, left)).ProfileVersion);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new PostgresStrengthPlanPreviewSourceV020(db).LoadAsync(left, new CancellationToken(true)));
        }
        finally { await Delete(db, left); await Delete(db, right); }
    }

    [PostgresFact]
    public async Task CaptureIsBoundToActualAnswerRevisionAndAccountCalendar()
    {
        await using var db = Open();
        var owner = await CreateAccount(db);
        try
        {
            const long revision = 4;
            var day = DateOnly.FromDateTime(DateTime.UtcNow);
            string Payload(DateOnly date, long version) => System.Text.Json.JsonSerializer.Serialize(
                new SavedActivityAnswersDto(version, [], new(null, null, null))
                { HiitCapture = new(date, 1), EquipmentCapabilities = new(HasBands: false) });
            db.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord { Id = Guid.NewGuid(),
                UserId = owner, TimeZoneId = "UTC", TimeZoneVersion = 1, AnswerVersion = revision,
                AnswersJson = Payload(day, revision) });
            db.DailyReadinessLogs.Add(new DailyReadinessLogRecord { Id = Guid.NewGuid(), UserId = owner, Date = day,
                SleepHours = 7, Energy = 3, PlanningSleepQuality = 3, PlanningFatigue = 2, PlanningRevision = 1,
                PlanningTimeZoneId = "UTC", PlanningRecordedAtUtc = DateTime.UtcNow, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            var source = await Snapshot(db, owner);
            Assert.NotNull(source.DailyReadiness);
            Assert.Equal(1, source.ReadinessRevision);
            Assert.Equal(Absent, source.ReadyEvidence!.Safety.SystemicHold.State);
            Assert.Null(source.ReadyEvidence.Safety.SystemicHold.Value);
            Assert.Equal(Present, source.ReadyEvidence!.Safety.ActivityAnswers);
            Assert.Equal(Present, source.ReadyEvidence.Safety.HiitCapture);
            Assert.Equal(day, source.ReadyEvidence.Safety.HiitCaptureDate);
            Assert.False(source.SavedAnswers!.EquipmentCapabilities!.HasBands);
            Assert.Null(source.SavedAnswers.EquipmentCapabilities.HasSliders);
            foreach (var (date, version, state) in new[] { (day.AddDays(-30), revision, Present), (day, revision - 1, Stale) })
            {
                var payload = Payload(date, version);
                await db.WorkoutAccountPlanningStates.Where(r => r.UserId == owner)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.AnswersJson, payload));
                var result = (await Snapshot(db, owner)).ReadyEvidence!.Safety;
                Assert.Equal(state, result.ActivityAnswers);
                Assert.Equal(Stale, result.HiitCapture);
            }
        }
        finally { await Delete(db, owner); }
    }

    [PostgresFact]
    public async Task UnreviewedCatalogRowCannotInheritEquipmentTimingOrFloorProof()
    {
        await using var db = Open();
        var row = new WorkoutExerciseDefinition { SeedCode = $"fixture-{Guid.NewGuid():N}", Name = "Fixture" };
        db.WorkoutExerciseDefinitions.Add(row);
        await db.SaveChangesAsync();
        try
        {
            var source = await Snapshot(db, Guid.NewGuid());
            var entry = Assert.Single(source.Catalog, e => e.Candidate.ExerciseId == row.Id);
            Assert.False(entry.Candidate.ReviewEvidencePresent);
            Assert.NotEmpty(entry.MetadataGaps);
            Assert.DoesNotContain(row.Id, source.ReadyEvidence!.MatchedReviewExerciseIds);
            Assert.False(source.ReadyEvidence.ReviewedExerciseConditions.ContainsKey(row.Id));
            Assert.False(source.SecondsPerRepByExerciseId.ContainsKey(row.Id));
            Assert.NotEmpty(source.ReadyEvidence.MatchedReviewExerciseIds);
            Assert.All(source.ReadyEvidence.ProvenFloorTemplateIds, id => Assert.True(source.TemplateVolumeFloors!.ContainsKey(id)));
        }
        finally { await db.WorkoutExerciseDefinitions.Where(r => r.Id == row.Id).ExecuteDeleteAsync(); }
    }

    private static PostgresDbContext Open() => new(new DbContextOptionsBuilder<PostgresDbContext>()
        .UseNpgsql(TestPostgresConnection.Require("mc_test_")).Options);

    private static async Task<StrengthPlanPreviewSourceV020> Snapshot(PostgresDbContext db, Guid user) =>
        Assert.IsType<StrengthPlanPreviewSourceV020>(await new PostgresStrengthPlanPreviewSourceV020(db).LoadAsync(user, default));

    private static async Task<Guid> CreateAccount(PostgresDbContext db)
    {
        var user = Guid.NewGuid();
        await SyntheticTenantSession.SetAsync(db, user);
        db.Users.Add(new UserRecord { Id = user, Email = $"fixture-{user:N}@example.invalid",
            CredentialType = "Password", PasswordHash = "synthetic", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        Assert.NotNull(await new PostgresProfileDataStore(db, TimeProvider.System).LoadAsync(user, default));
        return user;
    }

    private static async Task Delete(PostgresDbContext db, Guid user)
    {
        await SyntheticTenantSession.SetAsync(db, user);
        await db.Users.Where(r => r.Id == user).ExecuteDeleteAsync();
    }
}
