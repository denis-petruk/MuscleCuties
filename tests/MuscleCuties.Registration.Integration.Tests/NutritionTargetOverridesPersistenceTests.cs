using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Profile.ServerProfile;
using MuscleCuties.UseCases.Features.Profile.ServerProfile;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class NutritionTargetOverridesPersistenceTests
{
    [PostgresFact]
    public async Task SavingOneOverrideRemovesTheOneResetToItsCalculatedValue()
    {
        await using var database = Open(TestPostgresConnection.Require("mc_test_"));
        var owner = await CreateAccountAsync(database);
        try
        {
            var store = new PostgresProfileDataStore(database, TimeProvider.System);
            var profile = await store.LoadAsync(owner, default);
            Assert.NotNull(profile);
            var saved = await store.UpdateNutritionTargetsAsync(new(owner, profile!.Version,
                new Dictionary<string, string> { ["Protein"] = "150", ["Carbs"] = "200" }), default);
            Assert.Equal(ServerProfileWriteStatus.Saved, saved.Status);
            Assert.Equal(new Dictionary<string, float> { ["Protein"] = 150f, ["Carbs"] = 200f },
                await ReadTargetsAsync(database, owner));

            // The page sends only the overrides left after Protein went back to its calculated value.
            var reset = await store.UpdateNutritionTargetsAsync(new(owner, saved.Version!.Value,
                new Dictionary<string, string> { ["Carbs"] = "200" }), default);
            Assert.Equal(ServerProfileWriteStatus.Saved, reset.Status);
            Assert.Equal(new Dictionary<string, float> { ["Carbs"] = 200f }, await ReadTargetsAsync(database, owner));

            var cleared = await store.UpdateNutritionTargetsAsync(new(owner, reset.Version!.Value,
                new Dictionary<string, string>(), ClearTargets: true), default);
            Assert.Equal(ServerProfileWriteStatus.Saved, cleared.Status);
            Assert.Empty(await ReadTargetsAsync(database, owner));
        }
        finally
        {
            await database.Users.Where(row => row.Id == owner).ExecuteDeleteAsync();
        }
    }

    private static PostgresDbContext Open(string connection) =>
        new(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);

    private static async Task<Dictionary<string, float>> ReadTargetsAsync(PostgresDbContext db, Guid owner)
    {
        var json = (await db.UserProfiles.AsNoTracking().SingleAsync(row => row.UserId == owner)).NutritionGoalsJson;
        return JsonSerializer.Deserialize<Dictionary<string, float>>(json) ?? new Dictionary<string, float>();
    }

    private static async Task<Guid> CreateAccountAsync(PostgresDbContext db)
    {
        var id = Guid.NewGuid();
        await SyntheticTenantSession.SetAsync(db, id);
        db.Users.Add(new UserRecord
        {
            Id = id, Email = $"targets-{id:N}@example.invalid", CredentialType = "Password",
            PasswordHash = "synthetic-only", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    }
}
