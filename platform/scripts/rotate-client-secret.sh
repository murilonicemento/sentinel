#!/usr/bin/env bash
# Rotates the Keycloak client secret of one service in the compose stack (docs/operations/secret-rotation.md).
#
#   platform/scripts/rotate-client-secret.sh <client-id>
#
# 1. generates a new secret;
# 2. sets it on the client in the running Keycloak (admin REST API);
# 3. checks that the new secret gets a token and the old one no longer does;
# 4. writes it to platform/.env (<CLIENT>_CLIENT_SECRET);
# 5. recreates the service that uses it, so it reads the new value.
#
# The keycloak service has no volume: recreating it imports the realm again with the secrets of platform/.env, so
# step 4 is what keeps the new secret. No secret is printed. Stops at the first failure; before step 4, .env is
# untouched, and between steps 2 and 5 the service keeps its cached token until it expires, then fails to renew it.
set -euo pipefail

client="${1:?usage: rotate-client-secret.sh <client-id>  (e.g. channels, risk-evaluation)}"
platform_dir="$(cd "$(dirname "$0")/.." && pwd)"
env_file="$platform_dir/.env"
variable="$(echo "$client" | tr 'a-z-' 'A-Z_')_CLIENT_SECRET"

[[ -f "$env_file" ]] || { echo "platform/.env not found" >&2; exit 1; }
grep -q "^${variable}=" "$env_file" || { echo "$variable is not in platform/.env" >&2; exit 1; }

env_value() { grep "^$1=" "$env_file" | tail -1 | cut -d= -f2-; }
keycloak="http://localhost:$(env_value KEYCLOAK_PORT || true)"
[[ "$keycloak" == "http://localhost:" ]] && keycloak="http://localhost:8081"
old_secret="$(env_value "$variable")"

json() { python3 -c "import sys, json; print(json.load(sys.stdin)$1)"; }
token_status() {
  curl -s -o /dev/null -w '%{http_code}' --data-urlencode grant_type=client_credentials \
    --data-urlencode "client_id=$client" --data-urlencode "client_secret=$1" \
    "$keycloak/realms/sentinel/protocol/openid-connect/token"
}

admin_token="$(curl -sf --data-urlencode grant_type=password --data-urlencode client_id=admin-cli \
  --data-urlencode "username=$(env_value KEYCLOAK_ADMIN_USERNAME)" \
  --data-urlencode "password=$(env_value KEYCLOAK_ADMIN_PASSWORD)" \
  "$keycloak/realms/master/protocol/openid-connect/token" | json '["access_token"]')" ||
  { echo "Keycloak admin login failed at $keycloak" >&2; exit 1; }
client_uuid="$(curl -sf -H "Authorization: Bearer $admin_token" \
  "$keycloak/admin/realms/sentinel/clients?clientId=$client" | json '[0]["id"]')" ||
  { echo "client $client not found in realm sentinel" >&2; exit 1; }

new_secret="$(openssl rand -base64 48 | tr -d '/+=\n')"
curl -sf -X PUT -H "Authorization: Bearer $admin_token" -H 'Content-Type: application/json' \
  -d "{\"secret\":\"$new_secret\"}" "$keycloak/admin/realms/sentinel/clients/$client_uuid" ||
  { echo "could not set the new secret on $client" >&2; exit 1; }

[[ "$(token_status "$new_secret")" == 200 ]] || { echo "the new secret does not get a token" >&2; exit 1; }
[[ "$(token_status "$old_secret")" != 200 ]] || { echo "the old secret still gets a token" >&2; exit 1; }
echo "Keycloak: $client now accepts only the new secret."

python3 - "$env_file" "$variable" "$new_secret" <<'EOF'
import re, sys
path, variable, secret = sys.argv[1:]
with open(path) as f:
    text = f.read()
text, count = re.subn(rf"(?m)^{re.escape(variable)}=.*$", lambda _: f"{variable}={secret}", text)
if count != 1:
    sys.exit(f"{variable} appears {count} times in platform/.env")
with open(path, "w") as f:
    f.write(text)
EOF
echo "platform/.env: $variable updated."

# The compose service has the client's name; keycloak itself is recreated with the same .env on its next start.
# COMPOSE_FILE, when set, picks the compose files (for example a local override with memory limits).
compose=(docker compose --project-directory "$platform_dir")
[[ -n "${COMPOSE_FILE:-}" ]] || compose+=(-f "$platform_dir/docker-compose.yml")
"${compose[@]}" up -d --no-deps --force-recreate "$client"
echo "Service $client recreated with the new secret."
