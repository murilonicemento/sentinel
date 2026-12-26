#!/bin/sh
# Starts Redis with one ACL user per service (docs/operations/secret-rotation.md, "Redis").
#
# Each service may only touch its own key prefixes (.claude/rules/backward-compatibility.md, "Redis 7") and runs no
# dangerous command (FLUSHALL, KEYS, CONFIG, DEBUG, MONITOR, ACL...); INFO stays allowed because StackExchange.Redis reads
# the server version from it. SCAN and RANDOMKEY are denied too: Redis does not filter them by the key patterns, so they
# would list the other services' key names (with tenant and event ids); the caches invalidate by generation instead. The default user, with REDIS_PASSWORD, is for operators only. The ACL file is written
# from the environment on every start, outside the data volume, and never printed.
set -eu

acl_file=/tmp/sentinel-users.acl
umask 077

# The client library subscribes to this channel to learn of primary changes.
common='resetchannels &__Booksleeve_MasterChanged +@all -@dangerous +info -scan -randomkey'

user() {
  name="$1"
  variable="$2"
  shift 2
  eval "secret=\${$variable:-}"
  if [ -z "$secret" ]; then
    echo "redis: $variable is not set; user $name was not created." >&2
    exit 1
  fi
  patterns=""
  for pattern in "$@"; do patterns="$patterns ~$pattern"; done
  printf 'user %s on resetpass >%s resetkeys%s %s\n' "$name" "$secret" "$patterns" "$common" >>"$acl_file"
}

: >"$acl_file"
eval "admin_secret=\${REDIS_PASSWORD:-}"
[ -n "$admin_secret" ] || { echo "redis: REDIS_PASSWORD is not set." >&2; exit 1; }
printf 'user default on resetpass >%s ~* &* +@all\n' "$admin_secret" >>"$acl_file"

user ingestion REDIS_INGESTION_PASSWORD 'ing:*'
user risk-catalog REDIS_RISK_CATALOG_PASSWORD 'risk-catalog:*'
user risk-evaluation REDIS_RISK_EVALUATION_PASSWORD 'risk:score:*' 'risk-evaluation:*'
user alert-orchestrator REDIS_ALERT_ORCHESTRATOR_PASSWORD 'alert-orchestrator:*' 'alert_cooldown:*' 'idempotency:*'
user channels REDIS_CHANNELS_PASSWORD 'ChannelsService:*'
user reporting REDIS_REPORTING_PASSWORD 'reporting:*'

exec redis-server --aclfile "$acl_file"
