#!/usr/bin/env bash
# One login role per service, with access only to its own database (docs/operations/secret-rotation.md).
#
# Runs once, after 2-schema.sql, when the postgres-data volume is created. For an existing volume, run it by hand:
#   docker exec postgres bash /docker-entrypoint-initdb.d/4-service-roles.sh
# It is idempotent: a role that already exists keeps its password (rotate it with ALTER ROLE), and the grants are
# applied again. The schema scripts run as POSTGRES_USER, which owns the tables; the services only read and write
# rows (migrations are never applied at startup).
set -euo pipefail

admin="${POSTGRES_USER:?POSTGRES_USER is not set}"

grant_service_role() {
  local database="$1" role="$2" variable="$3"
  local password="${!variable:-}"
  if [[ -z "$password" ]]; then
    echo "4-service-roles: $variable is not set; role $role was not created." >&2
    exit 1
  fi

  psql -v ON_ERROR_STOP=1 -q --username "$admin" --dbname postgres \
    --set=role="$role" --set=password="$password" --set=database="$database" <<'SQL'
SELECT format('CREATE ROLE %I LOGIN PASSWORD %L', :'role', :'password')
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'role') \gexec
SELECT format('REVOKE ALL ON DATABASE %I FROM PUBLIC', :'database') \gexec
SELECT format('GRANT CONNECT, TEMPORARY ON DATABASE %I TO %I', :'database', :'role') \gexec
SQL

  psql -v ON_ERROR_STOP=1 -q --username "$admin" --dbname "$database" \
    --set=role="$role" --set=admin="$admin" <<'SQL'
SELECT format('GRANT USAGE ON SCHEMA public TO %I', :'role') \gexec
SELECT format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO %I', :'role') \gexec
SELECT format('GRANT USAGE, SELECT, UPDATE ON ALL SEQUENCES IN SCHEMA public TO %I', :'role') \gexec
SELECT format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO %I', :'role') \gexec
-- Tables a later schema change creates as the admin get the same grants.
SELECT format('ALTER DEFAULT PRIVILEGES FOR ROLE %I IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO %I',
              :'admin', :'role') \gexec
SELECT format('ALTER DEFAULT PRIVILEGES FOR ROLE %I IN SCHEMA public GRANT USAGE, SELECT, UPDATE ON SEQUENCES TO %I',
              :'admin', :'role') \gexec
SQL
  echo "4-service-roles: $role can use the $database database."
}

grant_service_role ingestion ingestion_app INGESTION_WRITE_DB_PASSWORD
grant_service_role risk_catalog risk_catalog_app RISK_CATALOG_DB_PASSWORD
grant_service_role alert_orchestrator alert_orchestrator_app ALERT_ORCHESTRATOR_DB_PASSWORD
grant_service_role channels channels_app CHANNELS_DB_PASSWORD
grant_service_role tenants_billing tenants_billing_app TENANTS_BILLING_DB_PASSWORD
grant_service_role reporting reporting_app REPORTING_DB_PASSWORD
