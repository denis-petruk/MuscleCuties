using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MuscleCuties.Infrastructure.PostgreSql.Configurations.App;

/// <summary>Maps idempotent rolling-plan commands with uniqueness per account and idempotency key.</summary>
public sealed class WorkoutPlanResolveCommandConfiguration : IEntityTypeConfiguration<WorkoutPlanResolveCommandRecord>
{
    public void Configure(EntityTypeBuilder<WorkoutPlanResolveCommandRecord> builder)
    {
        AppModelConfiguration.ConfigureTenant(builder, "workout_plan_resolve_commands");
        builder.Property(row => row.IdempotencyKey).HasMaxLength(128).IsRequired();
        builder.Property(row => row.RequestHash).HasMaxLength(64).IsRequired();
        builder.Property(row => row.ResponseJson).HasColumnType("jsonb");
        builder.HasIndex(row => new { row.UserId, row.IdempotencyKey }).IsUnique()
            .HasDatabaseName("uq_workout_plan_resolve_commands_owner_key");
        builder.HasIndex(row => new { row.UserId, row.CreatedAtUtc })
            .HasDatabaseName("ix_workout_plan_resolve_commands_owner_created");
    }
}

/// <summary>Maps append-only rolling snapshots and their latest-read index.</summary>
public sealed class WorkoutPlanSnapshotConfiguration : IEntityTypeConfiguration<WorkoutPlanSnapshotRecord>
{
    public void Configure(EntityTypeBuilder<WorkoutPlanSnapshotRecord> builder)
    {
        AppModelConfiguration.ConfigureTenant(builder, "workout_plan_snapshots");
        builder.Property(row => row.Fingerprint).HasMaxLength(64).IsRequired();
        builder.Property(row => row.DecisionJson).HasColumnType("jsonb");
        builder.HasIndex(row => new { row.UserId, row.PlanId, row.CreatedAtUtc })
            .IsDescending(false, false, true).HasDatabaseName("ix_workout_plan_snapshots_owner_plan_created");
        builder.HasIndex(row => new { row.UserId, row.Fingerprint })
            .HasDatabaseName("ix_workout_plan_snapshots_owner_fingerprint");
    }
}

/// <summary>Maps one-off move, rest and undo overrides separate from recurring preferences.</summary>
public sealed class WorkoutPlanOccurrenceOverrideConfiguration : IEntityTypeConfiguration<WorkoutPlanOccurrenceOverrideRecord>
{
    public void Configure(EntityTypeBuilder<WorkoutPlanOccurrenceOverrideRecord> builder)
    {
        AppModelConfiguration.ConfigureTenant(builder, "workout_plan_occurrence_overrides");
        builder.Property(row => row.Kind).HasMaxLength(32).IsRequired();
        builder.HasIndex(row => new { row.UserId, row.OccurrenceId, row.CreatedAtUtc })
            .IsDescending(false, false, true).HasDatabaseName("ix_workout_plan_occurrence_overrides_owner_occurrence_created");
        builder.HasIndex(row => new { row.UserId, row.AdjustmentId })
            .HasDatabaseName("ix_workout_plan_occurrence_overrides_owner_adjustment");
        builder.ToTable("workout_plan_occurrence_overrides", "app", table =>
            table.HasCheckConstraint("ck_workout_plan_occurrence_overrides_kind",
                "kind IN ('OneOffMove', 'ExplicitRest', 'Undo')"));
    }
}


