using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// One populated numbered 022 install, built by the stock runner and copied per test. Cluster superuser
/// authority only creates databases, roles, synthetic owners and fault fixtures; every migration runs
/// as an ordinary owning login without SUPERUSER, BYPASSRLS, CREATEROLE or CREATEDB.
/// </summary>
public sealed class LegacyRollingPlan022Fixture : IAsyncLifetime
{
    public const string Template = "mc_test_l023_template";
    public const string Migrator = "mc_test_l023_migrator";
    public const string Other = "mc_test_l023_other";
    // Migration 024 (94bd79d7) adds app.food_item_entries.catalog_food_seed_code, so a fixture at 022 reports it
    // missing alongside the RLS gaps. Listed in the sorted order the drift inspector returns.
    public static readonly string[] RedChecksBeforeRepair =
        ["column missing: app.food_item_entries.catalog_food_seed_code"];
    public static readonly string[] Targets =
        ["workout_plan_occurrence_overrides", "workout_plan_resolve_commands", "workout_plan_snapshots"];

    private readonly string password = Guid.NewGuid().ToString("N");
    private readonly Guid ownerA = Guid.NewGuid(), ownerB = Guid.NewGuid();
    private string admin = "";
    private int copies;

    public async Task InitializeAsync()
    {
        if (!PostgresTestEnvironment.IsConfigured) return;
        var builder = new NpgsqlConnectionStringBuilder(
            PostgresTestEnvironment.RequireConnection(DisposableDatabaseFixture.EnvironmentVariable))
        { Database = "postgres", Pooling = false };
        Assert.Equal("127.0.0.1", builder.Host);
        admin = builder.ConnectionString;
        Assert.Equal(1L, await Scalar(admin, "SELECT count(*) FROM pg_roles WHERE rolname = current_user AND rolsuper"));
        await PrepareRoles();

        await Execute(admin, $"DROP DATABASE IF EXISTS {Template} WITH (FORCE)");
        await Execute(admin, $"CREATE DATABASE {Template} OWNER {Migrator} TEMPLATE template0 ENCODING 'UTF8'");
        // Setup only: stop the stock pass at the first 023 table change so the template is a committed 022.
        await Execute(Admin(Template), """
            CREATE FUNCTION public.l023_gate() RETURNS event_trigger LANGUAGE plpgsql SET search_path = pg_catalog AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM ops.schema_migrations WHERE version = 22) THEN
                    RAISE EXCEPTION 'l023 setup gate';
                END IF;
            END $$;
            CREATE EVENT TRIGGER l023_gate ON ddl_command_start WHEN TAG IN ('ALTER TABLE')
                EXECUTE FUNCTION public.l023_gate();
            """);
        var gate = await Assert.ThrowsAsync<PostgresException>(() => Migrate(Template));
        Assert.Equal("l023 setup gate", gate.MessageText);
        await Execute(Admin(Template), "DROP EVENT TRIGGER l023_gate; DROP FUNCTION public.l023_gate()");
        Assert.Equal(22L, await Scalar(Admin(Template), "SELECT max(version) FROM ops.schema_migrations"));

        // The stopped pass never reached the runner's final metadata write; record what a finished 022 pass records.
        await using (var context = Context(Template))
            await Execute(Admin(Template),
                "INSERT INTO ops.schema_metadata (singleton, schema_version, model_fingerprint) VALUES (true, 22, $1)",
                PostgresSchemaBootstrap.ComputeModelFingerprint(context));

        // Two synthetic owners, each with one real-shaped row in every target.
        foreach (var owner in new[] { ownerA, ownerB })
        foreach (var insert in new[]
        {
            """
            INSERT INTO app.users (id,email,credential_type,created_at,updated_at,is_onboarding_complete)
            VALUES ($1, $1::text || '@example.invalid', 'fixture', now(), now(), false)
            """,
            """
            INSERT INTO app.workout_plan_resolve_commands
                (id,user_id,idempotency_key,request_hash,response_json,created_at_utc,concurrency_version)
            VALUES (gen_random_uuid(), $1, 'synthetic-' || $1::text, repeat('a', 64), '{"synthetic":true}',
                    '2026-01-05T10:00:00Z', 1)
            """,
            """
            INSERT INTO app.workout_plan_snapshots
                (id,user_id,plan_id,revision_id,version,fingerprint,decision_json,created_at_utc)
            VALUES (gen_random_uuid(), $1, gen_random_uuid(), gen_random_uuid(), 1, repeat('b', 64),
                    '{"synthetic":true}', '2026-01-05T10:00:00Z')
            """,
            """
            INSERT INTO app.workout_plan_occurrence_overrides
                (id,user_id,occurrence_id,kind,target_date,adjustment_id,target_adjustment_id,created_at_utc)
            VALUES (gen_random_uuid(), $1, gen_random_uuid(), 'ExplicitRest', NULL, gen_random_uuid(), NULL,
                    '2026-01-05T10:00:00Z')
            """
        })
            await Execute(Admin(Template), insert, owner);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>A private copy of the populated 022 template.</summary>
    public async Task<string> Copy()
    {
        var name = $"mc_test_l023_case_{Interlocked.Increment(ref copies)}";
        await Execute(admin, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        await Execute(admin, $"CREATE DATABASE {name} TEMPLATE {Template} OWNER {Migrator}");
        return name;
    }

    public Task Drop(string database) => Execute(admin, $"DROP DATABASE IF EXISTS {database} WITH (FORCE)");

    public Task Cluster(string sql) => sql.Length == 0 ? Task.CompletedTask : Execute(admin, sql);

    public string Admin(string database) =>
        new NpgsqlConnectionStringBuilder(admin) { Database = database }.ConnectionString;

    /// <summary>The stock numbered runner (the same call the maintenance <c>migrate</c> command makes).</summary>
    public async Task<SchemaMigrationSummary> Migrate(string database)
    {
        await using var context = Context(database);
        return await PostgresSchemaMigrations.ApplyMigrationsAsync(context);
    }

    /// <summary>The same inspection the maintenance <c>dbcheck</c> command reports.</summary>
    public async Task<SchemaDriftReport> DbCheck(string database)
    {
        await using var context = Context(database);
        return await PostgresSchemaDriftInspector.InspectAsync(context);
    }

    /// <summary>The canonical catalog load the maintenance <c>seed</c> command runs, as the migrator.</summary>
    public async Task<CanonicalCatalogSeedSummary> Seed(string database)
    {
        await using var context = Context(database);
        return await PostgresCanonicalCatalogSeeder.IngestEmbeddedManifestAsync(context);
    }

    /// <summary>A persistence context for the ordinary (non-superuser, non-bypass) migrator that owns the relations.</summary>
    public PostgresDbContext Context(string database) => new(new DbContextOptionsBuilder<PostgresDbContext>()
        .UseNpgsql(new NpgsqlConnectionStringBuilder(admin)
        { Database = database, Username = Migrator, Password = password }.ConnectionString).Options);

    /// <summary>
    /// Creates the non-login groups the numbered scripts expect and lets the migrator administer exactly the
    /// groups those scripts delegate to or assign ownership to; the migrator itself stays unprivileged.
    /// </summary>
    private async Task PrepareRoles()
    {
        var assembly = typeof(PostgresSchemaMigrations).Assembly;
        var sql = string.Concat(PostgresSchemaMigrations.Scripts.Where(s => s.Version <= 22)
            .Prepend(PostgresSchemaMigrations.BaselineScript)
            .Select(s => new StreamReader(assembly.GetManifestResourceStream(s.ResourceName)!).ReadToEnd()));
        var groups = Regex.Matches(sql, @"CREATE ROLE (\w+) NOLOGIN").Select(m => m.Groups[1].Value).Distinct();
        var delegated = Regex.Matches(sql, @"(?:GRANT (musclecuties_\w+) TO|OWNER TO (musclecuties_\w+))")
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Distinct().ToArray();
        Assert.NotEmpty(delegated);
        foreach (var role in groups.Append(Other))
            await Execute(admin, $"""
                DO $$ BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{role}') THEN
                        CREATE ROLE {role} NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
                    END IF;
                END $$
                """);
        await Execute(admin, $"""
            DO $$ BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{Migrator}') THEN
                    CREATE ROLE {Migrator} LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
                END IF;
            END $$;
            ALTER ROLE {Migrator} LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '{password}';
            """);
        foreach (var role in delegated)
            await Execute(admin, $"GRANT {role} TO {Migrator} WITH ADMIN OPTION");
        Assert.Equal(1L, await Scalar(admin, $"""
            SELECT count(*) FROM pg_roles WHERE rolname = '{Migrator}'
                AND NOT (rolsuper OR rolbypassrls OR rolcreaterole OR rolcreatedb)
            """));
    }

    public static async Task Execute(string connectionString, string sql, params object[] args)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
        foreach (var arg in args) command.Parameters.Add(new NpgsqlParameter { Value = arg });
        await command.ExecuteNonQueryAsync();
    }

    public static async Task<long> Scalar(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync() ?? 0L);
    }
}

