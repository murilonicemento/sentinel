#!/usr/bin/env bash
# Topics and ACLs of the Kafka broker. Runs in the kafka-init container on every start of the stack (the broker has no
# volume, so topics and ACLs are created again each time); every command is idempotent.
#
# Each service is a SASL/SCRAM user (scram-users.sh) and may only read the topics it consumes, with its own consumer
# groups, and write the topics it produces (.claude/rules/backward-compatibility.md, "Events and Messages"). The broker
# denies everything else (allow.everyone.if.no.acl.found=false). When a service starts reading or writing a topic, add
# the ACL here.
set -euo pipefail

bootstrap="kafka:9092"

umask 077
admin_config="$(mktemp)"
trap 'rm -f "$admin_config"' EXIT
{
  echo "security.protocol=SASL_PLAINTEXT"
  echo "sasl.mechanism=SCRAM-SHA-512"
  printf 'sasl.jaas.config=org.apache.kafka.common.security.scram.ScramLoginModule required username="admin" %s="%s";\n' \
    password "${KAFKA_ADMIN_PASSWORD:?KAFKA_ADMIN_PASSWORD is not set}"
} >"$admin_config"

echo "Esperando o Kafka..."
attempt=0
until kafka-topics --bootstrap-server "$bootstrap" --command-config "$admin_config" --list >/dev/null 2>&1; do
  attempt=$((attempt + 1))
  [ "$attempt" -lt 60 ] || { echo "kafka-init: Kafka did not answer" >&2; exit 1; }
  sleep 2
done

echo "Criando tópicos..."
for topic in \
  risk-catalog-published disaster-event-detected climatic-event-detected risk-evaluated geospatial-dead-letter \
  risk-updated alert-orchestrator-events alert-commands tenants-billing-events \
  tenant-usage-events tenant-usage-events-dlq tenant-usage-events-replay \
  audit-events audit-events-replay audit-events-dlq \
  alert-orchestrator-dead-letter risk-evaluation-dead-letter \
  notification-events notification-events-dlq channels-dead-letter \
  reporting-events reporting-events-dead-letter reporting-events-replay; do
  kafka-topics --bootstrap-server "$bootstrap" --command-config "$admin_config" --create --if-not-exists \
    --topic "$topic" --partitions 1 --replication-factor 1 >/dev/null
done

acl() {
  kafka-acls --bootstrap-server "$bootstrap" --command-config "$admin_config" --add "$@" >/dev/null
}

# One kafka-acls call per user and operation (each call starts a JVM).
# read <user> <topics...> [-- <consumer groups...>]: consume the topics with the groups.
read_acl() {
  local user="$1" resources=() kind=--topic
  shift
  for name in "$@"; do
    if [[ "$name" == "--" ]]; then kind=--group; continue; fi
    resources+=("$kind" "$name")
  done
  acl --allow-principal "User:$user" --operation Read --operation Describe "${resources[@]}"
}

# write <user> <topics...>: publish to the topics.
write_acl() {
  local user="$1" resources=()
  shift
  for name in "$@"; do resources+=(--topic "$name"); done
  acl --allow-principal "User:$user" --operation Write --operation Describe "${resources[@]}"
}

echo "Criando ACLs..."
write_acl ingestion disaster-event-detected climatic-event-detected tenant-usage-events audit-events

write_acl risk-catalog risk-catalog-published audit-events

read_acl geospatial disaster-event-detected climatic-event-detected -- geospatial-service-consumer
write_acl geospatial geospatial-dead-letter

read_acl risk-evaluation disaster-event-detected climatic-event-detected risk-catalog-published -- risk-evaluation-group
write_acl risk-evaluation risk-updated risk-evaluation-dead-letter audit-events

read_acl alert-orchestrator risk-updated -- alert-orchestrator-group
write_acl alert-orchestrator alert-orchestrator-events alert-commands reporting-events tenant-usage-events \
  audit-events alert-orchestrator-dead-letter

read_acl channels alert-commands notification-events -- channels-service-group
write_acl channels notification-events notification-events-dlq channels-dead-letter tenant-usage-events \
  reporting-events audit-events

read_acl reporting reporting-events reporting-events-replay reporting-events-dead-letter \
  -- reporting-service-group reporting-service-dlq-group
write_acl reporting reporting-events-dead-letter reporting-events-replay tenant-usage-events audit-events

read_acl tenants-billing tenant-usage-events tenant-usage-events-replay tenant-usage-events-dlq \
  -- tenants-billing-consumer-group tenants-billing-dlq-group
write_acl tenants-billing tenants-billing-events audit-events tenant-usage-events tenant-usage-events-dlq \
  tenant-usage-events-replay

read_acl audit-compliance audit-events audit-events-replay -- audit-compliance-group
write_acl audit-compliance audit-events-dlq tenant-usage-events

# tools/src/Sentinel.DeadLetterReplay (docs/operations/dead-letter-replay.md): reads the dead letters it replays and
# writes their original topics; it assigns partitions under a random group name and commits nothing.
read_acl dead-letter-replay geospatial-dead-letter risk-evaluation-dead-letter alert-orchestrator-dead-letter \
  channels-dead-letter audit-events-dlq
write_acl dead-letter-replay disaster-event-detected climatic-event-detected risk-catalog-published risk-updated \
  alert-commands notification-events audit-events audit-events-replay
acl --allow-principal "User:dead-letter-replay" --operation Read --operation Describe \
  --group sentinel-dead-letter-replay- --resource-pattern-type prefixed

echo "Tópicos:"
kafka-topics --bootstrap-server "$bootstrap" --command-config "$admin_config" --list
echo "kafka-init: topics and ACLs ready."
