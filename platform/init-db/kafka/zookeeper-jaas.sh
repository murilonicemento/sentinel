#!/usr/bin/env bash
# SASL (DIGEST-MD5) between ZooKeeper and its clients (docs/adr/ADR-0021-kafka-authentication-and-acls.md).
#
#   zookeeper-jaas.sh server <command...>   in the zookeeper container: accepts the user kafka
#   zookeeper-jaas.sh client <command...>   in the broker and kafka-security-init: logs in as kafka
#
# The JAAS file needs the secret in clear text, so it is written here, at start, from ZK_KAFKA_PASSWORD (platform/.env),
# into a private temporary directory of the container (mode 600), never into the repository or a volume. The variable
# is then removed from the environment, the file is added to KAFKA_OPTS (read by every Confluent launcher and kafka-*
# tool) and the command replaces this script. ZooKeeper refuses any session that has not authenticated
# (zookeeper.enforce.auth.enabled, set in compose), so the SCRAM credentials and ACLs it holds cannot be read or changed
# by another container of the network.
set -euo pipefail

role="${1:-}"
shift || true
if [[ "$role" != server && "$role" != client ]] || [[ $# -eq 0 ]]; then
  echo "usage: zookeeper-jaas.sh server|client <command...>" >&2
  exit 2
fi

secret="${ZK_KAFKA_PASSWORD:-}"
if [[ -z "$secret" ]]; then
  echo "zookeeper-jaas: ZK_KAFKA_PASSWORD is not set." >&2
  exit 1
fi
# JAAS has no escaping that every reader agrees on: quotes and backslashes are refused instead of being written wrong.
if [[ "$secret" == *'"'* || "$secret" == *'\'* ]]; then
  echo "zookeeper-jaas: ZK_KAFKA_PASSWORD may not contain quotes or backslashes." >&2
  exit 1
fi

previous_umask="$(umask)"
umask 077
dir="$(mktemp -d)"
file="$dir/zookeeper-jaas.conf"
module="org.apache.zookeeper.server.auth.DigestLoginModule required"
if [[ "$role" == server ]]; then
  # user_<name>="<secret>" declares the one user ZooKeeper accepts.
  printf 'Server {\n  %s\n  user_kafka="%s";\n};\n' "$module" "$secret" >"$file"
else
  printf 'Client {\n  %s\n  username="kafka"\n  %s="%s";\n};\n' "$module" password "$secret" >"$file"
fi
unset ZK_KAFKA_PASSWORD secret
umask "$previous_umask"

export KAFKA_OPTS="${KAFKA_OPTS:+$KAFKA_OPTS }-Djava.security.auth.login.config=$file"
exec "$@"