/// <summary>
/// R2: a failure after genuine 023 target DDL rolls back everything and a retry applies once; unexpected
/// catalog or ledger state blocks before any change; replay is not mistaken for a permission audit.
/// </summary>
public sealed class LegacyRollingPlanMigrationAtomicityTests : IClassFixture<LegacyRollingPlan022Fixture>
{
    private const string Tenant =
        "(user_id = (NULLIF(current_setting('app.user_id'::text, true), ''::text))::uuid)";
    private const string Receipt = """
        CREATE FUNCTION public.l023_receipt() RETURNS text LANGUAGE sql STABLE SET search_path = pg_catalog AS $$
            SELECT string_agg(format('%s:%s/%s/%s/%s', c.relname, c.relrowsecurity, c.relforcerowsecurity,
                       (SELECT count(*) FROM pg_policy p WHERE p.polrelid = c.oid),
                       has_table_privilege('musclecuties_app', c.oid, 'DELETE')), ';' ORDER BY c.relname)
            FROM pg_class c
            WHERE c.oid IN ('app.workout_plan_occurrence_overrides'::regclass,
                            'app.workout_plan_resolve_commands'::regclass, 'app.workout_plan_snapshots'::regclass)
        $$;
        """;
    private const string DdlFault = Receipt + """
        CREATE FUNCTION public.l023_fault() RETURNS event_trigger LANGUAGE plpgsql SET search_path = pg_catalog AS $$
        BEGIN
            IF EXISTS (SELECT 1 FROM pg_event_trigger_ddl_commands() d WHERE d.command_tag = 'ALTER TABLE'
                    AND d.objid = 'app.workout_plan_snapshots'::regclass) THEN
                RAISE EXCEPTION 'l023 fault after target DDL: %', public.l023_receipt();
            END IF;
        END $$;
        CREATE EVENT TRIGGER l023_fault ON ddl_command_end WHEN TAG IN ('ALTER TABLE')
            EXECUTE FUNCTION public.l023_fault();
        """;
    private const string LedgerFault = Receipt + """
        CREATE FUNCTION public.l023_fault() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog AS $$
        BEGIN
            IF NEW.version = 23 THEN
                RAISE EXCEPTION 'l023 fault before ledger receipt: %', public.l023_receipt();
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER l023_fault BEFORE INSERT ON ops.schema_migrations FOR EACH ROW
            EXECUTE FUNCTION public.l023_fault();
        """;
    private const string Replaced = """
        ALTER TABLE app.workout_plan_snapshots RENAME TO workout_plan_snapshots_retired;
        CREATE TABLE app.workout_plan_snapshots (LIKE app.workout_plan_snapshots_retired INCLUDING ALL);
        ALTER TABLE app.workout_plan_snapshots OWNER TO mc_test_l023_migrator;
        """;
    private const string Unaltered = "workout_plan_occurrence_overrides:f/f/0/f;" +
        "workout_plan_resolve_commands:f/f/0/f;workout_plan_snapshots:f/f/0/f";

