using System.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace MuscleCuties.Infrastructure.PostgreSql.Profile.PhotoVault;

/// <summary>One claimed cleanup task, carrying the lease the worker must present when it reports back.</summary>
public sealed record PhotoObjectCleanupWorkItem(
    Guid Id,
    Guid UserId,
    Guid PhotoId,
    string S3Key,
    string Reason,
    Guid LeaseToken,
    long LeaseGeneration,
    int AttemptCount);

/// <summary>Why a cleanup attempt failed, kept as a category so retry policy never depends on error text.</summary>
public enum PhotoCleanupFailureCategory
{
    Transient,
    Permission,
    Configuration,
    Provider,
    Unknown
}

/// <summary>Durable database state only; S3 work is performed by a separately scoped worker.</summary>
public sealed class PostgresPhotoCleanupStore(PostgresDbContext dbContext)
{
    /// <summary>
    ///     Expires the owner's abandoned upload intents and queues their objects. Nothing else revisits an intent
    ///     the client stopped touching, so without this an upload that was authorised and never completed keeps
    ///     its private object forever. Runs under the owner's tenant context, so it touches only that account.
    /// </summary>
    /// <returns>How many objects were queued for deletion.</returns>
    public async Task<int> ExpireAbandonedIntentsAsync(
        Guid userId,
        DateTime nowUtc,
        TimeSpan uploadGrantMargin,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty) throw new ArgumentException("A non-empty owner is required.", nameof(userId));
        if (uploadGrantMargin < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(uploadGrantMargin));
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));

        return await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken);
            await using var command = new NpgsqlCommand("""
                WITH stale AS (
                    SELECT id, s3_key, expires_at_utc FROM app.photo_upload_intents
                    WHERE user_id = @user_id AND state = 'Pending' AND expires_at_utc <= @now_utc
                    ORDER BY expires_at_utc
                    FOR UPDATE SKIP LOCKED
                    LIMIT @limit
                ), expired AS (
                    UPDATE app.photo_upload_intents AS i
                    SET state = 'Expired'
                    FROM stale
                    WHERE i.user_id = @user_id AND i.id = stale.id
                    RETURNING i.id, i.user_id, i.s3_key, i.expires_at_utc
                )
                INSERT INTO app.photo_object_cleanups
                    (id, user_id, photo_id, s3_key, reason, not_before_utc, state, attempt_count,
                     lease_generation, created_at_utc)
                SELECT gen_random_uuid(), e.user_id, e.id, e.s3_key, 'ExpiredUpload',
                       e.expires_at_utc + @upload_grant_margin, 'Pending', 0, 0, @now_utc
                FROM expired AS e
                ON CONFLICT (user_id, photo_id, s3_key) DO NOTHING
                """, (NpgsqlConnection)dbContext.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction());
            command.Parameters.AddWithValue("user_id", userId);
            command.Parameters.AddWithValue("now_utc", nowUtc);
            command.Parameters.AddWithValue("limit", limit);
            command.Parameters.AddWithValue("upload_grant_margin", uploadGrantMargin);
            var queued = await command.ExecuteNonQueryAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return queued;
        }).ConfigureAwait(false);
    }

    /// <summary>Claims the cleanup work items that are due.</summary>
    public async Task<IReadOnlyList<PhotoObjectCleanupWorkItem>> ClaimDueAsync(
        Guid userId,
        DateTime nowUtc,
        TimeSpan leaseDuration,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty) throw new ArgumentException("A non-empty owner is required.", nameof(userId));
        if (leaseDuration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));

        return await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken);
            var token = Guid.NewGuid();
            var leaseUntil = nowUtc.Add(leaseDuration);
            var rows = new List<PhotoObjectCleanupWorkItem>();
            await using var command = new NpgsqlCommand("""
                WITH due AS (
                    SELECT id FROM app.photo_object_cleanups
                    WHERE user_id = @user_id AND not_before_utc <= @now_utc
                      AND (state IN ('Pending', 'Retryable') OR (state = 'Leased' AND lease_expires_at_utc <= @now_utc))
                    ORDER BY not_before_utc, created_at_utc
                    FOR UPDATE SKIP LOCKED
                    LIMIT @limit
                )
                UPDATE app.photo_object_cleanups c
                SET state = 'Leased', lease_token = @token,
                    lease_generation = c.lease_generation + 1,
                    lease_expires_at_utc = @lease_until,
                    attempt_count = c.attempt_count + 1,
                    last_attempt_at_utc = @now_utc
                FROM due
                WHERE c.id = due.id
                RETURNING c.id, c.user_id, c.photo_id, c.s3_key, c.reason, c.lease_token, c.lease_generation, c.attempt_count
                """, (NpgsqlConnection)dbContext.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction());
            command.Parameters.AddWithValue("user_id", userId);
            command.Parameters.AddWithValue("now_utc", nowUtc);
            command.Parameters.AddWithValue("limit", limit);
            command.Parameters.AddWithValue("token", token);
            command.Parameters.AddWithValue("lease_until", leaseUntil);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                rows.Add(new PhotoObjectCleanupWorkItem(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                    reader.GetString(3), reader.GetString(4), reader.GetGuid(5), reader.GetInt64(6), reader.GetInt32(7)));
            await reader.DisposeAsync();
            await tx.CommitAsync(cancellationToken);
            return (IReadOnlyList<PhotoObjectCleanupWorkItem>)rows;
        }).ConfigureAwait(false);
    }

    /// <summary>Marks a work item complete.</summary>
    public async Task<bool> CompleteAsync(PhotoObjectCleanupWorkItem item, DateTime completedAtUtc, CancellationToken cancellationToken = default) =>
        await FencedUpdateAsync(item, """
            UPDATE app.photo_object_cleanups SET state = 'Completed', completed_at_utc = @completed_at,
                lease_token = NULL, lease_expires_at_utc = NULL, last_failure_category = NULL
            WHERE user_id = @user_id AND id = @id AND state = 'Leased'
              AND lease_token = @token AND lease_generation = @generation
            """, completedAtUtc, null, cancellationToken).ConfigureAwait(false);

    /// <summary>Schedules another attempt for a work item.</summary>
    public async Task<bool> RetryAsync(
        PhotoObjectCleanupWorkItem item,
        DateTime attemptedAtUtc,
        DateTime retryAtUtc,
        PhotoCleanupFailureCategory category,
        CancellationToken cancellationToken = default)
    {
        if (retryAtUtc < attemptedAtUtc) throw new ArgumentOutOfRangeException(nameof(retryAtUtc));
        return await FencedUpdateAsync(item, """
            UPDATE app.photo_object_cleanups SET state = 'Retryable', not_before_utc = @retry_at,
                lease_token = NULL, lease_expires_at_utc = NULL, last_failure_category = @failure_category
            WHERE user_id = @user_id AND id = @id AND state = 'Leased'
              AND lease_token = @token AND lease_generation = @generation
            """, attemptedAtUtc, (retryAtUtc, category.ToString()), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Updates the work item only when its claim is still current.</summary>
    private async Task<bool> FencedUpdateAsync(
        PhotoObjectCleanupWorkItem item,
        string sql,
        DateTime timestamp,
        (DateTime RetryAtUtc, string Category)? retry,
        CancellationToken cancellationToken)
    {
        return await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, item.UserId, cancellationToken);
            await using var command = new NpgsqlCommand(sql, (NpgsqlConnection)dbContext.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction());
            command.Parameters.AddWithValue("user_id", item.UserId);
            command.Parameters.AddWithValue("id", item.Id);
            command.Parameters.AddWithValue("token", item.LeaseToken);
            command.Parameters.AddWithValue("generation", item.LeaseGeneration);
            if (retry is null) command.Parameters.AddWithValue("completed_at", timestamp);
            else
            {
                command.Parameters.AddWithValue("retry_at", retry.Value.RetryAtUtc);
                command.Parameters.AddWithValue("failure_category", retry.Value.Category);
            }
            var changed = await command.ExecuteNonQueryAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return changed == 1;
        }).ConfigureAwait(false);
    }
}
