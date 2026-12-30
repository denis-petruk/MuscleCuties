using System.Data;
using MuscleCuties.UseCases.Features.Account.Deletion;

namespace MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;

/// <summary>Persists account deletion tombstones in PostgreSQL so audit history survives restarts and multi-instance deployments.</summary>
public sealed class PostgresAccountDeletionAuditStore(PostgresDbContext dbContext) : IAccountDeletionAuditStore
{
    /// <summary>Records one account deletion audit entry idempotently by tombstone id.</summary>
    public async Task RecordDeletionAuditAsync(
        AccountDeletionAuditEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere)
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO ops.account_deletion_audits (
                    tombstone_id,
                    user_id,
                    purged_at_utc,
                    reason,
                    purged_record_count,
                    cleaned_media_keys)
                VALUES (
                    @tombstone_id,
                    @user_id,
                    @purged_at_utc,
                    @reason,
                    @purged_record_count,
                    CAST(@cleaned_media_keys AS jsonb))
                ON CONFLICT (tombstone_id) DO NOTHING
                """;
            command.Parameters.AddWithValue("tombstone_id", entry.TombstoneId);
            command.Parameters.AddWithValue("user_id", entry.UserId);
            command.Parameters.AddWithValue("purged_at_utc", DateTime.SpecifyKind(entry.PurgedAtUtc, DateTimeKind.Utc));
            command.Parameters.AddWithValue("reason", entry.Reason ?? string.Empty);
            command.Parameters.AddWithValue("purged_record_count", entry.PurgedRecordCount);
            command.Parameters.AddWithValue(
                "cleaned_media_keys",
                JsonSerializer.Serialize(entry.CleanedMediaKeys ?? []));

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (openedHere)
                await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Returns all recorded deletion audit entries ordered chronologically.</summary>
    public async Task<IReadOnlyList<AccountDeletionAuditEntry>> GetDeletionAuditsAsync(
        CancellationToken cancellationToken = default)
    {
        var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere)
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT
                    tombstone_id,
                    user_id,
                    purged_at_utc,
                    reason,
                    purged_record_count,
                    cleaned_media_keys::text
                FROM ops.account_deletion_audits
                ORDER BY purged_at_utc ASC, tombstone_id ASC
                """;

            var entries = new List<AccountDeletionAuditEntry>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var mediaKeysJson = reader.IsDBNull(5) ? "[]" : reader.GetString(5);
                var mediaKeys = JsonSerializer.Deserialize<List<string>>(mediaKeysJson) ?? [];
                entries.Add(new AccountDeletionAuditEntry(
                    TombstoneId: reader.GetGuid(0),
                    UserId: reader.GetGuid(1),
                    PurgedAtUtc: DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc),
                    Reason: reader.GetString(3),
                    PurgedRecordCount: reader.GetInt32(4),
                    CleanedMediaKeys: mediaKeys));
            }

            return entries;
        }
        finally
        {
            if (openedHere)
                await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }
}