/// <summary>Maps one bounded, versioned edit per persisted occurrence. Parent FKs independently enforce ownership.</summary>
public sealed class OccurrencePrescriptionAdjustmentConfiguration : IEntityTypeConfiguration<OccurrencePrescriptionAdjustmentRecord>
{
    public void Configure(EntityTypeBuilder<OccurrencePrescriptionAdjustmentRecord> builder)
    {
        const string tableName = "workout_occurrence_prescription_adjustments";
        AppModelConfiguration.ConfigureGlobal(builder, tableName);
        builder.HasKey(x => new { x.UserId, x.WorkoutDayId }).HasName("pk_occurrence_adjustment");
        builder.HasIndex(x => new { x.UserId, x.AdjustmentId }).IsUnique().HasDatabaseName("uq_occurrence_adjustment_owner_id");
        builder.HasIndex(x => new { x.UserId, x.PlanId }).HasDatabaseName("ix_occurrence_adjustment_owner_plan");
        builder.HasOne<WorkoutDayRecord>().WithMany().HasForeignKey(x => new { x.UserId, x.WorkoutDayId })
            .HasPrincipalKey(x => new { x.UserId, x.Id }).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_occurrence_adjustment_owner_day");
        builder.HasOne<WorkoutPlanRecord>().WithMany().HasForeignKey(x => new { x.UserId, x.PlanId })
            .HasPrincipalKey(x => new { x.UserId, x.Id }).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_occurrence_adjustment_owner_plan");
        builder.Property(x => x.OccurrenceVersion).IsConcurrencyToken();
        builder.Property(x => x.Kind).HasMaxLength(32);
        builder.Property(x => x.Status).HasMaxLength(12);
        builder.Property(x => x.BaselineFingerprint).HasMaxLength(64);
        builder.Property(x => x.ProposalFingerprint).HasMaxLength(64);
        builder.Property(x => x.BeforePrescription).HasColumnName("before_prescription").HasColumnType("jsonb")
            .HasConversion(value => value.Encode(), json => OccurrencePrescriptionV1.Decode(json));
        builder.Property(x => x.AfterPrescription).HasColumnName("after_prescription").HasColumnType("jsonb")
            .HasConversion(value => value.Encode(), json => OccurrencePrescriptionV1.Decode(json));
        builder.ToTable(tableName, "app", t =>
        {
            t.HasCheckConstraint("ck_occurrence_adjustment_kind",
                "kind IN ('Shorter','EasierVariation','SafeSwap')");
            t.HasCheckConstraint("ck_occurrence_adjustment_status",
                "(status = 'Active' AND undone_at_utc IS NULL) OR (status = 'Undone' AND undone_at_utc >= created_at_utc AND undone_at_utc IS NOT NULL)");
            t.HasCheckConstraint("ck_occurrence_adjustment_version",
                "schema_version = 1 AND occurrence_version > 0");
            t.HasCheckConstraint("ck_occurrence_adjustment_fingerprints",
                "baseline_fingerprint ~ '^[0-9a-fA-F]{64}$' AND proposal_fingerprint ~ '^[0-9a-fA-F]{64}$'");
            t.HasCheckConstraint("ck_occurrence_adjustment_lineage",
                "revision_id <> '00000000-0000-0000-0000-000000000000' AND adjustment_id <> '00000000-0000-0000-0000-000000000000' AND source_id <> '00000000-0000-0000-0000-000000000000'");
            t.HasCheckConstraint("ck_occurrence_adjustment_before",
                "jsonb_typeof(before_prescription) = 'object' AND before_prescription ?& ARRAY['slots','timing'] AND jsonb_typeof(before_prescription->'timing') = 'object' AND CASE WHEN jsonb_typeof(before_prescription->'slots') = 'array' THEN jsonb_array_length(before_prescription->'slots') BETWEEN 1 AND 128 ELSE false END AND octet_length(before_prescription::text) <= 262144");
            t.HasCheckConstraint("ck_occurrence_adjustment_after",
                "jsonb_typeof(after_prescription) = 'object' AND after_prescription ?& ARRAY['slots','timing'] AND jsonb_typeof(after_prescription->'timing') = 'object' AND CASE WHEN jsonb_typeof(after_prescription->'slots') = 'array' THEN jsonb_array_length(after_prescription->'slots') BETWEEN 1 AND 128 ELSE false END AND octet_length(after_prescription::text) <= 262144");
        });
    }
}
