using System.Data;
using System.Diagnostics;
using System.Text;

namespace MuscleCuties.Infrastructure.PostgreSql.Persistence;

/// <summary>One embedded migration script: its version, resource name and checksum, which together decide whether it may run.</summary>
public sealed record MigrationScriptDefinition(
    int Version,
    string ScriptName,
    string ResourceName,
    bool RunsOutsideTransaction = false);

/// <summary>What one script did: applied, skipped as already applied, or failed with the reason.</summary>
public sealed record MigrationExecutionResult(
    int Version,
    string ScriptName,
    string ChecksumSha256,
    bool AlreadyApplied);

/// <summary>The outcome of a migration pass, listing what ran so a startup can report it once.</summary>
public sealed record SchemaMigrationSummary(
    int CurrentVersion,
    int MigrationsApplied,
    IReadOnlyList<MigrationExecutionResult> Details);

/// <summary>The ledger of applied scripts. A checksum mismatch means an applied script changed, which the runner refuses rather than guesses about.</summary>
public sealed class AppliedMigrationRecord
{
    /// <summary>The script's ordinal; the runner applies only versions above the highest here.</summary>
    public int Version { get; set; }
    /// <summary>The script's name, so the ledger is readable without the code.</summary>
    public string ScriptName { get; set; } = string.Empty;
    /// <summary>Hash of the script as applied; a different hash for the same version stops the run.</summary>
    public string ChecksumSha256 { get; set; } = string.Empty;
    /// <summary>When it was applied.</summary>
    public DateTimeOffset AppliedAtUtc { get; set; }
}

/// <summary>
/// Ordered versioned PostgreSQL migration executor with SHA-256 checksum verification and
/// non-destructive schema evolution. A pass holds a session advisory lock for its whole duration, so a deploy,
/// a retry and a manual run on one database serialise instead of applying the same script twice. Scripts that
/// build indexes concurrently run outside a transaction, one statement at a time.
///
/// Version 0 is a frozen model baseline generated from the EF model. It runs only when
/// the database has no application tables, so a fresh environment can be provisioned
/// without <c>EnsureCreated</c> and without rewriting the legacy 001-003 checksums that
/// already exist in shared environments. Later model changes must be added as new
/// versioned scripts; the baseline is never edited after release.
/// </summary>
public static class PostgresSchemaMigrations
{
    public const string MigrationsTableName = "ops.schema_migrations";

    /// <summary>Advisory lock key that serialises every migration pass on one database.</summary>
    private const long MigrationAdvisoryLockKey = 70_620_261_205_180;

    /// <summary>How long a second runner waits for the first before failing, so a deploy reports contention instead of hanging.</summary>
    private static readonly TimeSpan MigrationLockTimeout = TimeSpan.FromSeconds(30);

    private const string MigrationsTableSql = """
        CREATE SCHEMA IF NOT EXISTS app;
        CREATE SCHEMA IF NOT EXISTS catalog;
        CREATE SCHEMA IF NOT EXISTS ops;

        -- Roles are normally created by security.sql, but the tracking table grants below
        -- execute first. Create only the non-login groups needed here; security.sql remains
        -- the owner of role attributes and memberships.
        DO $$
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'musclecuties_app') THEN
                CREATE ROLE musclecuties_app NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
            END IF;
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'musclecuties_auth') THEN
                CREATE ROLE musclecuties_auth NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
            END IF;
        END $$;

        CREATE TABLE IF NOT EXISTS ops.schema_migrations (
            version integer PRIMARY KEY,
            script_name text NOT NULL,
            checksum_sha256 text NOT NULL,
            applied_at_utc timestamp with time zone NOT NULL DEFAULT now()
        );

        CREATE TABLE IF NOT EXISTS ops.schema_metadata (
            singleton boolean NOT NULL DEFAULT true PRIMARY KEY,
            schema_version integer NOT NULL,
            model_fingerprint text NOT NULL,
            applied_at_utc timestamp with time zone NOT NULL DEFAULT now(),
            CONSTRAINT schema_metadata_is_singleton CHECK (singleton)
        );

        GRANT SELECT ON ops.schema_migrations TO musclecuties_app, musclecuties_auth;
        GRANT SELECT ON ops.schema_metadata TO musclecuties_app, musclecuties_auth;
        """;

    public const string BaselineScriptResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.000_model_baseline.sql";

    public const string BaseSchemaResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.001_base_schema.sql";

