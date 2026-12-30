using System.Security.Cryptography;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>Runs against the official numbered install, not an EF model-first fixture.</summary>
public sealed class LegacyRollingPlanMigrationTests
{
    [PostgresFact]
    public async Task NumberedLedgerMatchesEveryEmbeddedPayloadIncludingTheRepair()
    {
        var scripts = PostgresSchemaMigrations.Scripts.Prepend(PostgresSchemaMigrations.BaselineScript).ToArray();
        var repair = Assert.Single(scripts, s => s.ScriptName == "023_legacy_rolling_plan_provisioning.sql");
        Assert.Equal(23, repair.Version);
        Assert.False(repair.RunsOutsideTransaction);

        await using var db = await OpenFixture();
        await using var query = new NpgsqlCommand(
            "SELECT version, script_name, checksum_sha256 FROM ops.schema_migrations ORDER BY version", db);
        await using var rows = await query.ExecuteReaderAsync();
        var assembly = typeof(PostgresSchemaMigrations).Assembly;
        foreach (var script in scripts)
        {
            Assert.True(await rows.ReadAsync());
            Assert.Equal(script.Version, rows.GetInt32(0));
            Assert.Equal(script.ScriptName, rows.GetString(1));
            await using var payload = assembly.GetManifestResourceStream(script.ResourceName);
            Assert.NotNull(payload);
            Assert.Equal(Convert.ToHexStringLower(await SHA256.HashDataAsync(payload)), rows.GetString(2));
        }
        Assert.False(await rows.ReadAsync());
    }

    [PostgresTheory]
    [InlineData("workout_plan_occurrence_overrides")]
    [InlineData("workout_plan_resolve_commands")]
    [InlineData("workout_plan_snapshots")]
    public async Task OnlyTheOwnerScopedAppendReadEraseContractIsInstalled(string table)
    {
        await using var db = await OpenFixture();
        await using var query = new NpgsqlCommand("""
            SELECT c.relrowsecurity AND c.relforcerowsecurity, p.polname, p.polcmd::text,
                   p.polpermissive AND p.polroles = ARRAY[0::oid],
                   pg_get_expr(p.polqual, c.oid), pg_get_expr(p.polwithcheck, c.oid),
                   ARRAY(SELECT a.privilege_type FROM aclexplode(c.relacl) a
                         WHERE a.grantee <> c.relowner
                         ORDER BY a.privilege_type),
                   NOT EXISTS (SELECT 1 FROM aclexplode(c.relacl) a WHERE a.grantee <> c.relowner AND
                               (a.grantee <> 'musclecuties_app'::regrole OR a.is_grantable)),
                   NOT has_table_privilege('musclecuties_app', c.oid, 'UPDATE, TRUNCATE, REFERENCES, TRIGGER')
            FROM pg_class c JOIN pg_policy p ON p.polrelid = c.oid
            WHERE c.oid = to_regclass($1)
            """, db);
        query.Parameters.Add(new NpgsqlParameter { Value = "app." + table });
        await using var row = await query.ExecuteReaderAsync();
        Assert.True(await row.ReadAsync());
        Assert.True(row.GetBoolean(0));
        Assert.Equal("tenant_isolation", row.GetString(1));
        Assert.Equal("*", row.GetString(2));
        Assert.True(row.GetBoolean(3));
        const string tenant = "(user_id = (NULLIF(current_setting('app.user_id'::text, true), ''::text))::uuid)";
        Assert.Equal(tenant, row.GetString(4));
        Assert.Equal(tenant, row.GetString(5));
        Assert.Equal(new[] { "DELETE", "INSERT", "SELECT" }, row.GetFieldValue<string[]>(6));
        Assert.True(row.GetBoolean(7));
        Assert.True(row.GetBoolean(8));
        Assert.False(await row.ReadAsync());
    }

    private static async Task<NpgsqlConnection> OpenFixture()
    {
        var fixture = new NpgsqlConnectionStringBuilder(
            PostgresTestEnvironment.RequireConnection("MC_REGISTRATION_WRITE_TEST_POSTGRES"));
        Assert.Equal("127.0.0.1", fixture.Host);
        Assert.StartsWith("mc_test_", fixture.Database, StringComparison.Ordinal);
        var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync();
        return db;
    }
}
