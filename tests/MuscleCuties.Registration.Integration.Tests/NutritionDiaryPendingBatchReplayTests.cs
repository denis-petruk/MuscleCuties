using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.Caching;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Diary;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Diary;
using MuscleCuties.UseCases.Features.Nutrition.Diary.Contracts;
using Xunit;
using DomainMealType = MuscleCuties.Core.Models.Enums.Nutrition.MealType;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class NutritionDiaryPendingBatchReplayTests
{
    private const int EntryCount = 2;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [PostgresFact]
    public async Task ExactPersistedDiaryCommandReplaysInNewContextWithoutDuplicateOrCrossTenantRows()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(TestPostgresConnection.Require("mc_test_nutrition_")).Options;
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var timestamp = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var date = DateOnly.FromDateTime(timestamp);
        foreach (var user in new[] { first, second })
        {
            await using var database = new PostgresDbContext(options);
            await SyntheticTenantSession.SetAsync(database, user);
            database.Users.Add(new UserRecord
            {
                Id = user, Email = $"nutrition-replay-{user:N}@example.invalid", CredentialType = "Password",
                PasswordHash = "synthetic-only", CreatedAt = timestamp, UpdatedAt = timestamp
            });
            await database.SaveChangesAsync();
        }

        var provisionalLog = Guid.NewGuid();
        var source = new LoggedFoodItemDto[]
        {
            new(Guid.NewGuid(), provisionalLog, DomainMealType.Breakfast, "Synthetic fixture A", 130, "g",
                1, 145, 9, 15, 2, timestamp, []),
            new(Guid.NewGuid(), provisionalLog, DomainMealType.Breakfast, "Synthetic fixture B", 40, "g",
                1, 70, 5, 8, 1, timestamp, [])
        };
        var capsule = PendingNutritionBatchCapsule.Capture(CloudNutritionDailyLogStore.PrepareBatchSave(date, source));
        var wirePayload = capsule.Payload.GetRawText();
        var command = JsonSerializer.Deserialize<BatchSaveNutritionDiaryEntries>(wirePayload, Web)!;

        // The first HTTP acknowledgment can be lost after this transaction commits.
        var initial = await RunAsync(first, command);
        var replay = await RunAsync(first, JsonSerializer.Deserialize<BatchSaveNutritionDiaryEntries>(wirePayload, Web)!);
        Assert.Equal(EntryCount, replay.Identities.Count);
        Assert.Equal(initial.Identities, replay.Identities);

        var changed = command with
        {
            Entries = [command.Entries[0] with { ServingSize = 131 }, command.Entries[1]]
        };
        await Assert.ThrowsAsync<PostgresIdempotencyConflictException>(() => RunAsync(first, changed));

        var other = await RunAsync(second, command);
        Assert.DoesNotContain(initial.Identities[0], other.Identities);
        Assert.DoesNotContain(initial.Identities[1], other.Identities);

        foreach (var user in new[] { first, second })
        {
            await using var database = new PostgresDbContext(options);
            await SyntheticTenantSession.SetAsync(database, user);
            Assert.Equal(EntryCount, await database.FoodItemEntries.CountAsync(row =>
                row.UserId == user && row.LocalDate == date && !row.IsDeleted));
            Assert.Equal(1, await database.CommandIdempotencyRecords.CountAsync(
                row => row.UserId == user && row.CompletedAt != null));
            Assert.Equal(1, await database.NutritionDiaryCommandEvents.CountAsync(
                row => row.UserId == user));
        }

        async Task<BatchSaveNutritionDiaryResponse> RunAsync(Guid user, BatchSaveNutritionDiaryEntries write)
        {
            await using var database = new PostgresDbContext(options);
            var diary = new NutritionDiaryUseCase(new PostgresNutritionDiaryStore(database, TimeProvider.System));
            return await diary.BatchSaveEntriesAsync(user, write);
        }
    }
}