    public const string SchemaFingerprintResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.002_schema_fingerprint.sql";

    public const string ScheduleSeamResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.003_schedule_seam.sql";

    public const string SessionDistanceResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.004_session_distance.sql";

    public const string ObservedSetActualsResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.005_observed_set_actuals.sql";

    public const string ExerciseDefinitionSourceIdResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.006_exercise_definition_source_id.sql";

    public const string DeloadOfferIdempotencyResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.007_deload_offer_idempotency.sql";

    public const string GluteFocusResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.008_glute_focus.sql";

    public const string CheckInFatigueResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.009_checkin_fatigue.sql";

    public const string UnilateralObservedSetsResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.010_unilateral_observed_sets.sql";

    public const string PainReassessmentTimestampsResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.011_pain_reassessment_timestamps.sql";

    public const string DropFoodSyncLogsResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.012_drop_food_sync_logs.sql";

    public const string MaintenanceAuditResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.013_maintenance_audit.sql";

    public const string MaintenanceAuditCallerResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.014_maintenance_audit_caller.sql";

    public const string PhotoPublicationCleanupResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.015_photo_publication_cleanup.sql";

    public const string DashboardAndOpenSessionIndexesResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.016_dashboard_and_open_session_indexes.sql";

    public const string AbandonedUploadIntentSweepResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.017_abandoned_photo_upload_intent_sweep.sql";

    public const string PhotoPublicationReceiptResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.018_photo_publication_receipt.sql";

    public const string AccountDeletionAuditResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.019_account_deletion_audit.sql";

    public const string WorkoutWeekdaysAnsweredResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.020_workout_weekdays_answered.sql";

    public const string RollingPlanResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.021_rolling_plan.sql";

    public const string OccurrencePrescriptionResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.022_occurrence_prescription_adjustments.sql";

    public const string FoodEntryCatalogLinkResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.024_food_entry_catalog_link.sql";

    public const string CatalogSeedStampResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.025_catalog_seed_stamp.sql";

    public const string FoodProductsResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.026_food_products.sql";

    public const string SharedFoodsResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.027_shared_foods.sql";

    public static readonly MigrationScriptDefinition BaselineScript =
        new(0, "000_model_baseline.sql", BaselineScriptResourceName);

    private static readonly IReadOnlyList<MigrationScriptDefinition> OrderedScripts =
    [
        new(1, "001_base_schema.sql", BaseSchemaResourceName),
        new(2, "002_schema_fingerprint.sql", SchemaFingerprintResourceName),
        new(3, "003_schedule_seam.sql", ScheduleSeamResourceName),
        new(4, "004_session_distance.sql", SessionDistanceResourceName),
        new(5, "005_observed_set_actuals.sql", ObservedSetActualsResourceName),
        new(6, "006_exercise_definition_source_id.sql", ExerciseDefinitionSourceIdResourceName),
        new(7, "007_deload_offer_idempotency.sql", DeloadOfferIdempotencyResourceName),
        new(8, "008_glute_focus.sql", GluteFocusResourceName),
        new(9, "009_checkin_fatigue.sql", CheckInFatigueResourceName),
        new(10, "010_unilateral_observed_sets.sql", UnilateralObservedSetsResourceName),
        new(11, "011_pain_reassessment_timestamps.sql", PainReassessmentTimestampsResourceName),
        new(12, "012_drop_food_sync_logs.sql", DropFoodSyncLogsResourceName),
        new(13, "013_maintenance_audit.sql", MaintenanceAuditResourceName),
        new(14, "014_maintenance_audit_caller.sql", MaintenanceAuditCallerResourceName),
        new(15, "015_photo_publication_cleanup.sql", PhotoPublicationCleanupResourceName),
        new(16, "016_dashboard_and_open_session_indexes.sql", DashboardAndOpenSessionIndexesResourceName,
            RunsOutsideTransaction: true),
        new(17, "017_abandoned_photo_upload_intent_sweep.sql", AbandonedUploadIntentSweepResourceName),
        new(18, "018_photo_publication_receipt.sql", PhotoPublicationReceiptResourceName),
        new(19, "019_account_deletion_audit.sql", AccountDeletionAuditResourceName),
        new(20, "020_workout_weekdays_answered.sql", WorkoutWeekdaysAnsweredResourceName),
        new(21, "021_rolling_plan.sql", RollingPlanResourceName),
        new(22, "022_occurrence_prescription_adjustments.sql", OccurrencePrescriptionResourceName),
        new(23, "023_legacy_rolling_plan_provisioning.sql",
            "MuscleCuties.Infrastructure.PostgreSql.Persistence.Schema.023_legacy_rolling_plan_provisioning.sql"),
        new(24, "024_food_entry_catalog_link.sql", FoodEntryCatalogLinkResourceName),
        new(25, "025_catalog_seed_stamp.sql", CatalogSeedStampResourceName),
        new(26, "026_food_products.sql", FoodProductsResourceName),
        new(27, "027_shared_foods.sql", SharedFoodsResourceName)
    ];

