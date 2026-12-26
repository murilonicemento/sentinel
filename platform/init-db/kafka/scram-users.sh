#!/usr/bin/env bash
# SASL/SCRAM-SHA-512 users of the Kafka broker, one per service (docs/operations/secret-rotation.md).
#
# Runs in the kafka-security-init container before the broker starts: the broker's own user (admin) must exist for
# inter-broker authentication, and the credentials live in ZooKeeper, which this container enters as its user kafka
# (zookeeper-jaas.sh, started first by compose). Every run writes every user again, so a run with a new
# KAFKA_<SERVICE>_PASSWORD rotates that user's password; the broker reads the change from ZooKeeper without a restart. kafka-configs takes the password as an argument (its config-file option rewrites the SCRAM mechanism name),
# so it is visible in this short-lived container's process list, as the environment already is; kafka-configs' own
# output is never printed, because its errors repeat the value.
set -euo pipefail

zookeeper="zookeeper:2181"

attempt=0
until kafka-configs --zookeeper "$zookeeper" --describe --entity-type users >/dev/null 2>&1; do
  attempt=$((attempt + 1))
  [ "$attempt" -lt 30 ] || { echo "kafka-security-init: ZooKeeper did not answer" >&2; exit 1; }
  sleep 2
done

set_user() {
  local user="$1" variable="$2"
  local secret="${!variable:-}"
  if [[ -z "$secret" ]]; then
    echo "kafka-security-init: $variable is not set; user $user was not created." >&2
    exit 1
  fi
  # The SCRAM-SHA-512 entry of kafka-configs: iteration count and the user's password.
  if ! kafka-configs --zookeeper "$zookeeper" --alter --entity-type users --entity-name "$user" \
    --add-config "SCRAM-SHA-512=[iterations=8192,$(printf '%s=%s' password "$secret")]" >/dev/null 2>&1; then
    echo "kafka-security-init: could not set user $user (output hidden: it repeats the password)." >&2
    exit 1
  fi
  echo "kafka-security-init: user $user set."
}

set_user admin KAFKA_ADMIN_PASSWORD
set_user ingestion KAFKA_INGESTION_PASSWORD
set_user risk-catalog KAFKA_RISK_CATALOG_PASSWORD
set_user geospatial KAFKA_GEOSPATIAL_PASSWORD
set_user risk-evaluation KAFKA_RISK_EVALUATION_PASSWORD
set_user alert-orchestrator KAFKA_ALERT_ORCHESTRATOR_PASSWORD
set_user channels KAFKA_CHANNELS_PASSWORD
set_user reporting KAFKA_REPORTING_PASSWORD
set_user tenants-billing KAFKA_TENANTS_BILLING_PASSWORD
set_user audit-compliance KAFKA_AUDIT_COMPLIANCE_PASSWORD
set_user dead-letter-replay KAFKA_DEAD_LETTER_REPLAY_PASSWORD

exec /bin/bash "$(dirname "$0")/acls.sh"
