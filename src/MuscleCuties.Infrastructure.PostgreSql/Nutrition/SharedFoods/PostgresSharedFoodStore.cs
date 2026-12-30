using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.SharedFoods;

namespace MuscleCuties.Infrastructure.PostgreSql.Nutrition.SharedFoods;

/// <summary>
///     Keeps shared foods apart from the people who added them: the shared row names nobody, and the link to her
///     own food sits in a table only she can read.
/// </summary>
public sealed class PostgresSharedFoodStore(PostgresDbContext dbContext) : ISharedFoodStore
{
    /// <summary>
    ///     Copies a food she just stored into the shared catalog, inside the caller's transaction and tenant scope.
    ///     Returns why it stayed private, or null when it was shared.
    /// </summary>
    internal static async Task<string?> PublishAsync(
        PostgresDbContext dbContext, UserFoodItemRecord food, CancellationToken cancellationToken)
    {
        // Open Food Facts values keep their own table because of their licence.
        if (food.DataType == FoodCatalogProvenanceRule.OpenFoodFactsDataType)
            return SharedFoodRule.LabelDataRefusal;
        if (SharedFoodRule.Refusal(food.Name, food.BrandOwner, (double)food.Calories!, (double)food.Protein!,
                (double)food.Carbs!, (double)food.Fats!) is { } refusal)
            return refusal;

        var gtin = SharedFoodRule.PublicProductNumber(food.GtinUpc is null ? null : Barcode.Create(food.GtinUpc));
        if (gtin is not null)
        {
            // Two people adding one package at the same moment would otherwise both find nothing and share it twice.
            await dbContext.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended('shared_food', {gtin.Value}))", cancellationToken).ConfigureAwait(false);
            if (await dbContext.Database.SqlQuery<bool>(
                    $"""SELECT EXISTS (SELECT 1 FROM catalog.searchable_foods WHERE gtin = {gtin.Value}) AS "Value" """)
                    .SingleAsync(cancellationToken).ConfigureAwait(false))
                return SharedFoodRule.KnownBarcodeRefusal;
        }

        // A random id: a time-ordered one would say when she added the food.
        var sharedFoodId = Guid.NewGuid();
        await dbContext.Database.ExecuteSqlAsync($"""
            INSERT INTO app.shared_foods (id, gtin, name, brand, kcal, protein, carbs, fat, serving, serving_unit)
            VALUES ({sharedFoodId}, {gtin}, {food.Name}, {food.BrandOwner}, {food.Calories}, {food.Protein},
                    {food.Carbs}, {food.Fats}, {food.ServingSize}, {food.ServingSizeUnit})
            """, cancellationToken).ConfigureAwait(false);
        await dbContext.Database.ExecuteSqlAsync($"""
            INSERT INTO app.shared_food_links (user_food_item_id, user_id, shared_food_id)
            VALUES ({food.Id}, {food.UserId}, {sharedFoodId})
            """, cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>True when her food has a shared copy, inside the caller's tenant scope.</summary>
    internal static Task<bool> IsSharedAsync(PostgresDbContext dbContext, Guid userFoodItemId, CancellationToken cancellationToken) =>
        dbContext.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM app.shared_food_links WHERE user_food_item_id = {userFoodItemId}) AS "Value"
            """).SingleAsync(cancellationToken);

    /// <summary>The keys of her own foods that currently have a shared copy.</summary>
    public Task<IReadOnlyList<string>> GetSharedFoodKeysAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        AsTenantAsync<IReadOnlyList<string>>(userId, async () =>
        {
            var ids = await dbContext.Database.SqlQuery<Guid>(
                    $"""SELECT user_food_item_id AS "Value" FROM app.shared_food_links WHERE user_id = {userId}""")
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            return ids.ConvertAll(id => $"custom:{id:N}");
        }, cancellationToken);

    /// <summary>Removes the shared copy; its link and its reports go with it.</summary>
    public Task UnshareAsync(Guid userId, Guid userFoodItemId, CancellationToken cancellationToken = default) =>
        AsTenantAsync(userId, () => dbContext.Database.ExecuteSqlAsync($"""
            DELETE FROM app.shared_foods WHERE id IN (
                SELECT shared_food_id FROM app.shared_food_links
                WHERE user_id = {userId} AND user_food_item_id = {userFoodItemId})
            """, cancellationToken), cancellationToken);

    /// <summary>Counts one report per person; a repeated report changes nothing.</summary>
    public async Task<bool> ReportAsync(Guid userId, string foodKey, CancellationToken cancellationToken = default)
    {
        if (foodKey?.StartsWith(SharedFoodRule.KeyPrefix, StringComparison.Ordinal) != true ||
            !Guid.TryParse(foodKey.AsSpan(SharedFoodRule.KeyPrefix.Length), out var sharedFoodId))
            return false;

        return await AsTenantAsync(userId, async () =>
        {
            // Her own earlier report still counts as received after the food is hidden, so a repeated request succeeds.
            var isVisible = await dbContext.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM app.shared_foods
                               WHERE id = {sharedFoodId} AND report_count < {SharedFoodRule.ReportsToHide})
                    OR EXISTS (SELECT 1 FROM app.shared_food_reports
                               WHERE shared_food_id = {sharedFoodId} AND user_id = {userId}) AS "Value"
                """).SingleAsync(cancellationToken).ConfigureAwait(false);
            if (!isVisible)
                return false;

            await dbContext.Database.ExecuteSqlAsync($"""
                WITH reported AS (
                    INSERT INTO app.shared_food_reports (shared_food_id, user_id)
                    SELECT id, {userId} FROM app.shared_foods WHERE id = {sharedFoodId}
                    ON CONFLICT DO NOTHING
                    RETURNING shared_food_id)
                UPDATE app.shared_foods AS food SET report_count = food.report_count + 1
                FROM reported WHERE food.id = reported.shared_food_id
                """, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Counts an unknown product code.</summary>
    public async Task CountBarcodeMissAsync(Barcode barcode, CancellationToken cancellationToken = default)
    {
        if (SharedFoodRule.PublicProductNumber(barcode) is not { } code)
            return;

        await dbContext.Database.ExecuteSqlAsync($"""
            INSERT INTO app.barcode_misses AS miss (barcode, miss_count, last_day)
            VALUES ({code}, 1, (now() AT TIME ZONE 'UTC')::date)
            ON CONFLICT (barcode) DO UPDATE SET miss_count = miss.miss_count + 1, last_day = EXCLUDED.last_day
            """, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs the work in one transaction that sees only this person's private rows.</summary>
    private Task<T> AsTenantAsync<T>(Guid userId, Func<Task<T>> work, CancellationToken cancellationToken) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
                .ConfigureAwait(false);
            var result = await work().ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        });
}
