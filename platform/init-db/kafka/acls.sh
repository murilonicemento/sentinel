#!/usr/bin/env bash
# ACLs of the Kafka broker, written to ZooKeeper by the kafka-security-init container before the broker starts, after
# scram-users.sh. They must exist before any client connects: an idempotent producer that asks for its producer id while
# the broker has no ACL for it gets CLUSTER_AUTHORIZATION_FAILED, which librdkafka treats as fatal, and stays unusable
# until the process restarts. Every command is idempotent.
#
# Each service is a SASL/SCRAM user (scram-users.sh) and may only read the topics it consumes, with its own consumer
# groups, and write the topics it produces (.claude/rules/backward-compatibility.md, "Events and Messages"). The broker
# denies everything else (allow.everyone.if.no.acl.found=false). When a service starts reading or writing a topic, or
# uses a new consumer group, add the ACL here. The topics themselves are created by topics.sh.
set -euo pipefail

acl() {
  kafka-acls --authorizer-properties zookeeper.connect=zookeeper:2182 zookeeper.set.acl=true --add "$@" >/dev/null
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

echo "kafka-security-init: ACLs set."

# Every Kafka znode readable and writable only by the ZooKeeper user kafka (zookeeper-jaas.sh). New znodes are created
# that way already (kafka-configs and the broker log in with SASL, kafka-acls above has zookeeper.set.acl). A ZooKeeper
# that a broker used before this change (its container recreated with the same data) still has open znodes, so those
# are closed here; the migration changes nothing on a second run. It runs only when a broker has registered the cluster
# (/cluster/id): on an empty ZooKeeper it would create /feature without data, and the broker fails at startup reading it.
if zookeeper-shell zookeeper:2182 stat /cluster/id >/dev/null 2>&1; then
  zookeeper-security-migration --zookeeper.acl=secure --zookeeper.connect=zookeeper:2182 >/dev/null
  echo "kafka-security-init: existing ZooKeeper znodes restricted to the kafka user."
fi