    private readonly LegacyRollingPlan022Fixture fx;

    public LegacyRollingPlanMigrationAtomicityTests(LegacyRollingPlan022Fixture fixture) => fx = fixture;

    [PostgresTheory]
    [InlineData("ddl", "l023 fault after target DDL",
        "workout_plan_occurrence_overrides:t/t/1/t;workout_plan_resolve_commands:t/t/1/t;" +
        "workout_plan_snapshots:t/f/0/f",
        "DROP EVENT TRIGGER l023_fault; DROP FUNCTION public.l023_fault(); DROP FUNCTION public.l023_receipt()")]
    [InlineData("ledger", "l023 fault before ledger receipt",
        "workout_plan_occurrence_overrides:t/t/1/t;workout_plan_resolve_commands:t/t/1/t;" +
        "workout_plan_snapshots:t/t/1/t",
        "DROP TRIGGER l023_fault ON ops.schema_migrations; DROP FUNCTION public.l023_fault(); " +
        "DROP FUNCTION public.l023_receipt()")]
    public async Task FailureAfterGenuineRepairDdlRestoresPriorStateAndRetryAppliesOnce(
        string fault, string message, string inFlight, string removeFault)
    {
        var db = await fx.Copy();
        try
        {
            var admin = fx.Admin(db);
            await LegacyRollingPlan022Fixture.Execute(admin, fault == "ddl" ? DdlFault : LedgerFault);
            await AssertReceipt(admin, Unaltered);
            var before = await State(admin);
            Assert.Equal(6, before.Count(l => l.StartsWith("rows|", StringComparison.Ordinal)));
            Assert.Equal(23, before.Count(l => l.StartsWith("ledger|", StringComparison.Ordinal)));
            var redBefore = await fx.DbCheck(db);
            Assert.Equal(LegacyRollingPlan022Fixture.RedChecksBeforeRepair.Concat(Targets.Select(t => $"row level security not enabled: app.{t}")), redBefore.Details.Order());

            var failure = await Assert.ThrowsAsync<PostgresException>(() => fx.Migrate(db));
            Assert.Equal($"{message}: {inFlight}", failure.MessageText);
            Assert.Equal(before, await State(admin));
            await AssertReceipt(admin, Unaltered);
            Assert.Equal(0L, await LegacyRollingPlan022Fixture.Scalar(admin,
                "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND database = " +
                "(SELECT oid FROM pg_database WHERE datname = current_database())"));

            await LegacyRollingPlan022Fixture.Execute(admin, removeFault);
            var retry = await fx.Migrate(db);
            Assert.Equal(PostgresSchemaMigrations.Scripts.Count(script => script.Version > 22), retry.MigrationsApplied);
            Assert.Equal(PostgresSchemaMigrations.Scripts[^1].Version, retry.CurrentVersion);
            var repaired = Assert.Single(retry.Details, d => d.Version == 23 && !d.AlreadyApplied);
            Assert.Equal(23, repaired.Version);
            Assert.Equal(await RepairChecksum(), repaired.ChecksumSha256);
            var after = await State(admin);
            Assert.Equal(Unchanged(before), Unchanged(after));
            var receipt = Assert.Single(after, l => l.StartsWith("ledger|23|", StringComparison.Ordinal));
            Assert.StartsWith($"ledger|23|023_legacy_rolling_plan_provisioning.sql|{repaired.ChecksumSha256}|", receipt);
            Assert.Empty(await Violations(admin, await PinnedOids(admin)));
            Assert.True((await fx.DbCheck(db)).IsCompatible);

            var replay = await fx.Migrate(db);
            Assert.Equal(0, replay.MigrationsApplied);
            Assert.Equal(PassTimeless(after), PassTimeless(await State(admin)));
        }
        finally
        {
            await fx.Drop(db);
        }
    }

