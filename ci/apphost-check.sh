#!/usr/bin/env bash
# Check of the development stack (Aspire AppHost): starts it in the background as a developer would,
# checks it from outside, lets browsers talk to each other, stops it and checks that nothing is
# left behind. Run it after changing src/Meety.Nexus.AppHost or an image version. Needs Docker, the
# .NET SDK and Node.js; not part of CI, which only builds the AppHost.
#
# Usage: ci/apphost-check.sh
#   Meety__Image, Meety__Tag       another Meety image
#   Meety__ApiUrl, Meety__PublicUrl, Meety__ApiKey
#                                  a Meety that runs already
#   NEXUS_CHECK_BROWSER=container  use Chromium, Firefox and WebKit of the Playwright image instead
#                                  of the local Chromium (npx playwright install chromium)
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"
version="$(sed -nE 's/.*"Aspire.Hosting.AppHost" Version="([^"]+)".*/\1/p' src/Directory.Packages.props)"
web=http://127.0.0.1:5183
admin=http://127.0.0.1:5184
server=http://127.0.0.1:8090
meety="${Meety__ApiUrl:-http://127.0.0.1:8180}"
meety_public="${Meety__PublicUrl:-$meety}"
status=0

export ASPIRE_CLI_TELEMETRY_OPTOUT=true DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
# The Aspire CLI of the AppHost's version, without installing it. It refuses to work with CI set.
aspire() { env -u CI dotnet dnx --yes "aspire.cli@$version" -- "$@" --nologo --non-interactive; }
status_of() { curl -s -o /dev/null -w '%{http_code}' "$@" || true; }
expect() { if [ "$2" = "$3" ]; then echo "ok    $1 ($3)"; else echo "FAIL  $1: expected $2, got $3"; status=1; fi; }
# Containers by port: their names are not only ours.
containers() { for port in 5442 8180 7980; do docker ps -aq --filter "publish=$port"; done; }

all_gone() { [ -z "$(containers)" ] && [ "$(status_of "$web/")" = 000 ] && [ "$(status_of "$server/version")" = 000 ]; }
# "aspire stop" returns early: after a meeting LiveKit needs a while to end.
until_gone() { for _ in $(seq 1 120); do all_gone && return 0; sleep 1; done; return 1; }

if ! all_gone && echo "Waiting for the ports of the development stack" && ! until_gone; then
  echo "The development stack, or something else on its ports, is running. Stop it first." >&2
  exit 2
fi

certificate=""
trap 'aspire stop >/dev/null 2>&1 || true; [ -z "$certificate" ] || rm -rf "$certificate"' EXIT

printf '== start (Aspire %s)\n' "$version"
aspire start
aspire wait web --status healthy --timeout 300
aspire wait admin --status healthy --timeout 60

printf '\n== every part answers\n'
expect "web page from Vite" 200 "$(status_of "$web/")"
expect "server ready (database reachable)" 200 "$(status_of "$server/health/ready")"
expect "server through Vite" 200 "$(status_of "$web/version")"
expect "Nexus Admin" 200 "$(status_of "$admin/")"
expect "Nexus Admin refuses strangers" 401 "$(status_of "$admin/admin/v1/status")"
expect "no administration at the port for users" 404 "$(status_of "$server/admin/v1/status")"
expect "Meety alive" 200 "$(status_of "$meety/health/live")"
expect "integration API refuses a missing key" 401 "$(status_of -X POST "$meety/integration/v1/meetings")"

printf '\n== the operator creates users and codes\n'
nexus() { dotnet run --no-build --project src/Meety.Nexus.Server -- "$@"; }
code_for() {
  nexus user create "$1" >&2 || true # There since an earlier check; the database stays.
  nexus code create "$1" | sed -nE 's/^Code for .*: (.*)$/\1/p'
}
code="$(code_for stack-check)"
call_codes="$(code_for stack-check-caller) $(code_for stack-check-recipient)"
connection_codes="$(code_for stack-check-friend) $(code_for stack-check-traveller)"
tab_codes=""
for browser in chromium firefox webkit; do
  tab_codes+=" $(code_for "stack-check-$browser-caller") $(code_for "stack-check-$browser-recipient")"
done
tab_codes="${tab_codes# }"
expect "one-time codes" "14 29 29 89" "${#code} ${#call_codes} ${#connection_codes} ${#tab_codes}"

# There since an earlier check, or new.
admin_link="$( (nexus admin reset stack-check 2>/dev/null || nexus admin create stack-check) | sed -nE 's/.*(http[^ ]+#setup=[^ ]+).*/\1/p')"
expect "setup link" "$admin/#setup=" "${admin_link%%=*}="

printf '\n== telemetry reaches the dashboard, without connection strings\n'
spans=""
for _ in $(seq 1 20); do
  spans="$(aspire otel spans server --format Json 2>/dev/null || true)"
  [[ "$spans" == *nexus.database.start* && "$spans" == *'INSERT INTO instance'* && "$spans" == */version* ]] && break
  sleep 1
done
for wanted in nexus.database.start 'INSERT INTO instance' /version; do
  if grep -qF -- "$wanted" <<<"$spans"; then echo "ok    $wanted"; else echo "FAIL  no trace with: $wanted"; status=1; fi
done
if grep -qiE '(password|username)=' <<<"$spans"; then echo "FAIL  a trace holds a connection string"; status=1; else echo "ok    no connection string"; fi

printf '\n== browsers sign in; people call each other, meet, and lose the connection\n'
export NEXUS_E2E_URL="$web" NEXUS_E2E_CODE="$code" NEXUS_E2E_CALL_CODES="$call_codes"
export NEXUS_E2E_CONNECTION_CODES="$connection_codes" NEXUS_E2E_TAB_CODES="$tab_codes"
export NEXUS_E2E_MEETY_PUBLIC_URL="$meety_public" NEXUS_E2E_ADMIN_LINK="$admin_link"
results="$(mktemp -d)"
certificate="$(mktemp -d)"
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=127.0.0.1 \
  -keyout "$certificate/key" -out "$certificate/cert" 2>/dev/null
cat "$certificate/key" "$certificate/cert" >"$certificate/both.pem"
(
  cd src/Meety.Nexus.E2E
  npm ci --no-audit >/dev/null
  if [ "${NEXUS_CHECK_BROWSER:-}" = container ]; then
    playwright="$(sed -nE 's/.*"@playwright\/test": "([^"]+)".*/\1/p' package.json)"
    docker run --rm --network host --ipc host --user "$(id -u):$(id -g)" -e HOME=/tmp \
      -e NEXUS_E2E_URL -e NEXUS_E2E_CODE -e NEXUS_E2E_CALL_CODES -e NEXUS_E2E_CONNECTION_CODES -e NEXUS_E2E_TAB_CODES -e NEXUS_E2E_MEETY_PUBLIC_URL -e NEXUS_E2E_ADMIN_LINK \
      -e NEXUS_E2E_CERTIFICATE=/certificate/both.pem \
      -v "$PWD:/work:ro" -v "$results:/results" -v "$certificate:/certificate:ro" -w /work "mcr.microsoft.com/playwright:v$playwright-noble" \
      node_modules/.bin/playwright test --reporter=line --output /results/run
  else
    npx playwright test --project=chromium --reporter=line --output "$results"
  fi
) || { status=1; echo "FAIL  see $results"; }

printf '\n== PostgreSQL stops for a while; the server waits for it and goes on\n'
until_status() { for _ in $(seq 1 60); do [ "$(status_of "$2")" = "$1" ] && break; sleep 0.5; done; status_of "$2"; }
process() { ss -ltnpH 'sport = :8090' | grep -oE 'pid=[0-9]+' | sort -u; }
before="$(process)"
aspire resource database stop >/dev/null
expect "not ready without PostgreSQL" 503 "$(until_status 503 "$server/health/ready")"
expect "alive all the same" 200 "$(status_of "$server/health/live")"
aspire resource database start >/dev/null
expect "ready again" 200 "$(until_status 200 "$server/health/ready")"
expect "still the same process" "${before:-a process}" "$(process)"

printf '\n== stop; nothing is left behind\n'
aspire stop >/dev/null
until_gone || true
expect "containers removed" "" "$(containers)"
expect "Vite stopped" "000 000" "$(status_of "$web/") $(status_of "$admin/")"
expect "server stopped" 000 "$(status_of "$server/version")"

exit "$status"
