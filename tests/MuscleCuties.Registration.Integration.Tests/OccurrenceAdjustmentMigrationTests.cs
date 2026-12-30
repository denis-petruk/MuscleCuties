using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>Checks the actual numbered schema with a separate non-owner login. Admin only makes disposable parents.</summary>
public sealed class OccurrenceAdjustmentMigrationTests : IAsyncLifetime
{
    private const string Table = "app.workout_occurrence_prescription_adjustments";
    private readonly string login = "mc_test_edit_" + Guid.NewGuid().ToString("N");
    private readonly string password = Guid.NewGuid().ToString("N");
    private readonly Guid a = Guid.NewGuid(), b = Guid.NewGuid(), pa = Guid.NewGuid(), pb = Guid.NewGuid(),
        da = Guid.NewGuid(), db = Guid.NewGuid(), da2 = Guid.NewGuid();
    private string setup = "", runtime = "";
    private bool roleCreated;

    public async Task InitializeAsync()
    {
        if (!PostgresTestEnvironment.IsConfigured) return;
        var cs = new NpgsqlConnectionStringBuilder(PostgresTestEnvironment.RequireConnection("MC_REGISTRATION_WRITE_TEST_POSTGRES"));
        Assert.Equal("127.0.0.1", cs.Host);
        Assert.StartsWith("mc_test_", cs.Database, StringComparison.Ordinal);
        setup = cs.ConnectionString;
        await using var admin = await Open(setup);
        await using var tx = await admin.BeginTransactionAsync();
        await NonQuery(admin, $"CREATE ROLE {login} LOGIN NOINHERIT NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '{password}'");
        await NonQuery(admin, $"GRANT musclecuties_app TO {login}");
        foreach (var (user, plan, day) in new[] { (a, pa, da), (b, pb, db) })
        {
            await NonQuery(admin, """
                INSERT INTO app.users (id,email,credential_type,created_at,updated_at,is_onboarding_complete)
                VALUES ($1,$2,'fixture',now(),now(),false)
                """, user, $"{user:N}@example.invalid");
            await NonQuery(admin, """
                INSERT INTO app.workout_plans (id,user_id,name,is_active,created_at)
                VALUES ($1,$2,'Synthetic',true,now())
                """, plan, user);
            await MakeDay(admin, day, user, plan);
        }
        await MakeDay(admin, da2, a, pa);
        await tx.CommitAsync();
        roleCreated = true;
        runtime = new NpgsqlConnectionStringBuilder(setup) { Username = login, Password = password, Pooling = false }.ConnectionString;
    }

    private static Task<int> MakeDay(NpgsqlConnection c, Guid day, Guid owner, Guid plan) => NonQuery(c, """
        INSERT INTO app.workout_days (id,user_id,workout_plan_id,day_of_week,workout_type,name,week_index,is_removed_by_safety)
        VALUES ($1,$2,$3,1,'Strength','Synthetic day',1,false)
        """, day, owner, plan);

    public async Task DisposeAsync()
    {
        if (!roleCreated) return;
        await using var admin = await Open(setup);
        await using var tx = await admin.BeginTransactionAsync();
        await NonQuery(admin, "DELETE FROM app.users WHERE id IN ($1,$2)", a, b);
        await NonQuery(admin, $"DROP ROLE {login}");
        await tx.CommitAsync();
    }