    [PostgresFact]
    public async Task HeldTargetLockFailsWithinTheRepairBoundAndLeavesNoChange()
    {
        var db = await fx.Copy();
        try
        {
            var admin = fx.Admin(db);
            var before = await State(admin);
            await using (var holder = new NpgsqlConnection(admin))
            {
                await holder.OpenAsync();
                await using var hold = await holder.BeginTransactionAsync();
                await using (var lockCommand = new NpgsqlCommand(
                    "LOCK TABLE ONLY app.workout_plan_snapshots IN ACCESS SHARE MODE", holder, hold))
                    await lockCommand.ExecuteNonQueryAsync();
                var clock = Stopwatch.StartNew();
                // The provider classifies a lock timeout as transient and wraps it; the stock runner does not retry.
                var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => fx.Migrate(db));
                Assert.Equal(PostgresErrorCodes.LockNotAvailable,
                    Assert.IsType<PostgresException>(failure.InnerException).SqlState);
                Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(60));
                await hold.RollbackAsync();
            }
            Assert.Equal(before, await State(admin));
            Assert.Equal(PostgresSchemaMigrations.Scripts.Count(script => script.Version > 22), (await fx.Migrate(db)).MigrationsApplied);
            Assert.Empty(await Violations(admin, await PinnedOids(admin)));
        }
        finally
        {
            await fx.Drop(db);
        }
    }

    [PostgresTheory]
    [InlineData("GRANT mc_test_l023_other TO mc_test_l023_migrator; " +
        "ALTER TABLE app.workout_plan_snapshots OWNER TO mc_test_l023_other",
        "REVOKE mc_test_l023_other FROM mc_test_l023_migrator",
        "023 unexpected relation or owner: app.workout_plan_snapshots")]
    [InlineData(Replaced, "", "023 unexpected owner/row keys: app.workout_plan_snapshots")]
    [InlineData("CREATE POLICY l023_extra ON app.workout_plan_snapshots FOR SELECT USING (true)", "",
        "023 unexpected tenant policy: app.workout_plan_snapshots")]
    [InlineData("CREATE POLICY tenant_isolation ON app.workout_plan_snapshots USING (true) WITH CHECK (true)", "",
        "023 unexpected tenant policy: app.workout_plan_snapshots")]
    [InlineData("GRANT UPDATE ON app.workout_plan_snapshots TO musclecuties_app", "",
        "023 unexpected relation or column privileges: app.workout_plan_snapshots")]
    [InlineData("GRANT SELECT ON app.workout_plan_snapshots TO musclecuties_app WITH GRANT OPTION", "",
        "023 unexpected relation or column privileges: app.workout_plan_snapshots")]
    [InlineData("GRANT SELECT ON app.workout_plan_snapshots TO PUBLIC", "",
        "023 unexpected relation or column privileges: app.workout_plan_snapshots")]
    [InlineData("GRANT SELECT ON app.workout_plan_snapshots TO musclecuties_auth", "",
        "023 unexpected relation or column privileges: app.workout_plan_snapshots")]
    [InlineData("GRANT UPDATE (kind) ON app.workout_plan_occurrence_overrides TO musclecuties_app", "",
        "023 unexpected relation or column privileges: app.workout_plan_occurrence_overrides")]
    [InlineData("GRANT UPDATE ON app.workout_plan_snapshots TO mc_test_l023_other; " +
        "GRANT mc_test_l023_other TO musclecuties_app",
        "REVOKE mc_test_l023_other FROM musclecuties_app", "023 unexpected runtime role or membership")]
    [InlineData("ALTER ROLE musclecuties_app BYPASSRLS", "ALTER ROLE musclecuties_app NOBYPASSRLS",
        "023 unexpected runtime role or membership")]
    public async Task UnexpectedCatalogStateBlocksTheRepairBeforeAnyChange(string drift, string cleanup, string message)
    {
        var db = await fx.Copy();
        try
        {
            var admin = fx.Admin(db);
            await LegacyRollingPlan022Fixture.Execute(admin, drift);
            var before = await State(admin);
            var failure = await Assert.ThrowsAsync<PostgresException>(() => fx.Migrate(db));
            Assert.Equal(message, failure.MessageText);
            Assert.Equal(before, await State(admin));
        }
        finally
        {
            await fx.Cluster(cleanup);
            await fx.Drop(db);
        }
    }

    [PostgresTheory]
    [InlineData(false, "INSERT INTO ops.schema_migrations VALUES (99, '099_unknown.sql', repeat('0', 64), now())",
        "Unexpected migration ledger entry at version 99.")]
    [InlineData(false, "INSERT INTO ops.schema_migrations VALUES (23, '023_colliding.sql', repeat('0', 64), now())",
        "Unexpected migration ledger entry at version 23.")]
    [InlineData(false, "DELETE FROM ops.schema_migrations WHERE version = 21",
        "Unexpected migration ledger entry at version 22.")]
    [InlineData(false, "INSERT INTO ops.schema_migrations " +
        "VALUES (23, '023_legacy_rolling_plan_provisioning.sql', repeat('0', 64), now())",
        "Migration checksum mismatch for version 23 (023_legacy_rolling_plan_provisioning.sql).")]
    [InlineData(true, "UPDATE ops.schema_migrations SET checksum_sha256 = repeat('0', 64) WHERE version = 23",
        "Migration checksum mismatch for version 23 (023_legacy_rolling_plan_provisioning.sql).")]
    [InlineData(true, "INSERT INTO ops.schema_migrations VALUES (99, '099_unknown.sql', repeat('0', 64), now())",
        "Unexpected migration ledger entry at version 99.")]
    public async Task UnexpectedLedgerStateIsRejectedBeforeAnyChange(bool repairedFirst, string ledger, string message)
    {
        var db = await fx.Copy();
        try
        {
            var admin = fx.Admin(db);
            if (repairedFirst) Assert.Equal(PostgresSchemaMigrations.Scripts.Count(script => script.Version > 22), (await fx.Migrate(db)).MigrationsApplied);
            await LegacyRollingPlan022Fixture.Execute(admin, ledger);
            var before = await State(admin);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => fx.Migrate(db));
            Assert.StartsWith(message, failure.Message, StringComparison.Ordinal);
            Assert.Equal(before, await State(admin));
            if (!repairedFirst) await AssertReceipt(admin, Unaltered);
        }
        finally
        {
            await fx.Drop(db);
        }
    }

    [PostgresTheory]
    [InlineData("ALTER TABLE app.workout_plan_snapshots DISABLE ROW LEVEL SECURITY", "",
        "app.workout_plan_snapshots: row security", true)]
    [InlineData(Replaced, "", "app.workout_plan_snapshots: oid", true)]
    [InlineData("ALTER TABLE app.workout_plan_occurrence_overrides NO FORCE ROW LEVEL SECURITY", "",
        "app.workout_plan_occurrence_overrides: row security", false)]
    [InlineData("ALTER POLICY tenant_isolation ON app.workout_plan_snapshots USING (true)", "",
        "app.workout_plan_snapshots: policy", false)]
    [InlineData("CREATE POLICY l023_extra ON app.workout_plan_resolve_commands FOR SELECT USING (true)", "",
        "app.workout_plan_resolve_commands: policy", false)]
    [InlineData("GRANT UPDATE ON app.workout_plan_resolve_commands TO musclecuties_app", "",
        "app.workout_plan_resolve_commands: rights", false)]
    [InlineData("REVOKE DELETE ON app.workout_plan_snapshots FROM musclecuties_app", "",
        "app.workout_plan_snapshots: rights", false)]
    [InlineData("GRANT UPDATE ON app.workout_plan_occurrence_overrides TO mc_test_l023_other; " +
        "GRANT mc_test_l023_other TO musclecuties_app", "REVOKE mc_test_l023_other FROM musclecuties_app",
        "app.workout_plan_occurrence_overrides: rights", false)]
    [InlineData("GRANT SELECT ON app.workout_plan_snapshots TO PUBLIC", "",
        "app.workout_plan_snapshots: grants", false)]
    [InlineData("ALTER TABLE app.workout_plan_snapshots OWNER TO mc_test_l023_other", "",
        "app.workout_plan_snapshots: owner", false)]
    public async Task ReplayIsNotAPermissionAuditButCatalogDriftIsDetected(
        string drift, string cleanup, string violation, bool dbcheckDetects)
    {
        var db = await fx.Copy();
        try
        {
            var admin = fx.Admin(db);
            Assert.Equal(PostgresSchemaMigrations.Scripts.Count(script => script.Version > 22), (await fx.Migrate(db)).MigrationsApplied);
            var pinned = await PinnedOids(admin);
            Assert.Empty(await Violations(admin, pinned));
            Assert.True((await fx.DbCheck(db)).IsCompatible);

            await LegacyRollingPlan022Fixture.Execute(admin, drift);
            var drifted = await State(admin);
            Assert.Equal(0, (await fx.Migrate(db)).MigrationsApplied);
            Assert.Equal(PassTimeless(drifted), PassTimeless(await State(admin)));
            Assert.Contains(violation, await Violations(admin, pinned));
            if (dbcheckDetects)
                Assert.Contains("row level security not enabled: app.workout_plan_snapshots", (await fx.DbCheck(db)).Details);
        }
        finally
        {
            await fx.Cluster(cleanup);
            await fx.Drop(db);
        }
    }

    /// <summary>
    /// A retained model-first install (EnsureCreated, then the stock runner) records 001-022 but no baseline
    /// receipt; the runner adopts it as is. The repair must still apply, leave dbcheck clean, and a rerun of
    /// migrate must apply nothing. A populated 022 copy without its version 0 row is that ledger.
    /// </summary>
    [PostgresFact]
    public async Task ModelFirstLedgerWithoutBaselineReceiptTakesTheRepairAndRerunsCleanly()
    {
        var db = await fx.Copy();
        try
        {
            var admin = fx.Admin(db);
            await LegacyRollingPlan022Fixture.Execute(admin, "DELETE FROM ops.schema_migrations WHERE version = 0");
            var before = Unchanged(await State(admin));

            Assert.Equal(PostgresSchemaMigrations.Scripts.Count(script => script.Version > 22), (await fx.Migrate(db)).MigrationsApplied);
            Assert.Equal(0L, await LegacyRollingPlan022Fixture.Scalar(admin,
                "SELECT count(*) FROM ops.schema_migrations WHERE version = 0"));
            var receipt = await Lines(admin,
                "SELECT script_name || '|' || checksum_sha256 FROM ops.schema_migrations WHERE version = 23");
            Assert.Equal($"023_legacy_rolling_plan_provisioning.sql|{await RepairChecksum()}", Assert.Single(receipt));
            Assert.Equal(before, Unchanged(await State(admin)));
            Assert.Empty(await Violations(admin, await PinnedOids(admin)));
            var check = await fx.DbCheck(db);
            Assert.True(check.IsCompatible, string.Join("; ", check.Details));

            var repaired = await State(admin);
            Assert.Equal(0, (await fx.Migrate(db)).MigrationsApplied);
            Assert.Equal(PassTimeless(repaired), PassTimeless(await State(admin)));
            Assert.True((await fx.DbCheck(db)).IsCompatible);
        }
        finally
        {
            await fx.Drop(db);
        }
    }

    private static string[] Targets => LegacyRollingPlan022Fixture.Targets;

    private static async Task AssertReceipt(string admin, string expected)
    {
        var receipt = await Lines(admin, $"""
            SELECT string_agg(format('%s:%s/%s/%s/%s', c.relname, c.relrowsecurity, c.relforcerowsecurity,
                       (SELECT count(*) FROM pg_policy p WHERE p.polrelid = c.oid),
                       has_table_privilege('musclecuties_app', c.oid, 'DELETE')), ';' ORDER BY c.relname)
            FROM pg_class c WHERE c.relnamespace = 'app'::regnamespace AND c.relname = ANY ($1::text[])
            """, (object)Targets);
        Assert.Equal(expected, Assert.Single(receipt));
    }

    private static async Task<string> RepairChecksum()
    {
        var script = Assert.Single(PostgresSchemaMigrations.Scripts, s => s.Version == 23);
        await using var payload = typeof(PostgresSchemaMigrations).Assembly.GetManifestResourceStream(script.ResourceName);
        Assert.NotNull(payload);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(payload));
    }

    /// <summary>What the chain added after the 022 fixture: ledger receipts above 022 (023 repair, 024, 025 and later)
    /// the ops.catalog_seed table from 025 and the food catalog from 026 and the shared foods from 027, with their indexes.</summary>
    private static bool IsReceiptAbove022(string line) =>
        (line.StartsWith("ledger|", StringComparison.Ordinal) && line.Split('|') is { Length: > 1 } parts &&
         int.TryParse(parts[1], out var version) && version > 22) ||
        line.StartsWith("relation|ops.catalog_seed", StringComparison.Ordinal) ||
        line.StartsWith("relation|catalog.food_categories", StringComparison.Ordinal) ||
        line.StartsWith("relation|catalog.generic_foods", StringComparison.Ordinal) ||
        line.StartsWith("relation|catalog.off_products", StringComparison.Ordinal) ||
        line.StartsWith("relation|catalog.brand_products", StringComparison.Ordinal) ||
        line.StartsWith("relation|catalog.searchable_foods", StringComparison.Ordinal) ||
        line.StartsWith("relation|ops.food_imports", StringComparison.Ordinal) ||
        line.StartsWith("relation|app.shared_food", StringComparison.Ordinal) ||
        line.StartsWith("relation|app.ix_shared_food", StringComparison.Ordinal) ||
        line.StartsWith("relation|app.barcode_misses", StringComparison.Ordinal) ||
        line.StartsWith("policy|app.shared_food", StringComparison.Ordinal);

    /// <summary>Everything outside the three targets' security and the new 023/metadata receipts.</summary>
    private static string[] Unchanged(IEnumerable<string> state) => state.Where(l =>
        !l.StartsWith("target", StringComparison.Ordinal) && !l.StartsWith("metadata|", StringComparison.Ordinal) &&
        !IsReceiptAbove022(l)).ToArray();

    /// <summary>Every completed pass rewrites the metadata time; version and fingerprint must still match.</summary>
    private static string[] PassTimeless(IEnumerable<string> state) => state.Select(l =>
        l.StartsWith("metadata|", StringComparison.Ordinal) ? l[..l.LastIndexOf('|')] : l).ToArray();

    private static async Task<long[]> PinnedOids(string admin) => (await Lines(admin,
        "SELECT ('app.' || t)::regclass::oid::text FROM unnest($1::text[]) WITH ORDINALITY AS u(t, n) ORDER BY n",
        (object)Targets)).Select(long.Parse).ToArray();

    /// <summary>
    /// Independent per-OID audit of the repaired contract: pinned OID and owner, enabled and forced row security,
    /// the single tenant policy, the effective rights of the runtime group (direct, inherited or PUBLIC) and grants.
    /// </summary>
    private static Task<string[]> Violations(string admin, long[] pinned) => Lines(admin, """
        SELECT 'app.' || t.name || ': ' || v.problem
        FROM unnest($1::text[], $2::bigint[]) AS t(name, pinned)
        CROSS JOIN LATERAL (SELECT to_regclass('app.' || t.name)::oid AS oid) r
        LEFT JOIN pg_class c ON c.oid = r.oid
        CROSS JOIN LATERAL (VALUES
            ('oid', r.oid::bigint IS DISTINCT FROM t.pinned),
            ('owner', c.relowner IS DISTINCT FROM
                (SELECT relowner FROM pg_class WHERE oid = 'app.workout_occurrence_prescription_adjustments'::regclass)),
            ('row security', (c.relrowsecurity AND c.relforcerowsecurity) IS NOT TRUE),
            ('policy', (SELECT count(*) FROM pg_policy p WHERE p.polrelid = c.oid) <> 1 OR NOT EXISTS (
                SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'tenant_isolation'
                    AND p.polcmd = '*' AND p.polpermissive AND p.polroles = ARRAY[0::oid]
                    AND pg_get_expr(p.polqual, p.polrelid) = $3 AND pg_get_expr(p.polwithcheck, p.polrelid) = $3)),
            ('rights', ARRAY(SELECT x FROM unnest(ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE',
                    'REFERENCES', 'TRIGGER']) x WHERE has_table_privilege('musclecuties_app', c.oid, x) ORDER BY x)
                    IS DISTINCT FROM ARRAY['DELETE', 'INSERT', 'SELECT']
                OR has_table_privilege('musclecuties_auth', c.oid, 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER')
                    IS NOT FALSE
                OR EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attacl IS NOT NULL)),
            ('grants', EXISTS (SELECT 1 FROM aclexplode(c.relacl) a WHERE a.grantee <> c.relowner
                AND (a.grantee <> 'musclecuties_app'::regrole OR a.is_grantable)))
        ) AS v(problem, failed)
        WHERE v.failed
        ORDER BY 1
        """, Targets, pinned, Tenant);

    /// <summary>
    /// Catalog and content observed by the setup authority, independent of row filters: the targets' OIDs,
    /// owners, flags, ACLs and policies; every other app/ops/catalog relation's security; the full ledger with
    /// timestamps; metadata; and per-owner counts and digests of all three populated tables.
    /// </summary>
    private static Task<string[]> State(string admin) => Lines(admin, """
        SELECT 'target|' || c.relname || '|' || c.oid || '|' || c.relowner::regrole || '|' || c.relrowsecurity
                || '|' || c.relforcerowsecurity || '|' || coalesce(c.relacl::text, '') || '|' || coalesce((
                    SELECT string_agg(a.attname || '=' || a.attacl::text, ',' ORDER BY a.attnum)
                    FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attacl IS NOT NULL), '')
        FROM pg_class c WHERE c.relnamespace = 'app'::regnamespace AND c.relname = ANY ($1::text[])
        UNION ALL
        SELECT CASE WHEN n.nspname = 'app' AND c.relname = ANY ($1::text[]) THEN 'target-policy|' ELSE 'policy|' END
                || n.nspname || '.' || c.relname || '|' || p.polname || '|' || p.polcmd::text || '|' || p.polpermissive
                || '|' || p.polroles::text || '|' || coalesce(pg_get_expr(p.polqual, p.polrelid), '')
                || '|' || coalesce(pg_get_expr(p.polwithcheck, p.polrelid), '')
        FROM pg_policy p JOIN pg_class c ON c.oid = p.polrelid JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname IN ('app', 'ops', 'catalog')
        UNION ALL
        SELECT 'relation|' || n.nspname || '.' || c.relname || '|' || c.oid || '|' || c.relowner::regrole
                || '|' || c.relrowsecurity || '|' || c.relforcerowsecurity || '|' || coalesce(c.relacl::text, '')
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname IN ('app', 'ops', 'catalog') AND c.relkind IN ('r', 'p', 'v', 'm', 'S')
            AND NOT (n.nspname = 'app' AND c.relname = ANY ($1::text[]))
        UNION ALL
        SELECT 'ledger|' || version || '|' || script_name || '|' || checksum_sha256 || '|' || applied_at_utc
        FROM ops.schema_migrations
        UNION ALL
        SELECT 'metadata|' || schema_version || '|' || model_fingerprint || '|' || applied_at_utc FROM ops.schema_metadata
        UNION ALL
        SELECT 'rows|overrides|' || user_id || '|' || count(*) || '|' || md5(string_agg(t::text, ',' ORDER BY id))
        FROM app.workout_plan_occurrence_overrides t GROUP BY user_id
        UNION ALL
        SELECT 'rows|resolve|' || user_id || '|' || count(*) || '|' || md5(string_agg(t::text, ',' ORDER BY id))
        FROM app.workout_plan_resolve_commands t GROUP BY user_id
        UNION ALL
        SELECT 'rows|snapshots|' || user_id || '|' || count(*) || '|' || md5(string_agg(t::text, ',' ORDER BY id))
        FROM app.workout_plan_snapshots t GROUP BY user_id
        ORDER BY 1
        """, (object)Targets);

    private static async Task<string[]> Lines(string connectionString, string sql, params object[] args)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var arg in args) command.Parameters.Add(new NpgsqlParameter { Value = arg });
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
        return lines.ToArray();
    }
}
