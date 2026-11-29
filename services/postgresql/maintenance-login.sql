-- Dedicated login for the in-VPC database maintenance function.
--
-- The API keeps its own login, which is a member of musclecuties_app and owns nothing. This
-- login is a member of musclecuties_migrator and is the only credential allowed to apply
-- migrations, so a leaked API credential cannot change the schema and a leaked maintenance
-- credential cannot read tenant data through the application's grants.
--
-- The password is never committed. Supply it as a psql variable:
--
--   ADMIN_URL='postgresql://...'
--   read -rs MAINTENANCE_PASSWORD
--   psql "$ADMIN_URL" -v maintenance_password="$MAINTENANCE_PASSWORD" \
--        -f services/postgresql/maintenance-login.sql
--
-- Then store the matching connection string as ConnectionStrings__PostgreSql in the secret
-- named by maintenance.yaml (musclecuties/staging/db-maintenance), not in the API's secret.
-- Run services/postgresql/roles-and-grants.sql first so the group role exists.

\set ON_ERROR_STOP on
\set ECHO none

\if :{?maintenance_password}
\else
\echo 'maintenance_password is required: psql ... -v maintenance_password=... -f services/postgresql/maintenance-login.sql'
\quit 3
\endif

SELECT format(
    'CREATE ROLE musclecuties_maintenance_login LOGIN PASSWORD %L '
    'NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS',
    :'maintenance_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'musclecuties_maintenance_login')
\gexec

ALTER ROLE musclecuties_maintenance_login PASSWORD :'maintenance_password';
GRANT musclecuties_migrator TO musclecuties_maintenance_login;

-- Show the current split. Only the maintenance login may inherit musclecuties_migrator;
-- an API login appearing here is a shared credential and must be revoked.
SELECT member_role.rolname AS login_role, granted_role.rolname AS inherits
FROM pg_auth_members AS membership
JOIN pg_roles AS member_role ON member_role.oid = membership.member
JOIN pg_roles AS granted_role ON granted_role.oid = membership.roleid
WHERE granted_role.rolname IN ('musclecuties_migrator', 'musclecuties_app')
ORDER BY 1, 2;