    [PostgresFact]
    public async Task BothTenantsSeeOnlyTheirTypedOwnPrescription()
    {
        foreach (var (user, plan, day) in new[] { (a, pa, da), (b, pb, db) })
            await InRole(user, async c => Assert.Equal(1, await Insert(c, user, day, plan)));
        foreach (var (user, own, other) in new[] { (a, da, db), (b, db, da) })
            await InRole(user, async c =>
            {
                await using var ctx = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(c).Options);
                var row = Assert.Single(await ctx.OccurrencePrescriptionAdjustments.AsNoTracking()
                    .Where(x => x.WorkoutDayId == own || x.WorkoutDayId == other).ToListAsync());
                Assert.Equal(user, row.UserId);
                Assert.Equal(own, row.WorkoutDayId);
                Assert.Equal(3, Assert.Single(row.BeforePrescription.Slots).WorkingSets);
                Assert.Equal(2, Assert.Single(row.AfterPrescription.Slots).WorkingSets);
                Assert.Equal(0, await NonQuery(c, $"UPDATE {Table} SET occurrence_version=2 WHERE workout_day_id=$1", other));
            });
    }

    [PostgresFact]
    public async Task ForeignOrMissingTenantCannotWriteAndMissingTenantCannotRead()
    {
        await InRole(a, async c => Assert.Equal(1, await Insert(c, a, da, pa)));
        foreach (var owner in new Guid?[] { b, null })
        {
            var err = await Assert.ThrowsAsync<PostgresException>(() => InRole(owner, c => Insert(c, a, da2, pa)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, err.SqlState);
            await InRole(owner, async c =>
            {
                Assert.Equal(0L, await Scalar(c, $"SELECT count(*) FROM {Table} WHERE workout_day_id=$1", da));
                Assert.Equal(0, await NonQuery(c, $"UPDATE {Table} SET occurrence_version=2 WHERE workout_day_id=$1", da));
            });
        }
        await InRole(a, async c => Assert.Equal(1L, await Scalar(c, $"SELECT occurrence_version FROM {Table} WHERE workout_day_id=$1", da)));
    }

    [PostgresTheory]
    [InlineData(true, "fk_occurrence_adjustment_owner_day")]
    [InlineData(false, "fk_occurrence_adjustment_owner_plan")]
    public async Task OwnedRowFailsTheSpecificForeignParentConstraint(bool foreignDay, string fk)
    {
        await InRole(a, async c => Assert.Equal(1, await Insert(c, a, da, pa)));
        await InRole(b, async c => Assert.Equal(1, await Insert(c, b, db, pb)));
        var err = await Assert.ThrowsAsync<PostgresException>(() =>
            InRole(a, c => Insert(c, a, foreignDay ? db : da2, foreignDay ? pa : pb)));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, err.SqlState);
        Assert.Equal(fk, err.ConstraintName);
        foreach (var (user, day) in new[] { (a, da), (b, db) })
            await InRole(user, async c =>
            {
                Assert.Equal(1L, await Scalar(c, $"SELECT count(*) FROM {Table} WHERE user_id=$1", user));
                Assert.Equal(1L, await Scalar(c, $"SELECT occurrence_version FROM {Table} WHERE workout_day_id=$1", day));
            });
    }

    [PostgresFact]
    public async Task VersionedTombstoneRemainsUniqueAndCannotBeDeleted()
    {
        await InRole(a, async c =>
        {
            Assert.Equal(1, await Insert(c, a, da, pa));
            Assert.Equal(1, await NonQuery(c, $"UPDATE {Table} SET occurrence_version=2,status='Undone',undone_at_utc=now() WHERE workout_day_id=$1 AND occurrence_version=1", da));
        });
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => InRole(a, c => Insert(c, a, da, pa)));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
        Assert.Equal("pk_occurrence_adjustment", duplicate.ConstraintName);
        var forbidden = await Assert.ThrowsAsync<PostgresException>(() => InRole(a, c => NonQuery(c, $"DELETE FROM {Table} WHERE workout_day_id=$1", da)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, forbidden.SqlState);
        await InRole(a, async c => Assert.Equal(2L, await Scalar(c, $"SELECT occurrence_version FROM {Table} WHERE workout_day_id=$1 AND status='Undone'", da)));
    }

    [PostgresTheory]
    [InlineData("schema_version=2", "version")]
    [InlineData("occurrence_version=0", "version")]
    [InlineData("kind='Unknown'", "kind")]
    [InlineData("status='Undone'", "status")]
    [InlineData("proposal_fingerprint='short'", "fingerprints")]
    [InlineData("before_prescription='{}'::jsonb", "before")]
    [InlineData("after_prescription=jsonb_set(after_prescription,'{slots}','[]')", "after")]
    public async Task InvalidStateOrPayloadIsNotPersisted(string mutation, string constraint)
    {
        await InRole(a, async c => Assert.Equal(1, await Insert(c, a, da, pa)));
        var failure = await Assert.ThrowsAsync<PostgresException>(() =>
            InRole(a, c => NonQuery(c, $"UPDATE {Table} SET {mutation} WHERE workout_day_id=$1", da)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.Equal("ck_occurrence_adjustment_" + constraint, failure.ConstraintName);
        await InRole(a, async c => Assert.Equal(1L, await Scalar(c,
            $"SELECT occurrence_version FROM {Table} WHERE workout_day_id=$1 AND schema_version=1 AND status='Active'", da)));
    }

    [PostgresFact]
    public async Task MaterializationRefusesDuplicateSlotLineageInAnOtherwiseWellFormedEnvelope()
    {
        await InRole(a, async c =>
        {
            Assert.Equal(1, await Insert(c, a, da, pa));
            Assert.Equal(1, await NonQuery(c, $"""
                UPDATE {Table} SET after_prescription=jsonb_set(after_prescription,ARRAY['slots'],
                    (after_prescription->'slots') || (after_prescription->'slots')) WHERE workout_day_id=$1
                """, da));
            await using var ctx = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(c).Options);
            await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => ctx.OccurrencePrescriptionAdjustments
                .AsNoTracking().SingleAsync(x => x.UserId == a && x.WorkoutDayId == da));
        });
    }

    [PostgresFact]
    public async Task CatalogRequiresForcePolicyBothPredicatesAndOnlyScopedGrants()
    {
        await InRole(a, async c =>
        {
            Assert.Equal(true, await Scalar(c, $"SELECT relrowsecurity AND relforcerowsecurity AND pg_get_userbyid(relowner) NOT IN (current_user,session_user) FROM pg_class WHERE oid='{Table}'::regclass"));
            Assert.Equal(1L, await Scalar(c, $"SELECT count(*) FROM pg_policy WHERE polrelid='{Table}'::regclass"));
            Assert.Equal(true, await Scalar(c, """
                SELECT cmd='ALL' AND roles=ARRAY['musclecuties_app']::name[] AND qual=with_check
                  AND qual LIKE '%app.user_id%' FROM pg_policies
                WHERE schemaname='app' AND tablename='workout_occurrence_prescription_adjustments'
                """));
            foreach (var p in new[] { "SELECT","INSERT","UPDATE","DELETE","TRUNCATE","REFERENCES","TRIGGER" })
                Assert.Equal(p is "SELECT" or "INSERT" or "UPDATE", await Scalar(c, $"SELECT has_table_privilege(current_user,'{Table}',$1)",p));
        });
    }

    private static Task<int> Insert(NpgsqlConnection c, Guid owner, Guid day, Guid plan)
    {
        const string prescription = """
            {"slots":[{"planningSessionIndex":1,"slotId":"main","sourceExerciseId":10,"exerciseId":20,"warmupSets":1,"workingSets":3,"minReps":6,"maxReps":10,"targetRir":null,"restSeconds":90,"loadKg":null,"loadStatus":"CalibrationRequired","supersetGroupId":null,"unilateral":false}],"timing":{"preparation":60,"setup":30,"warmup":60,"work":120,"rest":180,"transition":0,"cooldown":0,"uncertainty":0,"mandatoryCardio":0,"optionalWalking":0}}
            """;
        var shorter = prescription.Replace("\"workingSets\":3", "\"workingSets\":2", StringComparison.Ordinal)
            .Replace("\"rest\":180", "\"rest\":90", StringComparison.Ordinal)
            .Replace("\"work\":120","\"work\":80",StringComparison.Ordinal);
        return NonQuery(c, $"""
            INSERT INTO {Table} (user_id,workout_day_id,plan_id,source_id,revision_id,adjustment_id,occurrence_version,
                schema_version,kind,status,baseline_fingerprint,proposal_fingerprint,before_prescription,after_prescription,created_at_utc)
            VALUES ($1,$2,$3,$4,$5,$6,1,1,'Shorter','Active',repeat('a',64),repeat('b',64),$7::jsonb,$8::jsonb,now())
            """, owner,day,plan,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),prescription,shorter);
    }

    private async Task InRole(Guid? owner, Func<NpgsqlConnection,Task> action)
    {
        await using var c = await Open(runtime);
        await using var tx = await c.BeginTransactionAsync();
        await NonQuery(c, "SET LOCAL ROLE musclecuties_app");
        Assert.Equal(login, await Scalar(c, "SELECT session_user::text"));
        Assert.Equal("musclecuties_app", await Scalar(c, "SELECT current_user::text"));
        Assert.Equal(true, await Scalar(c, "SELECT count(*)=2 AND bool_and(NOT rolsuper AND NOT rolbypassrls AND NOT rolcreaterole) FROM pg_roles WHERE rolname IN (session_user,current_user)"));
        if (owner.HasValue)
            Assert.Equal(owner.Value.ToString(), await Scalar(c, "SELECT set_config('app.user_id',$1,true)",owner.Value.ToString()));
        else
            Assert.Equal(true, await Scalar(c, "SELECT NULLIF(current_setting('app.user_id',true),'') IS NULL"));
        await action(c);
        await tx.CommitAsync();
    }

    private static async Task<NpgsqlConnection> Open(string cs)
    {
        var c = new NpgsqlConnection(cs);
        await c.OpenAsync();
        return c;
    }

    private static NpgsqlCommand Command(NpgsqlConnection c, string sql, object[] values)
    {
        var cmd = new NpgsqlCommand(sql, c);
        foreach (var value in values) cmd.Parameters.Add(new NpgsqlParameter { Value = value });
        return cmd;
    }
    private static async Task<int> NonQuery(NpgsqlConnection c,string sql,params object[] values)
    {
        await using var cmd = Command(c,sql,values);
        return await cmd.ExecuteNonQueryAsync();
    }
    private static async Task<object?> Scalar(NpgsqlConnection c,string sql,params object[] values)
    {
        await using var cmd = Command(c,sql,values);
        return await cmd.ExecuteScalarAsync();
    }
}
