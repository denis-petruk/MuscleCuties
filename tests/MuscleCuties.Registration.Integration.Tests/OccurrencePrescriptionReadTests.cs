using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Npgsql;
using Xunit;
using S = MuscleCuties.Core.Domain.Workout.Planning.OccurrenceProjectionStatus;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>Reads one occurrence through the real reader as a separate non-owner login and proves zero writes.</summary>
public sealed class OccurrencePrescriptionReadTests : IAsyncLifetime
{
    private const string Edits = "app.workout_occurrence_prescription_adjustments";
    private readonly string login = "mc_test_read_" + Guid.NewGuid().ToString("N");
    private readonly string password = Guid.NewGuid().ToString("N");
    // Owner a has two real plans (pa active with days da/da2 on the same weekday in different weeks; pa2 a valid
    // second plan with day dx). Owner b is a separate tenant with the same shape.
    private readonly Guid a = Guid.NewGuid(), b = Guid.NewGuid(), pa = Guid.NewGuid(), pa2 = Guid.NewGuid(),
        pb = Guid.NewGuid(), da = Guid.NewGuid(), da2 = Guid.NewGuid(), dx = Guid.NewGuid(), db = Guid.NewGuid();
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
        // A database prepared with only migrations and the seed has no runtime grants; the documented operator
        // script is idempotent, so apply it before reading as a member of the runtime group.
        await NonQuery(admin, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "services", "postgresql", "roles-and-grants.sql")));
        await using var tx = await admin.BeginTransactionAsync();
        await NonQuery(admin, $"CREATE ROLE {login} LOGIN INHERIT NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD '{password}'");
        await NonQuery(admin, $"GRANT musclecuties_app TO {login}");
        foreach (var user in new[] { a, b })
            await NonQuery(admin, """
                INSERT INTO app.users (id,email,credential_type,created_at,updated_at,is_onboarding_complete)
                VALUES ($1,$2,'fixture',now(),now(),false)
                """, user, $"{user:N}@example.invalid");
        await Plan(admin, pa2, a, "2026-01-01");
        await Plan(admin, pa, a, "2026-01-02");
        await Plan(admin, pb, b, "2026-01-02");
        await Day(admin, da, a, pa, 1);
        await Day(admin, da2, a, pa, 2);
        await Day(admin, dx, a, pa2, 1);
        await Day(admin, db, b, pb, 1);
        // Rows are inserted out of slot order; the same exercise fills two slots of da.
        foreach (var (day, slot, index, exercise, sets, reps) in new[]
                 {
                     (da, "upper-pull", 0, 20, 2, 12), (da, "knee-dominant", 0, 10, 3, 8), (da, "knee-dominant", 1, 10, 3, 8),
                     (da2, "knee-dominant", 0, 10, 4, 8), (dx, "knee-dominant", 0, 10, 3, 8), (db, "knee-dominant", 0, 10, 3, 8)
                 })
            await NonQuery(admin, """
                INSERT INTO app.workout_day_exercises (id,user_id,workout_day_id,exercise_id,planning_slot_id,
                    planning_session_index,sets,optional_sets,reps,target_repetitions_in_reserve,is_optional,is_removed_by_readiness)
                VALUES ($1,(SELECT user_id FROM app.workout_days WHERE id=$2),$2,$3,$4,$5,$6,0,$7,2,false,false)
                """, Guid.NewGuid(), day, exercise, slot, index, sets, reps);
        await tx.CommitAsync();
        roleCreated = true;
        runtime = new NpgsqlConnectionStringBuilder(setup) { Username = login, Password = password, Pooling = false }.ConnectionString;
    }

    private static Task<int> Plan(NpgsqlConnection c, Guid plan, Guid owner, string created) => NonQuery(c, """
        INSERT INTO app.workout_plans (id,user_id,name,is_active,created_at) VALUES ($1,$2,'Synthetic',true,$3::timestamp)
        """, plan, owner, created);

    private static Task<int> Day(NpgsqlConnection c, Guid day, Guid owner, Guid plan, int week) => NonQuery(c, """
        INSERT INTO app.workout_days (id,user_id,workout_plan_id,day_of_week,workout_type,name,week_index,is_removed_by_safety)
        VALUES ($1,$2,$3,1,'Strength','Synthetic day',$4,false)
        """, day, owner, plan, week);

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
    public async Task TheExactOccurrenceProjectsAndProposesWithoutWritingAnyRow()
    {
        var before = await Fingerprint();
        var shorter = await Read(a, new(da, pa, pa, RollingAdjustmentKind.Shorter, 1000));
        var projection = shorter.Projection;
        Assert.Equal(S.Available, projection.Status);
        Assert.Equal([(0, "knee-dominant"), (0, "upper-pull"), (1, "knee-dominant")],
            projection.Effective.Select(s => (s.PlanningSessionIndex, s.SlotId)));
        Assert.All(projection.Effective, s => Assert.Equal(OccurrencePrescriptionRule.DefaultRestSeconds(s.MinReps), s.RestSeconds));
        Assert.All(projection.Effective, s => Assert.Null(s.LoadKg));
        // Measured from the stored rows: work 3x8x4x2 + 2x12x4 = 288; rest 2x150x2 + 90 = 690; setup 90;
        // two transitions 120; uncertainty 118.8; plus preparation 60 and cool-down 120.
        Assert.Equal(new OccurrenceComponentSeconds(60, 90, 0, 288, 690, 120, 120, 118.8m, 0, 0), projection.EffectiveSeconds);
        var proposal = Assert.IsType<OccurrenceProposal>(shorter.Proposal);
        Assert.Equal(S.Available, proposal.Status);
        Assert.True(proposal.AfterSeconds!.Capped <= 1000m);
        // Ties remove from the last slot in canonical order: 1486.8 -> 1286.6 -> 1086.4 -> 886.2.
        Assert.Equal([2, 2, 1], proposal.After.Select(s => s.WorkingSets));
        Assert.Equal(886.2m, proposal.AfterSeconds.Capped);
        Assert.Equal(1486.8m, proposal.BeforeSeconds!.Capped);
        Assert.Equal(proposal.ProposalFingerprint, (await Read(a, new(da, pa, pa, RollingAdjustmentKind.Shorter, 1000))).Proposal!.ProposalFingerprint);

        var easier = (await Read(a, new(da, pa, pa, RollingAdjustmentKind.EasierVariation))).Proposal!;
        Assert.Equal([2, 1, 2], easier.After.Select(s => s.WorkingSets));
        Assert.All(easier.After, s => Assert.Equal(3, s.TargetRir));
        Assert.NotEqual(proposal.ProposalFingerprint, easier.ProposalFingerprint);

        var swap = await Read(a, new(da, pa, pa, RollingAdjustmentKind.SafeSwap, null, 1, "knee-dominant", 10));
        Assert.Contains(swap.Proposal!.Status, new[] { S.NoChange, S.Missing });
        Assert.Null(swap.Proposal.ProposalFingerprint);
        var unknown = await Read(a, new(da, pa, pa, RollingAdjustmentKind.SafeSwap, null, 1, "knee-dominant", int.MaxValue));
        Assert.Equal(S.Missing, unknown.Proposal!.Status);
        Assert.Null(unknown.Proposal.ProposalFingerprint);

        // Same weekday, other week: its own stamp and measurements, never the first day's.
        var week2 = (await Read(a, new(da2, pa, pa))).Projection;
        Assert.Equal([4], week2.Effective.Select(s => s.WorkingSets));
        Assert.NotEqual(projection.EffectiveStamp, week2.EffectiveStamp);
        Assert.Equal(before, await Fingerprint());
    }

    [PostgresFact]
    public async Task AMismatchedDayAndPlanOrAnotherTenantGetsNoProjectionProposalOrWrite()
    {
        var before = await Fingerprint();
        var valid = await Read(a, new(dx, pa2, pa2, RollingAdjustmentKind.EasierVariation));
        Assert.Equal(S.Available, valid.Proposal!.Status);
        foreach (var (owner, request) in new (Guid, OccurrencePrescriptionReadRequest)[]
                 {
                     (a, new(da, pa2, pa2, RollingAdjustmentKind.EasierVariation)),
                     (a, new(dx, pa, pa, RollingAdjustmentKind.EasierVariation)),
                     (a, new(da, pa, pa2, RollingAdjustmentKind.EasierVariation)),
                     (a, new(db, pb, pb, RollingAdjustmentKind.EasierVariation)),
                     (b, new(da, pa, pa, RollingAdjustmentKind.EasierVariation))
                 })
        {
            var response = await Read(owner, request);
            Assert.Equal((RollingPlanResolutionOutcome.Unsolved, RollingPlanReason.OccurrenceStale),
                (response.Outcome, response.ReasonCode));
            Assert.Empty(response.Projection.Effective);
            Assert.Null(response.Projection.EffectiveStamp);
            Assert.Null(response.Proposal);
        }
        var other = await Read(b, new(db, pb, pb, RollingAdjustmentKind.EasierVariation));
        Assert.Equal(S.Available, other.Proposal!.Status);
        Assert.NotEqual(valid.Proposal.EffectiveStamp, other.Proposal.EffectiveStamp);
        Assert.Equal(before, await Fingerprint());
    }

    [PostgresFact]
    public async Task TheActiveEditIsTheEffectiveViewAndItsTombstoneRestoresTheBaseline()
    {
        var baseline = (await Read(a, new(da, pa, pa))).Projection;
        var adjustment = Guid.NewGuid();
        await Edit(baseline.BaselineFingerprint!, adjustment, "Active");
        var before = await Fingerprint();
        var active = await Read(a, new(da, pa, pa, RollingAdjustmentKind.EasierVariation));
        Assert.Equal(adjustment, active.Projection.ActiveAdjustmentId);
        Assert.Equal([2, 2, 2], active.Projection.Effective.Select(s => s.WorkingSets));
        Assert.Equal(baseline.Baseline, active.Projection.Baseline);
        Assert.Equal(S.AlreadyAdjusted, active.Proposal!.Status);
        Assert.NotEqual(baseline.EffectiveStamp, active.Projection.EffectiveStamp);

        Assert.Equal(before, await Fingerprint());

        await Edit(baseline.BaselineFingerprint!, adjustment, "Undone");
        before = await Fingerprint();
        var undone = (await Read(a, new(da, pa, pa))).Projection;
        Assert.Equal(baseline.Effective, undone.Effective);
        Assert.Equal(baseline.EffectiveStamp, undone.EffectiveStamp);

        Assert.Equal(before, await Fingerprint());

        await Edit(new string('c', 64), adjustment, "Active");
        before = await Fingerprint();
        var stale = await Read(a, new(da, pa, pa, RollingAdjustmentKind.Shorter, 600));
        Assert.Equal(S.Stale, stale.Projection.Status);
        Assert.Equal(S.Stale, stale.Proposal!.Status);
        Assert.Null(stale.Proposal.ProposalFingerprint);
        Assert.Empty(stale.Projection.Effective);
        Assert.Equal(before, await Fingerprint());
    }

    private async Task Edit(string baselineFingerprint, Guid adjustment, string status)
    {
        const string slots = """
            [{"planningSessionIndex":0,"slotId":"knee-dominant","sourceExerciseId":10,"exerciseId":10,"warmupSets":0,"workingSets":2,"minReps":8,"maxReps":8,"targetRir":2,"restSeconds":150,"loadKg":null,"loadStatus":"NotPrescribed","supersetGroupId":null,"unilateral":false},
             {"planningSessionIndex":0,"slotId":"upper-pull","sourceExerciseId":20,"exerciseId":20,"warmupSets":0,"workingSets":2,"minReps":12,"maxReps":12,"targetRir":2,"restSeconds":90,"loadKg":null,"loadStatus":"NotPrescribed","supersetGroupId":null,"unilateral":false},
             {"planningSessionIndex":1,"slotId":"knee-dominant","sourceExerciseId":10,"exerciseId":10,"warmupSets":0,"workingSets":2,"minReps":8,"maxReps":8,"targetRir":2,"restSeconds":150,"loadKg":null,"loadStatus":"NotPrescribed","supersetGroupId":null,"unilateral":false}]
            """;
        var timing = """{"preparation":60,"setup":90,"warmup":0,"work":0,"rest":0,"transition":0,"cooldown":0,"uncertainty":0,"mandatoryCardio":0,"optionalWalking":0}""";
        var prescription = $$"""{"slots":{{slots}},"timing":{{timing}}}""";
        await using var admin = await Open(setup);
        await NonQuery(admin, $"""
            INSERT INTO {Edits} (user_id,workout_day_id,plan_id,source_id,revision_id,adjustment_id,occurrence_version,
                schema_version,kind,status,baseline_fingerprint,proposal_fingerprint,before_prescription,after_prescription,
                created_at_utc,undone_at_utc)
            VALUES ($1,$2,$3,$3,$3,$4,1,1,'Shorter',$5,$6,repeat('b',64),$7::jsonb,$7::jsonb,now(),
                CASE WHEN $5='Undone' THEN now() END)
            ON CONFLICT (user_id,workout_day_id) DO UPDATE SET status=excluded.status,
                baseline_fingerprint=excluded.baseline_fingerprint,undone_at_utc=excluded.undone_at_utc
            """, a, da, pa, adjustment, status, baselineFingerprint, prescription);
    }

    private async Task<OccurrencePrescriptionReadResponse> Read(Guid owner, OccurrencePrescriptionReadRequest request)
    {
        await using var context = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(runtime).Options);
        return await new PreviewOccurrencePrescriptionUseCase(new OccurrencePrescriptionReader(context))
            .ExecuteAsync(owner, request);
    }

    // Row counts, newest timestamps and content hashes of every table either tenant can reach through the plan.
    private async Task<string> Fingerprint()
    {
        await using var admin = await Open(setup);
        var parts = new List<string>();
        foreach (var table in new[]
                 {
                     Edits, "app.workout_plans", "app.workout_days", "app.workout_day_exercises", "app.workout_plan_snapshots",
                     "app.workout_plan_occurrence_overrides", "app.workout_session_logs", "app.workout_account_planning_states",
                     "app.user_profiles", "app.daily_readiness_logs"
                 })
            parts.Add(table + "=" + await Scalar(admin,
                $"SELECT count(*)::text || ':' || coalesce(md5(string_agg(t::text, ',' ORDER BY t::text)), '') FROM {table} t WHERE t.user_id IN ($1,$2)", a, b));
        return string.Join('|', parts);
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

    private static async Task<int> NonQuery(NpgsqlConnection c, string sql, params object[] values)
    {
        await using var cmd = Command(c, sql, values);
        return await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<object?> Scalar(NpgsqlConnection c, string sql, params object[] values)
    {
        await using var cmd = Command(c, sql, values);
        return await cmd.ExecuteScalarAsync();
    }
}
