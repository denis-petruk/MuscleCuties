-- 014: record the trusted target next to the caller on maintenance audit rows.
--
-- 013 stored context.InvokedFunctionArn in requested_by. That value names the function that
-- ran, not who asked it to, so a row could not distinguish a release run from any other
-- caller. requested_by now carries the caller context supplied with the invocation (GitHub
-- repository, workflow, job, run id and actor), and the function ARN gets its own column.
--
-- The caller context is an untrusted claim: it is only as good as the principal allowed to
-- invoke the function. The authoritative caller identity is CloudTrail's Lambda data event,
-- which should be enabled wherever audit attribution is required.

ALTER TABLE ops.maintenance_runs
    ADD COLUMN IF NOT EXISTS target_function_arn text;

COMMENT ON COLUMN ops.maintenance_runs.requested_by IS
    'Caller context supplied with the invocation (sanitized, untrusted); the function ARN is in target_function_arn.';

COMMENT ON COLUMN ops.maintenance_runs.target_function_arn IS
    'Trusted target recorded from the Lambda context; not the caller.';
