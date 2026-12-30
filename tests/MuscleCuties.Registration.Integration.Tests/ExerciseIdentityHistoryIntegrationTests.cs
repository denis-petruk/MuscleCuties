using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

// Legacy day rows and set logs carry public exercise ids. V2 rows carry definition ids. The two sequences overlap.
public sealed class ExerciseIdentityHistoryIntegrationTests
{
    [PostgresFact]
    public async Task Legacy_leg_press_sets_credit_leg_press_and_never_back_squat()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AddLegacySessionAsync(publicId: fixture.LegPressPublicId, recordedName: "Leg Press", weightKg: 40m);

        var observed = await V2ObservedHistory.LoadAsync(fixture.Db, fixture.UserId, "UTC", CancellationToken.None);

        Assert.Equal(2, observed.Count);
        Assert.All(observed, set => Assert.Equal(fixture.LegPressDefinitionId, set.ExerciseId));
        Assert.DoesNotContain(observed, set => set.ExerciseId == fixture.BackSquatDefinitionId);
    }

    [PostgresFact]
    public async Task Legacy_set_whose_recorded_name_disagrees_with_its_public_id_is_dropped()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AddLegacySessionAsync(publicId: fixture.LegPressPublicId, recordedName: "Back Squat", weightKg: 40m);

        var observed = await V2ObservedHistory.LoadAsync(fixture.Db, fixture.UserId, "UTC", CancellationToken.None);

        Assert.Empty(observed);
    }

    [PostgresFact]
    public async Task Legacy_and_V2_sessions_in_one_history_each_keep_their_own_identity()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AddLegacySessionAsync(publicId: fixture.LegPressPublicId, recordedName: "Leg Press", weightKg: 40m);
        await fixture.AddV2SessionAsync(definitionId: fixture.LegPressDefinitionId, recordedName: "Leg Press", weightKg: 60m,
            daysAgo: 1);

        var observed = await V2ObservedHistory.LoadAsync(fixture.Db, fixture.UserId, "UTC", CancellationToken.None);

        Assert.Equal(4, observed.Count);
        Assert.All(observed, set => Assert.Equal(fixture.LegPressDefinitionId, set.ExerciseId));
        Assert.Equal(2, observed.Count(set => set.LoadKg == 40m));
        Assert.Equal(2, observed.Count(set => set.LoadKg == 60m));
    }

    [PostgresFact]
    public async Task Public_exercise_id_is_never_used_as_a_definition_id_in_the_same_session()
    {
        await using var fixture = await Fixture.CreateAsync();
        // Public 18 is Leg Press and definition 18 is Back Squat. A recorded "Back Squat" with public id 18 names
        // neither, so it must not be credited to definition 18.
        await fixture.AddLegacySessionAsync(publicId: fixture.BackSquatPublicId, recordedName: "Leg Press", weightKg: 40m);

        var observed = await V2ObservedHistory.LoadAsync(fixture.Db, fixture.UserId, "UTC", CancellationToken.None);

        Assert.Empty(observed);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly PostgresDbContext _db;
        private readonly IAsyncDisposable _transaction;
        public PostgresDbContext Db => _db;
        public Guid UserId { get; private init; }
        public int LegPressPublicId { get; private init; }
        public int LegPressDefinitionId { get; private init; }
        public int BackSquatPublicId { get; private init; }
        public int BackSquatDefinitionId { get; private init; }

        private Fixture(PostgresDbContext db, IAsyncDisposable transaction)
        {
            _db = db;
            _transaction = transaction;
        }

        public static async Task<Fixture> CreateAsync()
        {
            var connection = PostgresTestEnvironment.RequireConnection("MC_REGISTRATION_WRITE_TEST_POSTGRES");
            var parsed = new NpgsqlConnectionStringBuilder(connection);
            Assert.Equal("127.0.0.1", parsed.Host);
            Assert.StartsWith("mc_test_", parsed.Database, StringComparison.Ordinal);
            var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);
            var transaction = await db.Database.BeginTransactionAsync();
            var user = Guid.NewGuid();
            var now = DateTime.UtcNow;
            db.Users.Add(new UserRecord
            {
                Id = user,
                Email = $"identity-history-{user:N}@example.invalid",
                Username = $"ident_{user:N}",
                CredentialType = "Password",
                PasswordHash = "synthetic-hash",
                CreatedAt = now,
                UpdatedAt = now
            });
            db.WorkoutPlans.Add(new WorkoutPlanRecord
            {
                Id = Guid.NewGuid(),
                UserId = user,
                Name = "Synthetic",
                IsActive = true,
                CyclePhaseTarget = "Follicular",
                CreatedAt = now
            });
            var publics = await db.Exercises.AsNoTracking().Where(row => row.Name == "Leg Press" || row.Name == "Back Squat")
                .ToDictionaryAsync(row => row.Name, row => row.Id);
            var definitions = await db.WorkoutExerciseDefinitions.AsNoTracking()
                .Where(row => row.Name == "Leg Press" || row.Name == "Back Squat")
                .ToDictionaryAsync(row => row.Name, row => row.Id);
            var fixture = new Fixture(db, transaction)
            {
                UserId = user,
                LegPressPublicId = publics["Leg Press"],
                BackSquatPublicId = publics["Back Squat"],
                LegPressDefinitionId = definitions["Leg Press"],
                BackSquatDefinitionId = definitions["Back Squat"]
            };
            await db.SaveChangesAsync();
            return fixture;
        }

        public async Task AddLegacySessionAsync(int publicId, string recordedName, decimal weightKg)
        {
            var began = DateTime.UtcNow.AddDays(-2);
            var snapshot = new PlannedPrescriptionSnapshot(Guid.NewGuid(), "Synthetic", "Strength", null, null,
                [new PlannedExerciseSnapshot(Guid.NewGuid(), publicId, 2, 0, 8, null, false) { PlanningSlotId = "legacy-slot" }]);
            await AddSessionAsync(began, snapshot, publicId.ToString(), recordedName, weightKg);
        }

        public async Task AddV2SessionAsync(int definitionId, string recordedName, decimal weightKg, int daysAgo)
        {
            var began = DateTime.UtcNow.AddDays(-daysAgo);
            var snapshot = new PlannedPrescriptionSnapshot(Guid.NewGuid(), "Synthetic", "Strength", null, null,
                [new PlannedExerciseSnapshot(Guid.NewGuid(), definitionId, 2, 0, 8, null, false) { PlanningSlotId = "v2-synthetic" }]);
            await AddSessionAsync(began, snapshot, definitionId.ToString(), recordedName, weightKg);
        }

        private async Task AddSessionAsync(DateTime began, PlannedPrescriptionSnapshot snapshot, string exerciseId,
            string recordedName, decimal weightKg)
        {
            var session = Guid.NewGuid();
            Db.WorkoutSessionLogs.Add(new WorkoutSessionLogRecord
            {
                Id = session,
                UserId = UserId,
                WorkoutName = "Synthetic",
                StartedAt = began,
                CompletedAt = began.AddMinutes(30),
                CreatedAt = began,
                UpdatedAt = began,
                PlannedPrescriptionSnapshotJson = snapshot.Serialize()
            });
            for (var number = 1; number <= 2; number++)
            {
                Db.ExerciseSetLogs.Add(new ExerciseSetLogRecord
                {
                    Id = Guid.NewGuid(),
                    UserId = UserId,
                    WorkoutSessionLogId = session,
                    ExerciseId = exerciseId,
                    ExerciseName = recordedName,
                    SetNumber = number,
                    WeightKg = weightKg,
                    RepsCompleted = 8,
                    IsObserved = true,
                    CreatedAt = began,
                    UpdatedAt = began
                });
            }
            await Db.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            // Rolled back: nothing here is committed.
            await _transaction.DisposeAsync();
            await _db.DisposeAsync();
        }
    }
}
