-- The dispatcher only visits owners that already have cleanup rows, so an upload intent the client abandoned —
-- the presigned PUT happened and the app never came back — was never expired and its private object was never
-- queued: the row stayed Pending and the object stayed in the bucket. Discovery now also returns owners with
-- stale intents, and the processor expires them under that owner's tenant context before claiming work.

DROP POLICY IF EXISTS upload_intent_cleanup_discovery ON app.photo_upload_intents;
CREATE POLICY upload_intent_cleanup_discovery ON app.photo_upload_intents
    FOR SELECT TO musclecuties_cleanup_discovery_owner USING (true);

-- Only the columns discovery needs, so the sweeping role can never read an object key, checksum or media type.
GRANT SELECT(user_id) ON TABLE app.photo_upload_intents TO musclecuties_cleanup_discovery_owner;
GRANT SELECT(state) ON TABLE app.photo_upload_intents TO musclecuties_cleanup_discovery_owner;
GRANT SELECT(expires_at_utc) ON TABLE app.photo_upload_intents TO musclecuties_cleanup_discovery_owner;

CREATE OR REPLACE FUNCTION app.discover_due_photo_cleanup_owners(p_now_utc timestamp with time zone, p_after_owner_id uuid, p_limit integer)
 RETURNS TABLE(owner_id uuid)
 LANGUAGE sql
 STABLE SECURITY DEFINER
 SET search_path TO 'pg_catalog', 'app', 'pg_temp'
AS $function$
    WITH due_owners AS (
        SELECT DISTINCT c.user_id
        FROM app.photo_object_cleanups AS c
        WHERE c.not_before_utc <= p_now_utc
          AND (c.state IN ('Pending', 'Retryable')
               OR (c.state = 'Leased' AND c.lease_expires_at_utc <= p_now_utc))
        UNION
        SELECT DISTINCT i.user_id
        FROM app.photo_upload_intents AS i
        WHERE i.state = 'Pending' AND i.expires_at_utc <= p_now_utc
    ),
    ordered AS (
        SELECT d.user_id, 0 AS segment
        FROM due_owners AS d
        WHERE p_after_owner_id IS NULL OR d.user_id > p_after_owner_id
        UNION ALL
        SELECT d.user_id, 1 AS segment
        FROM due_owners AS d
        WHERE p_after_owner_id IS NOT NULL AND d.user_id <= p_after_owner_id
    )
    SELECT o.user_id
    FROM ordered AS o
    ORDER BY o.segment, o.user_id
    LIMIT LEAST(GREATEST(COALESCE(p_limit, 0), 0), 100)
$function$;
