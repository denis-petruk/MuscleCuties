-- Repair only the three relations introduced by 021. Existing, unexpected grants or
-- policies are not ours to revoke. The runner commits this script and its receipt together.
SET LOCAL search_path TO pg_catalog;
SET LOCAL lock_timeout TO '10s';
LOCK TABLE ONLY app.workout_plan_occurrence_overrides, ONLY app.workout_plan_resolve_commands,
           ONLY app.workout_plan_snapshots IN ACCESS EXCLUSIVE MODE;

DO $repair$
DECLARE
    targets constant regclass[] := ARRAY['app.workout_plan_occurrence_overrides'::regclass,
        'app.workout_plan_resolve_commands'::regclass, 'app.workout_plan_snapshots'::regclass];
    app_group constant oid := 'musclecuties_app'::regrole;
    expected_owner constant oid := (SELECT relowner FROM pg_class
        WHERE oid = 'app.workout_occurrence_prescription_adjustments'::regclass);
    tenant_expression constant text :=
        $expr$(user_id = (NULLIF(current_setting('app.user_id'::text, true), ''::text))::uuid)$expr$;
    target regclass;
    relation_name name;
    tenant_key smallint;
    row_key smallint;
    parent_key smallint := (SELECT attnum FROM pg_attribute WHERE attrelid = 'app.users'::regclass
        AND attname = 'id' AND atttypid = 'uuid'::regtype AND attnotnull AND NOT attisdropped);
BEGIN
    -- Require the complete numbered 001-022 chain with recorded checksums. The baseline receipt is
    -- optional: model-first installs never record version 0, and the runner validates names and order.
    IF (SELECT count(*) FROM ops.schema_migrations WHERE version BETWEEN 1 AND 22
            AND checksum_sha256 ~ '^[0-9A-Fa-f]{64}$') <> 22 THEN
        RAISE EXCEPTION '023 requires the complete numbered 001-022 ledger';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE oid = app_group AND NOT (rolsuper OR rolbypassrls
            OR rolcreaterole OR rolcreatedb OR rolcanlogin OR rolreplication))
        OR EXISTS (SELECT 1 FROM pg_auth_members WHERE member = app_group)
        OR pg_has_role('musclecuties_auth', app_group, 'MEMBER') OR app_group = expected_owner THEN
        RAISE EXCEPTION '023 unexpected runtime role or membership';
    END IF;

    -- Check every locked relation before changing the first. Use catalog OIDs, not just names.
    FOREACH target IN ARRAY targets LOOP
        IF NOT EXISTS (SELECT 1 FROM pg_class WHERE oid = target AND relkind = 'r'
                AND relowner = expected_owner AND NOT relispartition AND relpersistence = 'p')
            OR EXISTS (SELECT 1 FROM pg_inherits WHERE inhrelid = target OR inhparent = target) THEN
            RAISE EXCEPTION '023 unexpected relation or owner: %', target;
        END IF;
        SELECT relname INTO STRICT relation_name FROM pg_class WHERE oid = target;
        SELECT attnum INTO tenant_key FROM pg_attribute WHERE attrelid = target AND attname = 'user_id'
            AND atttypid = 'uuid'::regtype AND attnotnull AND NOT attisdropped;
        SELECT attnum INTO row_key FROM pg_attribute WHERE attrelid = target AND attname = 'id'
            AND atttypid = 'uuid'::regtype AND attnotnull AND NOT attisdropped;
        IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conrelid = target AND contype = 'f'
                AND conname = 'FK_' || relation_name || '_users_user_id'
                AND convalidated AND conkey = ARRAY[tenant_key] AND confkey = ARRAY[parent_key]
                AND confrelid = 'app.users'::regclass AND confdeltype = 'c')
            OR NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conrelid = target AND contype = 'p'
                AND conname = 'PK_' || relation_name AND conkey = ARRAY[row_key])
            OR NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conrelid = target AND contype = 'u'
                AND conname = 'uq_' || relation_name || '_user_id_id' AND conkey = ARRAY[tenant_key, row_key]) THEN
            RAISE EXCEPTION '023 unexpected owner/row keys: %', target;
        END IF;
        IF EXISTS (SELECT 1 FROM pg_policy WHERE polrelid = target AND
                (polname <> 'tenant_isolation' OR NOT polpermissive OR polcmd <> '*'
                OR polroles <> ARRAY[0::oid] OR pg_get_expr(polqual, polrelid) IS DISTINCT FROM tenant_expression
                OR pg_get_expr(polwithcheck, polrelid) IS DISTINCT FROM tenant_expression)) THEN
            RAISE EXCEPTION '023 unexpected tenant policy: %', target;
        END IF;
        IF has_table_privilege('musclecuties_auth', target, 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER')
            OR EXISTS (SELECT 1 FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.oid = target AND a.grantee <> c.relowner AND
                    (a.grantee <> app_group OR a.grantor <> c.relowner OR a.is_grantable
                    OR a.privilege_type NOT IN ('SELECT', 'INSERT', 'DELETE')))
            OR EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = target AND attacl IS NOT NULL
                AND NOT attisdropped) THEN
            RAISE EXCEPTION '023 unexpected relation or column privileges: %', target;
        END IF;
    END LOOP;

    FOREACH target IN ARRAY targets LOOP
        EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY', target);
        EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY', target);
        IF NOT EXISTS (SELECT 1 FROM pg_policy WHERE polrelid = target AND polname = 'tenant_isolation') THEN
            EXECUTE format('CREATE POLICY tenant_isolation ON %s USING (%s) WITH CHECK (%s)',
                target, tenant_expression, tenant_expression);
        END IF;
        -- Append/read for rolling plans; delete strictly for tenant-scoped account erasure.
        EXECUTE format('GRANT SELECT, INSERT, DELETE ON TABLE %s TO musclecuties_app', target);
    END LOOP;
END
$repair$;