    /// <summary>
    /// Versioned evolution scripts. The frozen model baseline is exposed separately as
    /// <see cref="BaselineScript"/> because it is applied only to an empty database.
    /// </summary>
    public static IReadOnlyList<MigrationScriptDefinition> Scripts => OrderedScripts;

    /// <summary>
    ///     Applies the pending schema migrations, one runner at a time: the pass holds a session advisory lock,
    ///     so a second deploy, retry or manual run waits instead of reading the ledger before the first has
    ///     written it.
    /// </summary>
    public static async Task<SchemaMigrationSummary> ApplyMigrationsAsync(
        PostgresDbContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var connection = (NpgsqlConnection)context.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere)
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var lockAcquired = false;
        try
        {
            await AcquireMigrationLockAsync(connection, cancellationToken).ConfigureAwait(false);
            lockAcquired = true;
            return await ApplyMigrationsCoreAsync(context, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (lockAcquired)
                await ReleaseMigrationLockAsync(connection).ConfigureAwait(false);
            if (openedHere)
                await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The migration pass itself, run while the caller holds the advisory lock.</summary>
    private static async Task<SchemaMigrationSummary> ApplyMigrationsCoreAsync(
        PostgresDbContext context,
        CancellationToken cancellationToken)
    {
        // 1. Ensure migration tracking infrastructure, base schemas and grant roles exist.
        await ExecuteRawSqlAsync(context, MigrationsTableSql, cancellationToken).ConfigureAwait(false);

        // 2. Query already applied migrations
        var appliedList = await context.Database
            .SqlQueryRaw<AppliedMigrationRecord>("SELECT version as \"Version\", script_name as \"ScriptName\", checksum_sha256 as \"ChecksumSha256\", applied_at_utc as \"AppliedAtUtc\" FROM ops.schema_migrations ORDER BY version")
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Never fill a hole behind a later recorded version or reinterpret an unknown ledger entry.
        // Legacy model-first installs may have no baseline receipt; numbered scripts still start at 1.
        var expectedNumber = 1;
        foreach (var entry in appliedList)
        {
            var expected = entry.Version == 0 ? BaselineScript
                : entry.Version == expectedNumber && expectedNumber <= OrderedScripts.Count
                    ? OrderedScripts[expectedNumber++ - 1] : null;
            if (expected is null || expected.Version != entry.Version ||
                !string.Equals(expected.ScriptName, entry.ScriptName, StringComparison.Ordinal))
                throw new InvalidOperationException($"Unexpected migration ledger entry at version {entry.Version}.");
        }

        var appliedByVersion = appliedList.ToDictionary(r => r.Version);
        var results = new List<MigrationExecutionResult>();
        var newlyAppliedCount = 0;
        var currentVersion = appliedList.Count > 0 ? appliedList.Max(r => r.Version) : 0;

        // 3. Apply the frozen model baseline only when the application schema is absent.
        var baselineSql = await ReadScriptAsync(BaselineScript.ResourceName, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(baselineSql))
            throw new InvalidOperationException($"Migration script {BaselineScript.ScriptName} is empty or whitespace.");

        var baselineChecksum = ComputeSha256Hex(baselineSql);
        if (appliedByVersion.TryGetValue(BaselineScript.Version, out var recordedBaseline))
        {
            if (!string.Equals(recordedBaseline.ChecksumSha256, baselineChecksum, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Migration checksum mismatch for version {BaselineScript.Version} ({BaselineScript.ScriptName}). " +
                    $"Recorded: {recordedBaseline.ChecksumSha256}, Current: {baselineChecksum}. Fails closed to protect shared schema.");
            }

            if (!await TableExistsAsync(context, "app.users", cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    "The frozen baseline is recorded but app.users is absent. Restore the database or provision a new environment; " +
                    "re-running the baseline over a partially dropped schema is not supported.");
            }

            results.Add(new MigrationExecutionResult(BaselineScript.Version, BaselineScript.ScriptName, baselineChecksum, AlreadyApplied: true));
        }
        else if (await TableExistsAsync(context, "app.users", cancellationToken).ConfigureAwait(false))
        {
            // Existing model-first database: the baseline is already represented by the
            // tables created by the retired dbinit path. Do not rewrite its legacy ledger.
            results.Add(new MigrationExecutionResult(BaselineScript.Version, BaselineScript.ScriptName, baselineChecksum, AlreadyApplied: true));
        }
        else
        {
            await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await context.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);

                await ExecuteRawSqlAsync(context, baselineSql, cancellationToken).ConfigureAwait(false);

                await context.Database.ExecuteSqlRawAsync(
                    "INSERT INTO ops.schema_migrations (version, script_name, checksum_sha256, applied_at_utc) VALUES ({0}, {1}, {2}, now())",
                    new object[] { BaselineScript.Version, BaselineScript.ScriptName, baselineChecksum },
                    cancellationToken).ConfigureAwait(false);

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);

            currentVersion = BaselineScript.Version;
            newlyAppliedCount++;
            results.Add(new MigrationExecutionResult(BaselineScript.Version, BaselineScript.ScriptName, baselineChecksum, AlreadyApplied: false));
        }

        // 4. Apply the legacy evolution chain. Its checksums are unchanged so existing
        // environments keep a valid ledger.
        foreach (var script in OrderedScripts)
        {
            var sqlContent = await ReadScriptAsync(script.ResourceName, cancellationToken).ConfigureAwait(false);
            var checksum = ComputeSha256Hex(sqlContent);

            if (appliedByVersion.TryGetValue(script.Version, out var recorded))
            {
                if (!string.Equals(recorded.ChecksumSha256, checksum, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Migration checksum mismatch for version {script.Version} ({script.ScriptName}). " +
                        $"Recorded: {recorded.ChecksumSha256}, Current: {checksum}. Fails closed to protect shared schema.");
                }

                results.Add(new MigrationExecutionResult(script.Version, script.ScriptName, checksum, AlreadyApplied: true));
                continue;
            }

            if (script.RunsOutsideTransaction)
            {
                // A concurrent build cannot run inside a transaction block, and a command carrying several
                // statements is an implicit transaction, so each statement runs on its own. The build is bounded
                // by the table, not by the command timeout, and the ledger row is written last: an interrupted
                // pass re-runs the script, which repairs the INVALID index a cancelled build leaves behind.
                foreach (var statement in SplitStatements(sqlContent))
                    await ExecuteRawSqlAsync(context, statement, cancellationToken, commandTimeoutSeconds: 0)
                        .ConfigureAwait(false);

                await context.Database.ExecuteSqlRawAsync(
                    "INSERT INTO ops.schema_migrations (version, script_name, checksum_sha256, applied_at_utc) VALUES ({0}, {1}, {2}, now())",
                    new object[] { script.Version, script.ScriptName, checksum },
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // Apply new migration in serializable transaction
                await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await using var transaction = await context.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);

                    await ExecuteRawSqlAsync(context, sqlContent, cancellationToken).ConfigureAwait(false);

                    await context.Database.ExecuteSqlRawAsync(
                        "INSERT INTO ops.schema_migrations (version, script_name, checksum_sha256, applied_at_utc) VALUES ({0}, {1}, {2}, now())",
                        new object[] { script.Version, script.ScriptName, checksum },
                        cancellationToken).ConfigureAwait(false);

                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }

            currentVersion = script.Version;
            newlyAppliedCount++;
            results.Add(new MigrationExecutionResult(script.Version, script.ScriptName, checksum, AlreadyApplied: false));
        }

        // 5. Update ops.schema_metadata with the latest applied version and current model fingerprint.
        var fingerprint = PostgresSchemaBootstrap.ComputeModelFingerprint(context);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO ops.schema_metadata (singleton, schema_version, model_fingerprint, applied_at_utc)
            VALUES (true, {0}, {1}, now())
            ON CONFLICT (singleton) DO UPDATE
            SET schema_version = EXCLUDED.schema_version,
                model_fingerprint = EXCLUDED.model_fingerprint,
                applied_at_utc = EXCLUDED.applied_at_utc
            """,
            new object[] { currentVersion, fingerprint },
            cancellationToken).ConfigureAwait(false);

        return new SchemaMigrationSummary(currentVersion, newlyAppliedCount, results);
    }

    /// <summary>True when the table exists.</summary>
    private static async Task<bool> TableExistsAsync(
        PostgresDbContext context,
        string qualifiedName,
        CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)context.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT to_regclass(@name) IS NOT NULL";
        command.Parameters.AddWithValue("name", qualifiedName);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    /// <summary>Loads an embedded script by resource name, failing loudly when it is missing rather than running nothing.</summary>
    private static async Task<string> ReadScriptAsync(string resourceName, CancellationToken cancellationToken)
    {
        var assembly = typeof(PostgresSchemaMigrations).Assembly;
        await using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded migration resource '{resourceName}' not found.");

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The script's hash, stored as the ledger checksum.</summary>
    private static string ComputeSha256Hex(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    /// <summary>Waits for the migration advisory lock, failing once the wait budget is spent.</summary>
    private static async Task AcquireMigrationLockAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + MigrationLockTimeout;
        while (true)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT pg_try_advisory_lock(@lock_key)";
            command.Parameters.AddWithValue("lock_key", MigrationAdvisoryLockKey);
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true)
                return;

            if (DateTimeOffset.UtcNow >= deadline)
                throw new InvalidOperationException(
                    "Another schema migration is still running on this database. Wait for it to finish and retry; " +
                    "two concurrent passes can apply the same script twice.");

            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Releases the advisory lock. A session that is already gone released it with the session.</summary>
    private static async Task ReleaseMigrationLockAsync(NpgsqlConnection connection)
    {
        try
        {
            if (connection.State != ConnectionState.Open)
                return;

            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT pg_advisory_unlock(@lock_key)";
            command.Parameters.AddWithValue("lock_key", MigrationAdvisoryLockKey);
            await command.ExecuteScalarAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Releasing must not mask the migration's own failure.
            Trace.WriteLine($"PostgresSchemaMigrations: advisory unlock skipped ({exception.GetType().Name}).");
        }
    }

    /// <summary>
    ///     Splits a script into single statements, which concurrent index builds require: a command holding
    ///     several statements runs as one implicit transaction. Comments and string literals are skipped while
    ///     looking for a boundary, because a semicolon inside either is not one — the first version split on every
    ///     semicolon and turned a sentence in the 015 header into a statement. Scripts that run this way hold plain
    ///     DDL: a dollar-quoted body is not supported and must not be added to one.
    /// </summary>
    private static IEnumerable<string> SplitStatements(string sql)
    {
        var statement = new StringBuilder();
        var index = 0;
        while (index < sql.Length)
        {
            var character = sql[index];
            if (character == '-' && index + 1 < sql.Length && sql[index + 1] == '-')
            {
                var lineEnd = sql.IndexOf('\n', index);
                if (lineEnd < 0)
                    break;
                index = lineEnd + 1;
                continue;
            }

            if (character == '/' && index + 1 < sql.Length && sql[index + 1] == '*')
            {
                var commentEnd = sql.IndexOf("*/", index + 2, StringComparison.Ordinal);
                index = commentEnd < 0 ? sql.Length : commentEnd + 2;
                continue;
            }

            if (character == '\'')
            {
                statement.Append(character);
                index++;
                while (index < sql.Length)
                {
                    statement.Append(sql[index]);
                    if (sql[index] != '\'')
                    {
                        index++;
                        continue;
                    }

                    if (index + 1 < sql.Length && sql[index + 1] == '\'')
                    {
                        statement.Append(sql[index + 1]);
                        index += 2;
                        continue;
                    }

                    index++;
                    break;
                }

                continue;
            }

            if (character != ';')
            {
                statement.Append(character);
                index++;
                continue;
            }

            var boundary = statement.ToString().Trim();
            if (boundary.Length > 0)
                yield return boundary;
            statement.Clear();
            index++;
        }

        var trailing = statement.ToString().Trim();
        if (trailing.Length > 0)
            yield return trailing;
    }

    private static async Task ExecuteRawSqlAsync(PostgresDbContext context, string sql, CancellationToken cancellationToken,
        int? commandTimeoutSeconds = null)
    {
        var connection = (NpgsqlConnection)context.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (commandTimeoutSeconds is { } seconds)
            command.CommandTimeout = seconds;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
