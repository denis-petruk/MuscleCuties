using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.BatchAndCopy;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Diary;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.UseCases.Features.Nutrition.BatchAndCopy;
using MuscleCuties.UseCases.Features.Nutrition.Diary;
using MuscleCuties.UseCases.Features.Nutrition.Diary.Contracts;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// A diary food keeps its optional shared-catalog link through save, batch, copy and quick add. A code the catalog does
/// not know, and a row written before the link existed, both read back as null, and neither fails the write.
/// </summary>
public sealed class FoodEntryCatalogLinkPersistenceTests
{
    private const string DatabasePrefix = "mc_test_";
    private const string UnknownSeedCode = "fdc:999999999999";
    private static readonly DateOnly SourceDay = new(2026, 12, 20);
    private static readonly DateOnly TargetDay = new(2026, 12, 21);

    [PostgresFact]
    public async Task Save_batch_copy_and_quick_add_keep_a_known_link_and_read_unknown_or_old_rows_as_null()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(TestPostgresConnection.Require(DatabasePrefix)).Options;
        var userId = Guid.NewGuid();
        var now = SourceDay.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc);
        await using var database = new PostgresDbContext(options);
        var diary = new PostgresNutritionDiaryStore(database, TimeProvider.System, new PostgresIdempotencyExecutor());
        var batch = new PostgresNutritionBatchAndCopyStore(database, new PostgresIdempotencyExecutor(), TimeProvider.System);
        try
        {
            await SyntheticTenantSession.SetAsync(database, userId);
            database.Users.Add(new UserRecord
            {
                Id = userId, Email = $"catalog-link-{userId:N}@example.invalid", CredentialType = "Password",
                PasswordHash = "synthetic-only", CreatedAt = now, UpdatedAt = now
            });
            await database.SaveChangesAsync();
            var seedCode = await database.CatalogFoodItems.AsNoTracking()
                .OrderBy(food => food.Id).Select(food => food.SeedCode).FirstAsync();

            // Save: a known code is kept, an unknown one is dropped, and no code is the old client's request.
            await diary.SaveManualEntryAsync(userId, new SaveNutritionDiaryEntry(null, SourceDay, MealType.Lunch,
                "Synthetic linked food", 100, "g", 1, 100, 10, 10, 5, now, CatalogFoodSeedCode: seedCode), CancellationToken.None);
            await diary.SaveManualEntryAsync(userId, new SaveNutritionDiaryEntry(null, SourceDay, MealType.Lunch,
                "Synthetic unknown code", 100, "g", 1, 50, 2, 5, 1, now.AddMinutes(1), CatalogFoodSeedCode: UnknownSeedCode), CancellationToken.None);
            await diary.SaveManualEntryAsync(userId, new SaveNutritionDiaryEntry(null, SourceDay, MealType.Lunch,
                "Synthetic typed food", 1, "serving", 1, 60, 3, 6, 2, now.AddMinutes(2)), CancellationToken.None);

            // A row written before the column existed has no link at all.
            var logId = await database.DailyNutritionLogs.AsNoTracking()
                .Where(log => log.UserId == userId && log.LocalDate == SourceDay).Select(log => log.Id).SingleAsync();
            database.FoodItemEntries.Add(new FoodItemEntryRecord
            {
                Id = Guid.NewGuid(), UserId = userId, DailyLogId = logId, LocalDate = SourceDay, MealType = nameof(MealType.Breakfast),
                Name = "Synthetic old row", ServingSize = 1, ServingUnit = "serving", ServingsCount = 1,
                Calories = 90, Protein = 4, Carbs = 12, Fat = 3, LoggedAtTimestamp = now.AddMinutes(-30), CreatedAt = now, UpdatedAt = now
            });
            await database.SaveChangesAsync();

            // Batch: the same rules apply to each upserted entry.
            await batch.BatchSaveAsync(userId, new BatchSaveNutritionDiaryRequest(
                $"batch-{Guid.NewGuid():N}", SourceDay, [],
                [
                    new BatchNutritionDiaryEntryInput(null, MealType.Dinner, "Synthetic batch food", 150, "g", 1, 200, 20, 20, 8,
                        now.AddHours(1), seedCode),
                    new BatchNutritionDiaryEntryInput(null, MealType.Dinner, "Synthetic batch unknown", 50, "g", 1, 50, 2, 5, 1,
                        now.AddHours(2), UnknownSeedCode)
                ]), CancellationToken.None);

            // Quick add keeps the same rule.
            await diary.QuickAddEntryAsync(userId, new QuickAddNutritionDiaryEntry(Guid.NewGuid(), SourceDay, MealType.Snack,
                "Synthetic quick add", 120, CatalogFoodSeedCode: seedCode), CancellationToken.None);

            var source = await diary.GetDayAsync(userId, SourceDay, 100, null, CancellationToken.None);
            var linkedByName = source.Entries.ToDictionary(entry => entry.Name, entry => entry.CatalogFoodSeedCode);
            Xunit.Assert.Equal(seedCode, linkedByName["Synthetic linked food"]);
            Xunit.Assert.Null(linkedByName["Synthetic unknown code"]);
            Xunit.Assert.Null(linkedByName["Synthetic typed food"]);
            Xunit.Assert.Null(linkedByName["Synthetic old row"]);
            Xunit.Assert.Equal(seedCode, linkedByName["Synthetic batch food"]);
            Xunit.Assert.Null(linkedByName["Synthetic batch unknown"]);
            Xunit.Assert.Equal(seedCode, linkedByName["Synthetic quick add"]);

            // Copy keeps the link of every copied row, and an unlinked row stays unlinked.
            var copied = await batch.CopyAsync(userId, new CopyNutritionDiaryRequest($"copy-{Guid.NewGuid():N}", SourceDay, TargetDay),
                CancellationToken.None);
            Xunit.Assert.Equal(source.Entries.Count, copied.CopiedCount);
            var target = await diary.GetDayAsync(userId, TargetDay, 100, null, CancellationToken.None);
            var copiedByName = target.Entries.ToDictionary(entry => entry.Name, entry => entry.CatalogFoodSeedCode);
            Xunit.Assert.Equal(seedCode, copiedByName["Synthetic linked food"]);
            Xunit.Assert.Equal(seedCode, copiedByName["Synthetic quick add"]);
            Xunit.Assert.Null(copiedByName["Synthetic unknown code"]);
            Xunit.Assert.Null(copiedByName["Synthetic typed food"]);
            Xunit.Assert.Null(copiedByName["Synthetic old row"]);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task Overview_reader_counts_only_linked_gram_entries_whose_catalog_food_exists()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(TestPostgresConnection.Require(DatabasePrefix)).Options;
        var userId = Guid.NewGuid();
        var now = SourceDay.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc);
        await using var database = new PostgresDbContext(options);
        try
        {
            await SyntheticTenantSession.SetAsync(database, userId);
            database.Users.Add(new UserRecord
            {
                Id = userId, Email = $"catalog-overview-{userId:N}@example.invalid", CredentialType = "Password",
                PasswordHash = "synthetic-only", CreatedAt = now, UpdatedAt = now
            });
            await database.SaveChangesAsync();
            var seedCode = await database.CatalogFoodItems.AsNoTracking()
                .OrderBy(food => food.Id).Select(food => food.SeedCode).FirstAsync();
            var logId = Guid.NewGuid();
            database.DailyNutritionLogs.Add(new DailyNutritionLogRecord
            {
                Id = logId, UserId = userId, LocalDate = SourceDay, WaterIntakeMl = 0, TargetCalories = 2000,
                TargetProtein = 150, TargetCarbs = 200, TargetFat = 60, TotalCalories = 0, TotalProtein = 0,
                TotalCarbs = 0, TotalFat = 0, IsDeleted = false, CreatedAt = now, UpdatedAt = now
            });
            FoodItemEntryRecord Entry(string name, string unit, decimal size, decimal count, string? code) => new()
            {
                Id = Guid.NewGuid(), UserId = userId, DailyLogId = logId, LocalDate = SourceDay,
                MealType = nameof(MealType.Lunch), Name = name, ServingSize = size, ServingUnit = unit,
                ServingsCount = count, Calories = 100, Protein = 5, Carbs = 10, Fat = 2,
                LoggedAtTimestamp = now, IsDeleted = false, CreatedAt = now, UpdatedAt = now,
                CatalogFoodSeedCode = code
            };
            var linkedGrams = Entry("Linked grams", "g", 50, 2, seedCode);
            database.FoodItemEntries.AddRange(
                linkedGrams,
                Entry("Linked serving", "serving", 1, 1, seedCode),
                Entry("Unknown code", "g", 100, 1, UnknownSeedCode),
                Entry("Unlinked", "g", 100, 1, null));
            await database.SaveChangesAsync();

            var rows = await database.FoodItemEntries.AsNoTracking()
                .Where(entry => entry.UserId == userId).ToListAsync();
            var linked = await LinkedDiaryNutrientReader.LoadAsync(database, rows, CancellationToken.None);

            var only = Xunit.Assert.Single(linked);
            Xunit.Assert.Equal(linkedGrams.Id, only.EntryId);
            Xunit.Assert.Equal(100m, only.Grams);
            Xunit.Assert.Equal(seedCode, only.Food.SeedCode);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }

    /// <summary>
    /// An older app edits a linked entry without sending a catalog code. While the name is unchanged the existing link
    /// stays; when the name changes the link is cleared, because the old link would name a different food.
    /// </summary>
    [PostgresFact]
    public async Task Older_app_edit_without_code_keeps_link_when_name_is_unchanged_and_clears_it_when_renamed()
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(TestPostgresConnection.Require(DatabasePrefix)).Options;
        var userId = Guid.NewGuid();
        var now = SourceDay.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc);
        await using var database = new PostgresDbContext(options);
        var diary = new PostgresNutritionDiaryStore(database, TimeProvider.System, new PostgresIdempotencyExecutor());
        const string linkedName = "Synthetic older app food";
        try
        {
            await SyntheticTenantSession.SetAsync(database, userId);
            database.Users.Add(new UserRecord
            {
                Id = userId, Email = $"catalog-older-{userId:N}@example.invalid", CredentialType = "Password",
                PasswordHash = "synthetic-only", CreatedAt = now, UpdatedAt = now
            });
            await database.SaveChangesAsync();
            var seedCode = await database.CatalogFoodItems.AsNoTracking()
                .OrderBy(food => food.Id).Select(food => food.SeedCode).FirstAsync();
            await diary.SaveManualEntryAsync(userId, new SaveNutritionDiaryEntry(null, SourceDay, MealType.Lunch,
                linkedName, 100, "g", 1, 100, 10, 10, 5, now, CatalogFoodSeedCode: seedCode), CancellationToken.None);
            var entryId = await database.FoodItemEntries.AsNoTracking()
                .Where(entry => entry.UserId == userId && entry.Name == linkedName).Select(entry => entry.Id).SingleAsync();
            var identity = "snapshot:" + entryId.ToString("N");

            // Same name, no code: the older app's edit keeps the link.
            await diary.SaveManualEntryAsync(userId, new SaveNutritionDiaryEntry(identity, SourceDay, MealType.Lunch,
                linkedName, 100, "g", 1, 120, 11, 11, 5, now.AddMinutes(5)), CancellationToken.None);
            var afterSameName = (await diary.GetDayAsync(userId, SourceDay, 100, null, CancellationToken.None))
                .Entries.Single(entry => entry.Name == linkedName);
            Xunit.Assert.Equal(seedCode, afterSameName.CatalogFoodSeedCode);

            // Renamed, no code: the link is cleared.
            await diary.SaveManualEntryAsync(userId, new SaveNutritionDiaryEntry(identity, SourceDay, MealType.Lunch,
                "Synthetic renamed food", 100, "g", 1, 120, 11, 11, 5, now.AddMinutes(10)), CancellationToken.None);
            var afterRename = (await diary.GetDayAsync(userId, SourceDay, 100, null, CancellationToken.None))
                .Entries.Single(entry => entry.Name == "Synthetic renamed food");
            Xunit.Assert.Null(afterRename.CatalogFoodSeedCode);
        }
        finally
        {
            await database.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();
        }
    }
}
