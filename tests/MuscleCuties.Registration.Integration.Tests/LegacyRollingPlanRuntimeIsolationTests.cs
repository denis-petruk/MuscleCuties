using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Npgsql;
using static MuscleCuties.Registration.Integration.Tests.RollingPlanPersistenceTests;
using RollingPlanReason = MuscleCuties.Core.Domain.Workout.Planning.RollingPlanReason;
using Xunit;
using Xunit.Abstractions;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// R3/R4 on the official numbered install. The repaired 023 contract is checked in the catalog per OID and,
/// separately, exercised by an ordinary login that holds only the documented runtime group. The cluster
/// superuser only provisions accounts, enumerates both tenants and takes or restores backups.
/// </summary>
public sealed class LegacyRollingPlanRuntimeIsolationTests(LegacyRollingPlan022Fixture fx, ITestOutputHelper output)
    : IClassFixture<LegacyRollingPlan022Fixture>
{
    // Fresh install applies the baseline (000) and every numbered script in the chain.
    private static int FreshInstallLedgerCount => 1 + PostgresSchemaMigrations.Scripts.Count;

    private const string Runtime = "mc_test_l023_runtime";
    private const string AppGroup = "musclecuties_app";
    private const string Tenant =
        "(user_id = (NULLIF(current_setting('app.user_id'::text, true), ''::text))::uuid)";
    private static readonly string RuntimeSecret = Guid.NewGuid().ToString("N");
    private static string[] Targets => LegacyRollingPlan022Fixture.Targets;

    private static readonly Dictionary<string, string> Inserts = new()
    {
        ["workout_plan_occurrence_overrides"] = """
            INSERT INTO app.workout_plan_occurrence_overrides
                (id,user_id,occurrence_id,kind,target_date,adjustment_id,target_adjustment_id,created_at_utc)
            VALUES (gen_random_uuid(), $1, gen_random_uuid(), 'ExplicitRest', NULL, gen_random_uuid(), NULL,
                    '2026-06-01T10:00:00Z')
            """,
        ["workout_plan_resolve_commands"] = """
            INSERT INTO app.workout_plan_resolve_commands
                (id,user_id,idempotency_key,request_hash,response_json,created_at_utc,concurrency_version)
            VALUES (gen_random_uuid(), $1, 'runtime-' || gen_random_uuid()::text, repeat('c', 64),
                    '{"synthetic":true}', '2026-06-01T10:00:00Z', 1)
            """,
        ["workout_plan_snapshots"] = """
            INSERT INTO app.workout_plan_snapshots
                (id,user_id,plan_id,revision_id,version,fingerprint,decision_json,created_at_utc)
            VALUES (gen_random_uuid(), $1, gen_random_uuid(), gen_random_uuid(), 1, repeat('d', 64),
                    '{"synthetic":true}', '2026-06-01T10:00:00Z')
            """
    };

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryRuntimeLoginIsolatesTwoOwnersAndErasesOnlyTheErasedOwner(bool upgraded)
    {
        await EnsureRuntimeLogin();
        var db = upgraded ? await fx.Copy() : await Fresh("mc_test_l023_fresh");
        try
        {
            var admin = fx.Admin(db);
            var install = await fx.Migrate(db);
            Assert.Equal(upgraded ? PostgresSchemaMigrations.Scripts.Count(script => script.Version > 22) : FreshInstallLedgerCount, install.MigrationsApplied);
            Assert.Equal(PostgresSchemaMigrations.Scripts[^1].Version, install.CurrentVersion);
            Assert.True((await fx.Seed(db)).TotalManifestRows > 0);
            Assert.True((await fx.DbCheck(db)).IsCompatible);
            Assert.Equal(0, (await fx.Migrate(db)).MigrationsApplied);
            var pinned = await Pinned(admin);
            await AssertCatalog(admin, pinned);
            var prior = await Owners(admin);
            Assert.Equal(upgraded ? 2 : 0, prior.Length);
            var priorRows = await Rows(admin, prior);
            Assert.Equal(upgraded ? 6 : 0, priorRows.Length);

            var runtime = RuntimeConnection(db);
            await AssertRuntimeIdentity(runtime);
            var a = await Provision(admin);
            var b = await Provision(admin);
            var c = await Provision(admin);

            // One reused ordinary connection: own reads and appends first, then A, cleared and B controls.
            await RuntimeControls(runtime, admin, a, b);
            await RuntimeControls(runtime, admin, c, b);
            Assert.Equal(new[] { Runtime }, await Lines(admin, """
                SELECT DISTINCT usename::text FROM pg_stat_activity
                WHERE datname = current_database() AND pid <> pg_backend_pid() AND backend_type = 'client backend'
                """));

            // DELETE is what erasure needs: without it the erase transaction fails and keeps every row.
            var aRows = await Rows(admin, [a]);
            var bRows = await Rows(admin, [b]);
            var cRows = await Rows(admin, [c]);
            Assert.Equal(3, aRows.Length);
            Assert.Equal(3, cRows.Length);
            var acl = await TargetAcl(admin);
            await LegacyRollingPlan022Fixture.Execute(admin,
                $"REVOKE DELETE ON app.workout_plan_snapshots FROM {AppGroup}");
            var denied = await Assert.ThrowsAsync<PostgresException>(() => RuntimeErase(runtime, a));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
            Assert.Equal("permission denied for table workout_plan_snapshots", denied.MessageText);
            await LegacyRollingPlan022Fixture.Execute(admin, $"GRANT DELETE ON app.workout_plan_snapshots TO {AppGroup}");
            Assert.Equal(acl, await TargetAcl(admin));
            Assert.Equal(aRows, await Rows(admin, [a]));
            Assert.Equal(bRows, await Rows(admin, [b]));

            // The purge store's three statements as the runtime login: only A disappears; no UPDATE right exists.
            Assert.Equal(3, await RuntimeErase(runtime, a));
            foreach (var table in Targets) Assert.Equal(0L, await Count(admin, table, a));
            Assert.Equal(bRows, await Rows(admin, [b]));
            Assert.Equal(cRows, await Rows(admin, [c]));
            Assert.Equal(priorRows, await Rows(admin, prior));
            Assert.Equal(0, await RuntimeErase(runtime, a));

            // The whole existing purge flow, as the forced-RLS relation owner: only C and its account disappear.
            Assert.True(await Purge(fx.Context(db), c) >= 4);
            foreach (var table in Targets) Assert.Equal(0L, await Count(admin, table, c));
            Assert.Equal(0L, await Count(admin, "users", c, "id"));
            Assert.Equal(1L, await Count(admin, "users", b, "id"));
            Assert.Equal(bRows, await Rows(admin, [b]));
            Assert.Equal(priorRows, await Rows(admin, prior));

            NpgsqlConnection.ClearAllPools();
            await AssertCatalog(admin, pinned);
            Assert.True((await fx.DbCheck(db)).IsCompatible);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await fx.Drop(db);
        }
    }

    /// <summary>
    /// Same-owner parents are the rolling-plan service's own contract, not an inference from row security. Another
    /// owner's occurrence or adjustment is refused by the service, and every stored override and snapshot points at
    /// a day and plan of its own owner, enumerated separately by the setup authority. The service runs as the
    /// forced-RLS non-bypass relation owner because the numbered schema grants the runtime group no rights on the
    /// parent plan, day and profile tables.
    /// </summary>
    [PostgresFact]
    public async Task RollingPlanServiceKeepsEveryParentDayAndOccurrenceWithinTheCommittingOwner()
    {
        var db = await Fresh("mc_test_l023_service");
        try
        {
            var admin = fx.Admin(db);
            Assert.Equal(FreshInstallLedgerCount, (await fx.Migrate(db)).MigrationsApplied);
            Assert.True((await fx.Seed(db)).TotalManifestRows > 0);
            var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
            var today = new DateOnly(2026, 6, 1);
            await using var aDb = fx.Context(db);
            await using var bDb = fx.Context(db);
            // The stock seeded catalog has no reviewed template floors, so the positive fixture resolves Unsolved.
            // This disposable database receives one fictional reviewed floor per template, as the weekly and goal
            // proofs do; it is dropped below.
            foreach (var template in StrengthTemplateCatalog.Templates)
            {
                var slots = JsonSerializer.Serialize(template.Slots.ToDictionary(
                    slot => slot.SlotId, slot => slot.SlotId == "knee-dominant" ? 1 : 0));
                var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(slots))).ToLowerInvariant();
                await aDb.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO catalog.workout_template_volume_floors(template_id,template_version,minimum_working_sets,
                        minimum_exercises,slot_floors,reviewer,evidence_reference,evidence_sha256,reviewed_on)
                    VALUES ({template.TemplateId},{template.Version},1,1,{slots}::jsonb,'test-fixture-l023',
                        'fictional same-owner proof',{digest},{today})
                    """);
            }
            var a = await SeedAccountAsync(aDb);
            var b = await SeedAccountAsync(bDb);

            var aOpen = await Resolve(aDb, clock, a, Request("open", today));
            output.WriteLine($"A open: {aOpen.Outcome} [{string.Join(',', aOpen.ReasonCodes)}] " +
                string.Join(',', aOpen.Occurrences?.Select(o => o.LocalDate.ToString("MM-dd", CultureInfo.InvariantCulture)) ?? []));
            var aRest = aOpen.Occurrences!.Single(o => o.LocalDate == new DateOnly(2026, 6, 4)).OccurrenceId!.Value;
            var aMove = aOpen.Occurrences!.Single(o => o.LocalDate == new DateOnly(2026, 6, 6)).OccurrenceId!.Value;
            Assert.Contains(RollingPlanReason.ExplicitRest,
                (await Resolve(aDb, clock, a, Request("rest", today, restId: aRest))).ReasonCodes);
            Assert.Contains(RollingPlanReason.OneOffMove, (await Resolve(aDb, clock, a,
                Request("move", today, moveId: aMove, moveDate: new DateOnly(2026, 6, 8)))).ReasonCodes);
            var aAdjustment = Guid.Parse(Assert.Single(await Lines(admin, """
                SELECT adjustment_id::text FROM app.workout_plan_occurrence_overrides
                WHERE user_id = $1 AND kind = 'OneOffMove'
                """, a)));
            var bOpen = await Resolve(bDb, clock, b, Request("open", today));
            Assert.NotEqual(aOpen.PlanId, bOpen.PlanId);
            var aState = await OwnerPlanState(admin, a);
            Assert.Equal(0L, await Count(admin, "workout_plan_occurrence_overrides", b));

            // B names A's occurrence or adjustment: each is refused and A's plan, days and rows stay as they were.
            foreach (var (request, reason) in new[]
            {
                (Request("cross-rest", today, restId: aRest), RollingPlanReason.OccurrenceNotMovable),
                (Request("cross-move", today, moveId: aMove, moveDate: new DateOnly(2026, 6, 11)),
                    RollingPlanReason.MoveTargetUnavailable),
                (Request("cross-undo", today, undoId: aAdjustment), RollingPlanReason.AdjustmentNotFound)
            })
            {
                var refused = await Resolve(bDb, clock, b, request);
                Assert.Contains(reason, refused.ReasonCodes);
                Assert.NotEqual(aOpen.PlanId, refused.PlanId);
                Assert.Equal(aState, await OwnerPlanState(admin, a));
                Assert.Equal(0L, await Count(admin, "workout_plan_occurrence_overrides", b));
            }

            // Positive controls: A undoes its own move, B rests its own day.
            Assert.Contains(RollingPlanReason.UndoApplied,
                (await Resolve(aDb, clock, a, Request("undo", today, undoId: aAdjustment))).ReasonCodes);
            var bRest = bOpen.Occurrences!.Single(o => o.LocalDate == new DateOnly(2026, 6, 4)).OccurrenceId!.Value;
            Assert.Contains(RollingPlanReason.ExplicitRest,
                (await Resolve(bDb, clock, b, Request("rest", today, restId: bRest))).ReasonCodes);

            var links = await Lines(admin, """
                SELECT concat_ws('|', kind, owner, same, count(*)) FROM (
                    SELECT 'override' AS kind, o.user_id AS owner,
                           coalesce(d.user_id = o.user_id AND p.user_id = o.user_id, false) AS same
                    FROM app.workout_plan_occurrence_overrides o
                    LEFT JOIN app.workout_days d ON d.id = o.occurrence_id
                    LEFT JOIN app.workout_plans p ON p.id = d.workout_plan_id
                    UNION ALL
                    SELECT 'undo', u.user_id, coalesce(t.user_id = u.user_id, false)
                    FROM app.workout_plan_occurrence_overrides u
                    LEFT JOIN app.workout_plan_occurrence_overrides t ON t.adjustment_id = u.target_adjustment_id
                    WHERE u.kind = 'Undo'
                    UNION ALL
                    SELECT 'snapshot', s.user_id, coalesce(p.user_id = s.user_id, false)
                    FROM app.workout_plan_snapshots s LEFT JOIN app.workout_plans p ON p.id = s.plan_id
                ) x GROUP BY kind, owner, same ORDER BY 1
                """);
            output.WriteLine("same-owner links: " + string.Join("; ", links));
            Assert.All(links, line => Assert.Equal("t", line.Split('|')[2]));
            Assert.Equal(
                new[] { $"override|{a}", $"override|{b}", $"snapshot|{a}", $"snapshot|{b}", $"undo|{a}" }.Order(),
                links.Select(line => string.Join('|', line.Split('|')[..2])).Order());
            Assert.Equal(3L, await Count(admin, "workout_plan_occurrence_overrides", a));
            Assert.Equal(1L, await Count(admin, "workout_plan_occurrence_overrides", b));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await fx.Drop(db);
        }
    }

    [PostgresFact]
    public async Task PreUpgradeBackupRestoresAndReupgradesWithBothTenantsAndEveryProtection()
    {
        await EnsureRuntimeLogin();
        const string restored = "mc_test_l023_restored";
        const string again = "mc_test_l023_restored_again";
        var original = await fx.Copy();
        var folder = Directory.CreateTempSubdirectory("mc_test_l023_");
        try
        {
            // A populated, committed 022 install, backed up before the repair exists.
            var before = await PortableState(fx.Admin(original));
            Assert.Equal(6, before.Count(l => l.StartsWith("rows|", StringComparison.Ordinal)));
            Assert.Equal(23, before.Count(l => l.StartsWith("ledger|", StringComparison.Ordinal)));
            var preUpgrade = Path.Combine(folder.FullName, "pre-upgrade.dump");
            await Dump(original, preUpgrade);

            Assert.Equal(PostgresSchemaMigrations.Scripts.Count(script => script.Version > 22), (await fx.Migrate(original)).MigrationsApplied);
            await fx.Seed(original);
            Assert.True((await fx.DbCheck(original)).IsCompatible);
            var upgraded = await PortableState(fx.Admin(original));

            // Restore into a separate database; the backup is exactly the 022 state, still red on the three tables.
            await Fresh(restored);
            await Restore(restored, preUpgrade);
            var admin = fx.Admin(restored);
            Assert.Equal(before, await PortableState(admin));
            Assert.Equal(LegacyRollingPlan022Fixture.RedChecksBeforeRepair.Concat(LegacyRollingPlan022Fixture.Targets.Select(t => $"row level security not enabled: app.{t}")),
                (await fx.DbCheck(restored)).Details.Order());

            // The normal lifecycle on the restored copy: migrate, seed, dbcheck, migrate, dbcheck.
            var repair = await fx.Migrate(restored);
            Assert.Equal(PostgresSchemaMigrations.Scripts.Count(script => script.Version > 22), repair.MigrationsApplied);
            Assert.Equal(23, Assert.Single(repair.Details, d => d.Version == 23 && !d.AlreadyApplied).Version);
            await fx.Seed(restored);
            Assert.True((await fx.DbCheck(restored)).IsCompatible);
            Assert.Equal(0, (await fx.Migrate(restored)).MigrationsApplied);
            Assert.True((await fx.DbCheck(restored)).IsCompatible);
            var reupgraded = await PortableState(admin);

            // Prior history and both tenants match the directly upgraded original; only the fresh 023 run differs.
            Assert.Equal(Prior(upgraded), Prior(reupgraded));
            var ours = Assert.Single(reupgraded, l => l.StartsWith("ledger|23|", StringComparison.Ordinal));
            var theirs = Assert.Single(upgraded, l => l.StartsWith("ledger|23|", StringComparison.Ordinal));
            Assert.Equal(theirs[..theirs.LastIndexOf('|')], ours[..ours.LastIndexOf('|')]);
            Assert.True(string.CompareOrdinal(ours, theirs) > 0, "the restored repair must be its own, later run");
            await AssertCatalog(admin, await Pinned(admin));

            // Both restored tenants are isolated for the ordinary runtime login.
            var owners = await Owners(admin);
            Assert.Equal(2, owners.Length);
            await RuntimeControls(RuntimeConnection(restored), admin, owners[0], owners[1]);
            NpgsqlConnection.ClearAllPools();

            // A backup of the repaired install restores with every protection and replays as a no-op.
            var repaired = await PortableState(admin);
            var postUpgrade = Path.Combine(folder.FullName, "post-upgrade.dump");
            await Dump(restored, postUpgrade);
            await Fresh(again);
            await Restore(again, postUpgrade);
            Assert.Equal(repaired, await PortableState(fx.Admin(again)));
            await AssertCatalog(fx.Admin(again), await Pinned(fx.Admin(again)));
            Assert.Equal(0, (await fx.Migrate(again)).MigrationsApplied);
            Assert.True((await fx.DbCheck(again)).IsCompatible);
            Assert.Equal(PassTimeless(repaired), PassTimeless(await PortableState(fx.Admin(again))));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            folder.Delete(recursive: true);
            await fx.Drop(original);
            await fx.Drop(restored);
            await fx.Drop(again);
        }
    }

    private async Task<string> Fresh(string name)
    {
        await fx.Drop(name);
        await fx.Cluster($"CREATE DATABASE {name} OWNER {LegacyRollingPlan022Fixture.Migrator} " +
                         "TEMPLATE template0 ENCODING 'UTF8'");
        return name;
    }

    /// <summary>A login holding only the documented runtime group; it is neither owner nor privileged.</summary>
    private Task EnsureRuntimeLogin() => fx.Cluster($"""
        DO $$ BEGIN
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{Runtime}') THEN
                CREATE ROLE {Runtime} LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION;
            END IF;
        END $$;
        ALTER ROLE {Runtime} LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION
            PASSWORD '{RuntimeSecret}';
        GRANT {AppGroup} TO {Runtime};
        """);

    private string RuntimeConnection(string database) => new NpgsqlConnectionStringBuilder(fx.Admin(database))
    {
        Username = Runtime,
        Password = RuntimeSecret,
        Options = $"-c role={AppGroup}",
        Pooling = true
    }.ConnectionString;

    private async Task AssertRuntimeIdentity(string runtime)
    {
        var identity = Assert.Single(await Lines(runtime, """
            SELECT concat_ws('|', current_user, session_user, cu.rolsuper, cu.rolbypassrls, cu.rolcanlogin,
                su.rolsuper, su.rolbypassrls, su.rolcreaterole, su.rolcreatedb, su.rolreplication,
                current_setting('is_superuser'),
                ARRAY(SELECT g.rolname::text FROM pg_auth_members m JOIN pg_roles g ON g.oid = m.roleid
                      WHERE m.member = su.oid ORDER BY 1)::text,
                (SELECT bool_or(pg_has_role(session_user, c.relowner, 'MEMBER')) FROM pg_class c
                 WHERE c.relnamespace = 'app'::regnamespace AND c.relname LIKE 'workout_plan\_%'))
            FROM pg_roles cu, pg_roles su WHERE cu.rolname = current_user AND su.rolname = session_user
            """));
        output.WriteLine($"runtime identity: {identity}");
        Assert.Equal($"{AppGroup}|{Runtime}|f|f|f|f|f|f|f|f|off|{{{AppGroup}}}|f", identity);
    }

    /// <summary>
    /// Per pinned OID: relation, owner, enabled and forced row security, the single tenant policy, and the effective
    /// rights of every non-owner role (direct, inherited or PUBLIC; grant options; column UPDATE).
    /// </summary>
    private async Task AssertCatalog(string admin, long[] pinned)
    {
        var owner = Assert.Single(await Lines(admin,
            "SELECT relowner::regrole::text FROM pg_class WHERE oid = 'app.workout_occurrence_prescription_adjustments'::regclass"));
        var expected = Targets.SelectMany(t => new[]
        {
            $"{t}|relation|r|{owner}|t|t",
            $"{t}|policy|tenant_isolation|*|t|{{0}}|{Tenant}|{Tenant}",
            $"{t}|rights|{Runtime}|DELETE,INSERT,SELECT|f|f",
            $"{t}|rights|{AppGroup}|DELETE,INSERT,SELECT|f|f"
        }).Order(StringComparer.Ordinal).ToArray();
        var actual = await Lines(admin, """
            WITH t AS (SELECT c.* FROM pg_class c WHERE c.oid = ANY ($1::bigint[]::oid[])),
            privilege(name) AS (VALUES ('SELECT'), ('INSERT'), ('UPDATE'), ('DELETE'), ('TRUNCATE'), ('REFERENCES'),
                                       ('TRIGGER'))
            SELECT concat_ws('|', t.relname, 'relation', t.relkind, t.relowner::regrole, t.relrowsecurity,
                             t.relforcerowsecurity)
            FROM t
            UNION ALL
            SELECT concat_ws('|', t.relname, 'policy', p.polname, p.polcmd, p.polpermissive, p.polroles::text,
                             pg_get_expr(p.polqual, p.polrelid), pg_get_expr(p.polwithcheck, p.polrelid))
            FROM t JOIN pg_policy p ON p.polrelid = t.oid
            UNION ALL
            SELECT concat_ws('|', t.relname, 'rights', r.rolname,
                    array_to_string(ARRAY(SELECT x.name FROM privilege x
                                          WHERE has_table_privilege(r.oid, t.oid, x.name) ORDER BY x.name), ','),
                    EXISTS (SELECT 1 FROM privilege x WHERE has_table_privilege(r.oid, t.oid, x.name || ' WITH GRANT OPTION')),
                    has_any_column_privilege(r.oid, t.oid, 'UPDATE'))
            FROM t CROSS JOIN pg_roles r
            WHERE NOT r.rolsuper AND r.rolname NOT LIKE 'pg\_%' AND NOT pg_has_role(r.oid, t.relowner, 'USAGE')
                AND (EXISTS (SELECT 1 FROM privilege x WHERE has_table_privilege(r.oid, t.oid, x.name))
                     OR has_any_column_privilege(r.oid, t.oid, 'SELECT, INSERT, UPDATE, REFERENCES'))
            UNION ALL
            SELECT concat_ws('|', t.relname, 'public', a.privilege_type) FROM t, aclexplode(t.relacl) a WHERE a.grantee = 0
            UNION ALL
            SELECT concat_ws('|', t.relname, 'column-acl', a.attname) FROM t JOIN pg_attribute a ON a.attrelid = t.oid
            WHERE a.attacl IS NOT NULL
            UNION ALL
            SELECT concat_ws('|', 'predefined', g.rolname, m.rolname) FROM pg_auth_members am
            JOIN pg_roles g ON g.oid = am.roleid JOIN pg_roles m ON m.oid = am.member
            WHERE g.rolname IN ('pg_read_all_data', 'pg_write_all_data')
            """, pinned);
        Assert.Equal(expected, actual.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(0L, await LegacyRollingPlan022Fixture.Scalar(admin,
            $"SELECT count(*) FROM pg_roles WHERE rolname = '{owner}' AND (rolsuper OR rolbypassrls)"));
    }

    /// <summary>Direct ordinary-role controls on one reused connection: own rows, then cleared, then the other owner.</summary>
    private static async Task RuntimeControls(string runtime, string admin, Guid a, Guid b)
    {
        await using var connection = new NpgsqlConnection(runtime);
        await connection.OpenAsync();
        foreach (var table in Targets)
        {
            await SetTenant(connection, a.ToString());
            Assert.Equal(1, await Run(connection, Inserts[table], a));
            Assert.Equal(new[] { $"{a}|{await Count(admin, table, a)}" }, await Visible(connection, table));
            await SetTenant(connection, b.ToString());
            Assert.Equal(1, await Run(connection, Inserts[table], b));
            var bRows = await Rows(admin, [b]);

            await SetTenant(connection, a.ToString());
            Assert.Equal(new[] { $"{a}|{await Count(admin, table, a)}" }, await Visible(connection, table));
            await Refused(connection, Inserts[table], b, "new row violates row-level security policy");
            Assert.Equal(0L, await Visible(connection, table, b));
            Assert.Equal(0, await Run(connection, $"DELETE FROM app.{table} WHERE user_id = $1", b));
            await Refused(connection, $"UPDATE app.{table} SET user_id = user_id WHERE user_id = $1", a,
                "permission denied");

            await SetTenant(connection, "");
            Assert.Empty(await Visible(connection, table));
            await Refused(connection, Inserts[table], a, "new row violates row-level security policy");
            Assert.Equal(0, await Run(connection, $"DELETE FROM app.{table} WHERE user_id = ANY ($1)", new[] { a, b }));

            await SetTenant(connection, b.ToString());
            Assert.Equal(new[] { $"{b}|{await Count(admin, table, b)}" }, await Visible(connection, table));
            Assert.Equal(0L, await Visible(connection, table, a));
            Assert.Equal(0, await Run(connection, $"DELETE FROM app.{table} WHERE user_id = $1", a));
            Assert.Equal(bRows, await Rows(admin, [b]));
        }
        await SetTenant(connection, "");
    }

    /// <summary>
    /// The account purge store's statements for the three relations, in its order, through the persistence context
    /// and transaction-scoped tenant setting, as the runtime login. The full purge also touches legacy relations that
    /// the numbered schema does not grant to the runtime group, so it runs separately as the relation owner.
    /// </summary>
    private static async Task<int> RuntimeErase(string runtime, Guid owner)
    {
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(runtime).Options);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, owner);
            var purged = await db.WorkoutPlanResolveCommands.Where(x => x.UserId == owner).ExecuteDeleteAsync();
            purged += await db.WorkoutPlanSnapshots.Where(x => x.UserId == owner).ExecuteDeleteAsync();
            purged += await db.WorkoutPlanOccurrenceOverrides.Where(x => x.UserId == owner).ExecuteDeleteAsync();
            Assert.False(await db.WorkoutPlanResolveCommands.AnyAsync(x => x.UserId == owner)
                         || await db.WorkoutPlanSnapshots.AnyAsync(x => x.UserId == owner)
                         || await db.WorkoutPlanOccurrenceOverrides.AnyAsync(x => x.UserId == owner));
            await transaction.CommitAsync();
            return purged;
        });
    }

    /// <summary>The existing account purge flow, unchanged, on the given persistence context.</summary>
    private static async Task<int> Purge(PostgresDbContext context, Guid owner)
    {
        await using var db = context;
        var result = await new PostgresAccountPurgeStore(db, TimeProvider.System).PurgeAccountDataAsync(owner);
        Assert.True(result.Succeeded);
        return result.PurgedRecordCount;
    }

    /// <summary>The existing rolling-plan use case and store, unchanged, committing for one owner.</summary>
    private static Task<RollingPlanResolutionResponse> Resolve(PostgresDbContext context, TimeProvider clock, Guid owner,
        ResolveWorkoutPlanRequest request) =>
        new ResolveRollingPlanUseCase(new PostgresRollingPlanStore(context, clock)).ExecuteAsync(owner, request);

    /// <summary>One owner's plans, days and the three relations, as counts and content digests.</summary>
    private static async Task<string[]> OwnerPlanState(string admin, Guid owner) => [
        .. await Rows(admin, [owner]),
        .. await Lines(admin, """
            SELECT concat_ws('|', 'plans', count(*), md5(string_agg(t::text, ',' ORDER BY id)))
            FROM app.workout_plans t WHERE user_id = $1
            UNION ALL
            SELECT concat_ws('|', 'days', count(*), md5(string_agg(t::text, ',' ORDER BY id)))
            FROM app.workout_days t WHERE user_id = $1
            """, owner)];

    private static Task SetTenant(NpgsqlConnection connection, string owner) =>
        Run(connection, "SELECT set_config('app.user_id', $1, false)", owner);

    private static async Task<string[]> Visible(NpgsqlConnection connection, string table)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT user_id::text || '|' || count(*) FROM app.{table} GROUP BY user_id ORDER BY 1", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
        return lines.ToArray();
    }

    private static async Task<long> Visible(NpgsqlConnection connection, string table, Guid owner)
    {
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM app.{table} WHERE user_id = $1", connection);
        command.Parameters.Add(new NpgsqlParameter { Value = owner });
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<int> Run(NpgsqlConnection connection, string sql, object argument)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter { Value = argument });
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task Refused(NpgsqlConnection connection, string sql, object argument, string message)
    {
        var failure = await Assert.ThrowsAsync<PostgresException>(() => Run(connection, sql, argument));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, failure.SqlState);
        Assert.StartsWith(message, failure.MessageText, StringComparison.Ordinal);
    }

    /// <summary>The setup authority creates the synthetic account parent; it never runs the runtime controls.</summary>
    private static async Task<Guid> Provision(string admin)
    {
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(admin).Options);
        var owner = Guid.NewGuid();
        var now = DateTime.UtcNow;
        db.Users.Add(new UserRecord
        {
            Id = owner,
            Email = $"l023-{owner:N}@example.invalid",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now
        });
        await db.SaveChangesAsync();
        return owner;
    }

    private static async Task<long[]> Pinned(string admin) => (await Lines(admin,
        "SELECT ('app.' || t)::regclass::oid::text FROM unnest($1::text[]) WITH ORDINALITY AS u(t, n) ORDER BY n",
        (object)Targets)).Select(long.Parse).ToArray();

    private static Task<long> Count(string admin, string table, Guid owner, string column = "user_id") =>
        LegacyRollingPlan022Fixture.Scalar(admin, $"SELECT count(*) FROM app.{table} WHERE {column} = '{owner}'");

    /// <summary>All owners with rows in any of the three relations, enumerated by the setup authority.</summary>
    private static async Task<Guid[]> Owners(string admin) => (await Lines(admin, """
        SELECT user_id::text FROM app.workout_plan_occurrence_overrides UNION
        SELECT user_id::text FROM app.workout_plan_resolve_commands UNION
        SELECT user_id::text FROM app.workout_plan_snapshots ORDER BY 1
        """)).Select(Guid.Parse).ToArray();

    /// <summary>Per owner and relation: row count and content digest.</summary>
    private static Task<string[]> Rows(string admin, Guid[] owners) => Lines(admin, """
        SELECT concat_ws('|', 'overrides', user_id, count(*), md5(string_agg(t::text, ',' ORDER BY id)))
        FROM app.workout_plan_occurrence_overrides t WHERE user_id = ANY ($1) GROUP BY user_id
        UNION ALL
        SELECT concat_ws('|', 'resolve', user_id, count(*), md5(string_agg(t::text, ',' ORDER BY id)))
        FROM app.workout_plan_resolve_commands t WHERE user_id = ANY ($1) GROUP BY user_id
        UNION ALL
        SELECT concat_ws('|', 'snapshots', user_id, count(*), md5(string_agg(t::text, ',' ORDER BY id)))
        FROM app.workout_plan_snapshots t WHERE user_id = ANY ($1) GROUP BY user_id
        ORDER BY 1
        """, owners);

    private static Task<string[]> TargetAcl(string admin) => Lines(admin, """
        SELECT relname || '|' || coalesce(relacl::text, '') FROM pg_class
        WHERE relnamespace = 'app'::regnamespace AND relname = ANY ($1::text[]) ORDER BY 1
        """, (object)Targets);

    /// <summary>
    /// The catalog and content a backup must carry, without OIDs: target and other relation security, policies,
    /// the full ledger with timestamps, metadata and the per-owner digests of the three relations.
    /// </summary>
    private static Task<string[]> PortableState(string admin) => Lines(admin, """
        SELECT 'target|' || c.relname || '|' || c.relowner::regrole || '|' || c.relrowsecurity
                || '|' || c.relforcerowsecurity || '|' || coalesce(c.relacl::text, '') || '|' || coalesce((
                    SELECT string_agg(a.attname || '=' || a.attacl::text, ',' ORDER BY a.attnum)
                    FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attacl IS NOT NULL), '')
        FROM pg_class c WHERE c.relnamespace = 'app'::regnamespace AND c.relname = ANY ($1::text[])
        UNION ALL
        SELECT 'policy|' || n.nspname || '.' || c.relname || '|' || p.polname || '|' || p.polcmd::text
                || '|' || p.polpermissive || '|' || p.polroles::regrole[]::text
                || '|' || coalesce(pg_get_expr(p.polqual, p.polrelid), '')
                || '|' || coalesce(pg_get_expr(p.polwithcheck, p.polrelid), '')
        FROM pg_policy p JOIN pg_class c ON c.oid = p.polrelid JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname IN ('app', 'ops', 'catalog')
        UNION ALL
        SELECT 'relation|' || n.nspname || '.' || c.relname || '|' || c.relkind::text || '|' || c.relowner::regrole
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
        line.StartsWith("relation|app.barcode_misses", StringComparison.Ordinal);

    /// <summary>Everything except the 023 receipt time and the pass time each completed migrate run rewrites.</summary>
    private static string[] Prior(IEnumerable<string> state) => PassTimeless(state)
        .Where(l => !IsReceiptAbove022(l)).ToArray();

    private static string[] PassTimeless(IEnumerable<string> state) => state.Select(l =>
        l.StartsWith("metadata|", StringComparison.Ordinal) ? l[..l.LastIndexOf('|')] : l).ToArray();

    private Task Dump(string database, string file) =>
        Tool("pg_dump", database, "--format=custom", "--file", file);

    private Task Restore(string database, string file) =>
        Tool("pg_restore", database, "--exit-on-error", "--single-transaction", file);

    /// <summary>Runs the PostgreSQL client tool of the server's major version as the setup authority.</summary>
    private async Task Tool(string tool, string database, params string[] arguments)
    {
        var target = new NpgsqlConnectionStringBuilder(fx.Admin(database));
        var server = Assert.Single(await Lines(target.ConnectionString, "SELECT current_setting('server_version_num')"));
        using var version = Process.Start(new ProcessStartInfo(tool, "--version") { RedirectStandardOutput = true })!;
        var reported = (await version.StandardOutput.ReadToEndAsync()).Trim();
        await version.WaitForExitAsync();
        Assert.Contains($") {server[..2]}.", reported);
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "--host", target.Host!, "--port", target.Port.ToString(CultureInfo.InvariantCulture),
                     "--username", target.Username!, "--dbname", database, "--no-password" }.Concat(arguments))
            start.ArgumentList.Add(argument);
        if (!string.IsNullOrEmpty(target.Password)) start.Environment["PGPASSWORD"] = target.Password;
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"{tool} exited {process.ExitCode}: {await error}");
        output.WriteLine($"{tool} {database}: exit 0 ({reported})");
    }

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
