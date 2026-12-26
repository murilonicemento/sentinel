#!/usr/bin/env bash
# Rotates the Keycloak client secret of one service in the compose stack, without a moment in which the service's
# secret is refused (docs/operations/secret-rotation.md).
#
#   platform/scripts/rotate-client-secret.sh <client-id> [--keep-old]
#
# 1. checks that the realm has the sentinel-service-secret-rotation client policy (platform/keycloak/realm-sentinel.json);
# 2. asks the running Keycloak (admin REST API) for a new secret: the policy keeps the previous one valid for 1 h, so
#    the service, still on the old secret, keeps renewing its token;
# 3. writes the new secret to platform/.env (<CLIENT>_CLIENT_SECRET) at once, so nothing but Keycloak and .env knows it;
# 4. checks that the new secret gets a token and that the old one still does;
# 5. recreates the service that uses it and waits for its /health/ready;
# 6. revokes the old secret and checks that it no longer gets a token. With --keep-old it is left to expire by itself
#    within the hour (another copy of the service, or a developer's User Secrets, still on it).
#
# The keycloak service has no volume: recreating it imports the realm again with the secrets of platform/.env, so
# step 3 is what keeps the new secret. No secret is printed. Stops at the first failure; a failure after step 2 leaves
# the old secret valid until its hour ends, with the new one already in .env.
set -euo pipefail

client="${1:?usage: rotate-client-secret.sh <client-id> [--keep-old]  (e.g. channels, risk-evaluation)}"
keep_old=false
[[ "${2:-}" == "--keep-old" ]] && keep_old=true
policy="sentinel-service-secret-rotation"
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
admin() { curl -sf -H "Authorization: Bearer $admin_token" "$@"; }
client_url="$keycloak/admin/realms/sentinel/clients/$(admin "$keycloak/admin/realms/sentinel/clients?clientId=$client" |
  json '[0]["id"]')" || { echo "client $client not found in realm sentinel" >&2; exit 1; }

# Without the policy, a new secret would replace the old one at once and the service would fail to renew its token
# until it is recreated. A Keycloak started before the policy was added to the realm file needs to be recreated first.
admin "$keycloak/admin/realms/sentinel/client-policies/policies" |
  python3 -c "import sys, json; sys.exit(0 if any(p['name'] == '$policy' and p.get('enabled')
    for p in json.load(sys.stdin).get('policies', [])) else 1)" ||
  { echo "realm sentinel has no enabled $policy policy; recreate keycloak to import it" >&2; exit 1; }
[[ "$(token_status "$old_secret")" == 200 ]] ||
  { echo "the secret in platform/.env does not get a token for $client; nothing changed" >&2; exit 1; }

admin -o /dev/null -X POST "$client_url/client-secret" || { echo "could not generate a new secret for $client" >&2; exit 1; }
new_secret="$(admin "$client_url/client-secret" | json '["value"]')"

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

[[ "$(token_status "$new_secret")" == 200 ]] || { echo "the new secret does not get a token" >&2; exit 1; }
[[ "$(token_status "$old_secret")" == 200 ]] || { echo "the old secret was refused at once: no overlap" >&2; exit 1; }
echo "Keycloak: $client accepts the new secret, and the old one for 1 h."

# The compose service has the client's name. COMPOSE_FILE, when set, picks the compose files (for example a local
# override with memory limits).
compose=(docker compose --project-directory "$platform_dir")
[[ -n "${COMPOSE_FILE:-}" ]] || compose+=(-f "$platform_dir/docker-compose.yml")
"${compose[@]}" up -d --no-deps --force-recreate "$client"
port="$("${compose[@]}" port "$client" 8080 | sed 's/.*://')"
for _ in $(seq 1 60); do
  [[ "$(curl -s -o /dev/null -w '%{http_code}' "http://localhost:$port/health/ready")" == 200 ]] && break
  sleep 2
done
[[ "$(curl -s -o /dev/null -w '%{http_code}' "http://localhost:$port/health/ready")" == 200 ]] ||
  { echo "service $client is not ready after 2 min; the old secret stays valid until its hour ends" >&2; exit 1; }
echo "Service $client recreated with the new secret and ready."

if $keep_old; then
  echo "Old secret kept: it expires within 1 h."
  exit 0
fi
admin -o /dev/null -X DELETE "$client_url/client-secret/rotated" || { echo "could not revoke the old secret" >&2; exit 1; }
[[ "$(token_status "$old_secret")" != 200 ]] || { echo "the old secret still gets a token" >&2; exit 1; }
[[ "$(token_status "$new_secret")" == 200 ]] || { echo "the new secret no longer gets a token" >&2; exit 1; }
echo "Keycloak: old secret of $client revoked."
