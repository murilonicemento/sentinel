#!/usr/bin/env bash
# Topics of the Kafka broker. Runs in the kafka-init container on every start of the stack (the broker has no volume,
# so topics are created again each time); every command is idempotent. The users and ACLs are written to ZooKeeper
# before the broker starts (scram-users.sh, acls.sh).
set -euo pipefail

bootstrap="kafka:9092"

umask 077
admin_config="$(mktemp)"
trap 'rm -f "$admin_config"' EXIT
{
  # TLS with the local CA of kafka-certs-init (volume kafka-ca), checking the broker's host name.
  echo "security.protocol=SASL_SSL"
  echo "ssl.truststore.type=PEM"
  echo "ssl.truststore.location=/ca/ca.crt"
  echo "ssl.endpoint.identification.algorithm=https"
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
  risk-catalog-published disaster-event-detected climatic-event-detected geospatial-dead-letter \
  risk-updated alert-orchestrator-events alert-commands tenants-billing-events \
  tenant-usage-events tenant-usage-events-dlq tenant-usage-events-replay \
  audit-events audit-events-replay audit-events-dlq \
  alert-orchestrator-dead-letter risk-evaluation-dead-letter \
  notification-events notification-events-dlq channels-dead-letter \
  reporting-events reporting-events-dead-letter reporting-events-replay; do
  kafka-topics --bootstrap-server "$bootstrap" --command-config "$admin_config" --create --if-not-exists \
    --topic "$topic" --partitions 1 --replication-factor 1 >/dev/null
done

echo "Tópicos:"
kafka-topics --bootstrap-server "$bootstrap" --command-config "$admin_config" --list
echo "kafka-init: topics and ACLs ready."
