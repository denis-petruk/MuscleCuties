using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Profile.ServerProfile;
using MuscleCuties.UseCases.Features.Profile.ServerProfile;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class ReadyWorkoutAvailabilityPersistenceTests
{
    [PostgresFact]
    public async Task FreshProfileAndVersionedWritesPreserveIntent()
    {
        await using var database = Open(TestPostgresConnection.Require("mc_test_"));
        var owner = await CreateAccountAsync(database);
        try
        {
            var store = new PostgresProfileDataStore(database, TimeProvider.System);
            Assert.NotNull(await store.LoadAsync(owner, default));
            var initial = await ReadAsync(database, owner);
            Assert.False(initial.WorkoutWeekdaysAnswered);
            Assert.Equal("[]", initial.AvailableWorkoutWeekdaysJson);

            const int strength = (int)WorkoutActivityType.GeneralStrength;
            var request = new UpdateServerWorkoutPreferencesRequest(owner, initial.ConcurrencyVersion,
                [strength], [(int)DayOfWeek.Monday], new Dictionary<int, int> { [strength] = 30 });
            var rejected = await store.UpdateWorkoutPreferencesAsync(request with { AvailableWeekdays = [] }, default);
            Assert.Equal(ServerProfileWriteStatus.InvalidRequest, rejected.Status);
            var untouched = await ReadAsync(database, owner);
            Assert.False(untouched.WorkoutWeekdaysAnswered);
            Assert.Equal(initial.AvailableWorkoutWeekdaysJson, untouched.AvailableWorkoutWeekdaysJson);
            Assert.Equal(initial.ConcurrencyVersion, untouched.ConcurrencyVersion);

            var saved = await store.UpdateWorkoutPreferencesAsync(request, default);
            Assert.Equal(ServerProfileWriteStatus.Saved, saved.Status);
            var applied = await ReadAsync(database, owner);
            Assert.True(applied.WorkoutWeekdaysAnswered);
            Assert.Equal(new[] { "Monday" }, JsonSerializer.Deserialize<string[]>(applied.AvailableWorkoutWeekdaysJson));
            Assert.Equal(initial.ConcurrencyVersion + 1, applied.ConcurrencyVersion);
            Assert.Equal(applied.ConcurrencyVersion, saved.Version);

            await using var other = Open(TestPostgresConnection.Require("mc_test_"));
            var stale = await new PostgresProfileDataStore(other, TimeProvider.System)
                .UpdateWorkoutPreferencesAsync(request with { AvailableWeekdays = [(int)DayOfWeek.Saturday] }, default);
            Assert.Equal(ServerProfileWriteStatus.VersionConflict, stale.Status);
            var unchanged = await ReadAsync(database, owner);
            Assert.Equal(applied.ConcurrencyVersion, unchanged.ConcurrencyVersion);
            Assert.True(unchanged.WorkoutWeekdaysAnswered);
            Assert.Equal(applied.AvailableWorkoutWeekdaysJson, unchanged.AvailableWorkoutWeekdaysJson);

            var nutrition = await store.UpdateNutritionPreferencesAsync(
                new(owner, applied.ConcurrencyVersion, "MaintainHealth", "Steady", ""), default);
            Assert.Equal(ServerProfileWriteStatus.Saved, nutrition.Status);
            var after = await ReadAsync(database, owner);
            Assert.True(after.WorkoutWeekdaysAnswered);
            Assert.Equal(applied.AvailableWorkoutWeekdaysJson, after.AvailableWorkoutWeekdaysJson);
            Assert.Equal(applied.ConcurrencyVersion + 1, after.ConcurrencyVersion);
        }
        finally
        {
            await database.Users.Where(row => row.Id == owner).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task UpgradeLeavesBothLegacyShapesUnknownAndKeepsEmptyDistinctFromUnanswered()
    {
        // This test recreates the pre-020 column layout in its own disposable database, never in the shared fixture.
        var target = new NpgsqlConnectionStringBuilder(TestPostgresConnection.Require("mc_test_")) { Pooling = false };
        var name = $"mc_test_weekday_{Guid.NewGuid():N}";
        var admin = new NpgsqlConnectionStringBuilder(target.ConnectionString) { Database = "postgres" };
        await DisposableDatabaseFixture.ExecuteAsync(admin.ConnectionString, $"CREATE DATABASE \"{name}\" TEMPLATE template0");
        target.Database = name;
        var connection = target.ConnectionString;
        try
        {
            await using var db = Open(connection);
            await PostgresSchemaMigrations.ApplyMigrationsAsync(db);
            var empty = await CreateAccountAsync(db);
            var selected = await CreateAccountAsync(db);
            var store = new PostgresProfileDataStore(db, TimeProvider.System);
            Assert.NotNull(await store.LoadAsync(empty, default));
            Assert.NotNull(await store.LoadAsync(selected, default));
            await SyntheticTenantSession.SetAsync(db, selected);
            await db.UserProfiles.Where(row => row.UserId == selected)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.AvailableWorkoutWeekdaysJson, "[\"Friday\"]"));
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE app.user_profiles DROP COLUMN workout_weekdays_answered");
            var migration = Assert.Single(PostgresSchemaMigrations.Scripts, item => item.Version == 20);
            Assert.False(migration.RunsOutsideTransaction);
            await using var stream = typeof(PostgresSchemaMigrations).Assembly.GetManifestResourceStream(migration.ResourceName);
            using var reader = new StreamReader(Assert.IsAssignableFrom<Stream>(stream));
            await db.Database.ExecuteSqlRawAsync(await reader.ReadToEndAsync());

            foreach (var (id, expected) in new[] { (empty, "[]"), (selected, "[\"Friday\"]") })
            {
                await SyntheticTenantSession.SetAsync(db, id);
                var legacy = await ReadAsync(db, id);
                Assert.Null(legacy.WorkoutWeekdaysAnswered);
                Assert.Equal(expected, legacy.AvailableWorkoutWeekdaysJson);
            }

            // No public setter accepts an empty selection today. Only seed that representable state here.
            await SyntheticTenantSession.SetAsync(db, empty);
            await db.UserProfiles.Where(row => row.UserId == empty)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.WorkoutWeekdaysAnswered, true));
            var explicitNone = await ReadAsync(db, empty);
            Assert.True(explicitNone.WorkoutWeekdaysAnswered);
            Assert.Equal("[]", explicitNone.AvailableWorkoutWeekdaysJson);
        }
        finally
        {
            await DisposableDatabaseFixture.ExecuteAsync(admin.ConnectionString, $"DROP DATABASE \"{name}\"");
        }
    }

    private static PostgresDbContext Open(string connection) =>
        new(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);

    private static Task<UserProfileRecord> ReadAsync(PostgresDbContext db, Guid owner) =>
        db.UserProfiles.AsNoTracking().SingleAsync(row => row.UserId == owner);

    private static async Task<Guid> CreateAccountAsync(PostgresDbContext db)
    {
        var id = Guid.NewGuid();
        await SyntheticTenantSession.SetAsync(db, id);
        db.Users.Add(new UserRecord
        {
            Id = id, Email = $"availability-{id:N}@example.invalid", CredentialType = "Password",
            PasswordHash = "synthetic-only", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }
}
