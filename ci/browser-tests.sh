# Runs the browser tests against a running Nexus. Read by ci/apphost-check.sh and ci/image-check.sh,
# which define "nexus" (runs a command of the server) and "expect" (compares two values).
#
#   NEXUS_CHECK_BROWSER=container  Chromium, Firefox and WebKit of the Playwright image, instead of the
#                                  local Chromium (npx playwright install chromium)
# shellcheck shell=bash

# Also needs Docker and openssl. LiveKit's SDK for the example client is made for Python 3.12.
#
# Usage: browser_tests <address> <address of Nexus Admin> <address of Meety>
browser_tests() {
  local web="$1" admin="$2" meety="$3" results work python codes=() link browser status=0
  code_for() {
    nexus user create "$1" >&2 || true # There since an earlier check, if the database was kept.
    nexus code create "$1" | sed -nE 's/^Code for .*: (.*)$/\1/p'
  }
  NEXUS_E2E_CODE="$(code_for stack-check)"
  NEXUS_E2E_CALL_CODES="$(code_for stack-check-caller) $(code_for stack-check-recipient)"
  NEXUS_E2E_CONNECTION_CODES="$(code_for stack-check-friend) $(code_for stack-check-traveller)"
  NEXUS_E2E_PROGRAM_CODES="$(code_for stack-check-person) $(code_for stack-check-program) $(code_for stack-check-doorbell)"
  NEXUS_E2E_CONTACT_CODES="$(code_for stack-check-mate) $(code_for stack-check-pal)"
  for browser in chromium firefox webkit; do
    codes+=("$(code_for "stack-check-$browser-caller")" "$(code_for "stack-check-$browser-recipient")")
  done
  NEXUS_E2E_TAB_CODES="${codes[*]}"
  expect "one-time codes" "14 29 29 44 29 89" \
    "${#NEXUS_E2E_CODE} ${#NEXUS_E2E_CALL_CODES} ${#NEXUS_E2E_CONNECTION_CODES} ${#NEXUS_E2E_PROGRAM_CODES} ${#NEXUS_E2E_CONTACT_CODES} ${#NEXUS_E2E_TAB_CODES}"
  # There since an earlier check, or new.
  link="$( (nexus admin reset stack-check 2>/dev/null || nexus admin create stack-check) | sed -nE 's/.*(http[^ ]+#setup=[^ ]+).*/\1/p')"
  expect "setup link" "$admin/#setup=" "${link%%=*}="

  results="$(mktemp -d)"
  work="$(mktemp -d)"
  openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=127.0.0.1 \
    -keyout "$work/key" -out "$work/cert" 2>/dev/null
  cat "$work/key" "$work/cert" >"$work/both.pem"
  export NEXUS_E2E_URL="$web" NEXUS_E2E_ADMIN_LINK="$link" NEXUS_E2E_MEETY_PUBLIC_URL="$meety"
  export NEXUS_E2E_CODE NEXUS_E2E_CALL_CODES NEXUS_E2E_CONNECTION_CODES NEXUS_E2E_PROGRAM_CODES NEXUS_E2E_CONTACT_CODES NEXUS_E2E_TAB_CODES
  (
    cd "$root/src/Meety.Nexus.E2E" || exit 1
    npm ci --no-audit >/dev/null
    python="$PWD/node_modules/.python"
    docker run --rm --user "$(id -u):$(id -g)" -e HOME=/tmp -v "$PWD:$PWD" -w "$PWD" python:3.12-slim \
      pip install --quiet --disable-pip-version-check --no-cache-dir --target "$python" -r requirements.txt
    if [ "${NEXUS_CHECK_BROWSER:-}" = container ]; then
      playwright="$(sed -nE 's/.*"@playwright\/test": "([^"]+)".*/\1/p' package.json)"
      docker run --rm --network host --ipc host --user "$(id -u):$(id -g)" -e HOME=/tmp \
        $(compgen -e | sed -n 's/^NEXUS_E2E_/-e &/p') -e NEXUS_E2E_CERTIFICATE=/certificate/both.pem \
        -e PYTHONPATH=/work/node_modules/.python -e NEXUS_E2E_EXAMPLE=/example/example-client.py -v "$root/doc/api:/example:ro" \
        -v "$PWD:/work:ro" -v "$results:/results" -v "$work:/certificate:ro" -w /work "mcr.microsoft.com/playwright:v$playwright-noble" \
        node_modules/.bin/playwright test --reporter=line --output /results/run
    else
      PYTHONPATH="$python" NEXUS_E2E_EXAMPLE="$root/doc/api/example-client.py" \
        npx playwright test --project=chromium --reporter=line --output "$results"
    fi
  ) || { status=1; echo "FAIL  see $results"; }
  rm -rf "$work"
  return "$status"
}
