#!/usr/bin/env bash
# Checks a running installation from the machine on which it runs, through the same address that
# people use: containers, certificate, headers, Nexus Admin, proxy, Meety, and a whole call between two
# users that it creates and deletes again. Prints PASS, WARN, FAIL or SKIP; ends with 0 if nothing
# failed. Shows no secrets.
#
# Usage: ./verify.sh            after "docker compose up -d --wait". Needs curl and python3
# It does not see whether sound and picture get through: try a call from another network.
set -uo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")" || exit 2
[ -f .env ] || { echo "There is no .env here. Start with ./setup.sh" >&2; exit 2; }

failed=0; warned=0
pass() { printf 'PASS  %s\n' "$1"; }
fail() { printf 'FAIL  %s\n' "$1"; failed=$((failed + 1)); }
warn() { printf 'WARN  %s\n' "$1"; warned=$((warned + 1)); }
skip() { printf 'SKIP  %s\n' "$1"; }

# The settings as Compose understands them, not as they stand in .env.
work="$(mktemp -d)"
trap 'clean_up' EXIT
clean_up() {
  [ -z "${stream:-}" ] || kill "$stream" 2>/dev/null
  for user in "${created[@]:-}"; do [ -z "$user" ] || ./nexus user delete "$user" --yes >/dev/null 2>&1; done
  rm -rf "$work"
}
created=()
docker compose config --format json > "$work/config.json" || exit 2
setting() { python3 -c 'import json,sys
value = json.load(open(sys.argv[1]))["services"]
for part in sys.argv[2:]: value = (value or {}).get(part, "")
print(value or "")' "$work/config.json" "$@"; }
field() { python3 -c 'import json,sys
value = json.load(sys.stdin)
for part in sys.argv[1:]: value = (value or {}).get(part)
print("" if value is None else value)' "$@" 2>/dev/null; }

url="$(setting nexus environment Nexus__PublicBaseUrl)"; url="${url%/}"
admin_url="$(setting nexus environment Nexus__Admin__PublicBaseUrl)"; admin_url="${admin_url%/}"
meety_url="$(setting nexus environment Nexus__Meety__PublicUrl)"; meety_url="${meety_url%/}"
host="$(sed -E 's#^https?://([^/:]+).*#\1#' <<<"$url")"
curl_options=(-s --max-time 10)
case "$host" in *.localhost) curl_options+=(-k) ;; esac # A certificate that Traefik made itself.
get() { curl "${curl_options[@]}" "$@"; }
status_of() { get -o /dev/null -w '%{http_code}' "$@"; }

echo "== Containers"
for service in $(docker compose config --services | sort); do
  state="$(docker compose ps "$service" --format '{{.State}} {{.Health}}' 2>/dev/null)"
  case "$state" in
    "running healthy" | "running ") pass "$service runs" ;;
    *) fail "$service: ${state:-does not run}. See: docker compose logs $service" ;;
  esac
done

echo "== $url"
# Traefik knows a container only a few seconds after it is healthy.
for _ in $(seq 1 20); do code="$(status_of "$url/health/ready")"; [ "$code" = 200 ] && break; sleep 1; done
if [ "$code" = 200 ]; then pass "answers, and the database is ready"
elif [ "$code" = 000 ]; then fail "no answer: $(curl "${curl_options[@]}" -S "$url/health/ready" 2>&1 | head -1)"
else fail "/health/ready answers $code"; fi
pass "version $(get "$url/version" | python3 -c 'import json,sys; v=json.load(sys.stdin); print(v["version"], "commit", v.get("commit"))' 2>/dev/null || echo unknown)"
get -D "$work/headers" "$url/" > "$work/page"
if grep -q 'id="root"' "$work/page"; then pass "hands out the web client"; else fail "does not hand out the web client"; fi
if grep -qi '^content-security-policy:' "$work/headers"; then pass "security headers arrive"; else fail "the proxy removes the security headers"; fi
case "$url" in https://*)
  if grep -qi '^strict-transport-security:' "$work/headers"; then pass "tells browsers to use HTTPS only"; else fail "Strict-Transport-Security is missing"; fi
  case "$host" in *.localhost) warn "the certificate was not checked (*.localhost)" ;; *) pass "the certificate is valid" ;; esac ;;
esac

echo "== Nexus Admin"
if [ -z "$admin_url" ]; then skip "switched off (NEXUS_ADMIN_URL is empty)"; else
  code="$(status_of "$url/admin/v1/status")"
  if [ "$code" = 404 ]; then pass "not at the address for users"; else fail "$url/admin/v1/status answers $code instead of 404: the proxy leads to the wrong port"; fi
  open="$(docker compose ps nexus --format json | python3 -c 'import json,sys
published = {p["URL"] for line in sys.stdin for p in json.loads(line)["Publishers"] if p["TargetPort"] == 8091 and p["PublishedPort"]}
print(" ".join(sorted(p for p in published if not p.startswith("127.") and p != "::1")))')"
  if [ -n "$open" ]; then fail "its port is open to everybody at $open. Remove NEXUS_ADMIN_BIND"; else pass "its port is open to this machine only"; fi
  code="$(status_of "$admin_url/admin/v1/status")"
  case "$admin_url $code" in
    *" 401") pass "$admin_url answers, and asks for a sign-in" ;;
    *" 403") warn "$admin_url is only for allowed networks, and this machine is in none. Try it from an allowed one" ;;
    *) fail "$admin_url/admin/v1/status answers $code instead of 401" ;;
  esac
  if grep -qE 'admin\.ipallowlist\.sourcerange": "[^"]*/0[,"]' "$work/config.json"; then
    warn "everybody may open $admin_url, and only passwords protect it. Safer: name your networks in NEXUS_ADMIN_ALLOWED_NETWORKS"
  fi
fi

echo "== Reverse proxy"
trusted="$(setting nexus environment Nexus__Proxy__TrustedNetworks__0)"
edge="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["networks"]["edge"]["name"])' "$work/config.json")"
subnets="$(docker network inspect "$edge" -f '{{range .IPAM.Config}}{{.Subnet}} {{end}}' 2>/dev/null | xargs)"
case "$url" in
  http://*) skip "none, because $url has no HTTPS" ;;
  *) fits="$(python3 -c 'import sys; from ipaddress import ip_network as n
trusted, own = n(sys.argv[1], False), [n(a) for a in sys.argv[2:]]
print("same" if trusted in own else "wide" if any(a.version == trusted.version and a.subnet_of(trusted) for a in own) else "other")' "${trusted:-0.0.0.0/32}" $subnets 2>/dev/null)"
     case "$fits" in
       same) pass "only $edge ($trusted) may say where a request comes from" ;;
       wide) warn "NEXUS_TRUSTED_PROXY_NETWORK=$trusted is wider than necessary. The network $edge is ${subnets%% *}" ;;
       *) fail "NEXUS_TRUSTED_PROXY_NETWORK=$trusted is not the network $edge: all people share one limit for signing in. Set it to ${subnets%% *}" ;;
     esac ;;
esac

echo "== Meety ($meety_url)"
status="$(./nexus status 2>&1)"
meety="$(sed -n 's/^Meety *//p' <<<"$status")"
case "$meety" in
  "") fail "Nexus gives no answer: $status" ;;
  *"does not answer"*) fail "Nexus does not reach it. Check NEXUS_MEETY_API_URL or NEXUS_MEETY_PUBLIC_URL" ;;
  *) pass "Nexus reaches it: $meety" ;;
esac
oldest=0.3.2
version="$(sed -nE 's/.*version ([0-9]+\.[0-9]+\.[0-9]+).*/\1/p' <<<"$meety")"
if [ -n "$version" ] && [ "$(printf '%s\n' "$oldest" "$version" | sort -V | head -1)" != "$oldest" ]; then
  warn "Meety $version is older than $oldest, the oldest version that Nexus supports. Update Meety"
fi

echo "== A call between two users"
api() { # method path token [body]
  get -X "$1" "$url/api/v1/$2" ${3:+-H "Authorization: Bearer $3"} ${4:+-H "Content-Type: application/json" -d "$4"}
}
# Not the name of a person, and different each time, so that nothing of the installation is touched.
mark="check-$(od -An -N3 -tx1 /dev/urandom | tr -d ' \n')"
sign_in() { # login name; prints the token
  ./nexus user create "$1" --name "Deployment check" >/dev/null || return 1
  local code; code="$(./nexus code create "$1" | sed -nE 's/^Code for .*: (.*)$/\1/p')"
  api POST devices "" "{\"code\":\"$code\",\"deviceName\":\"verify.sh\"}" | field token
}
created=("$mark-a" "$mark-b")
caller="$(sign_in "$mark-a")"; recipient="$(sign_in "$mark-b")"
if [ -z "$caller" ] || [ -z "$recipient" ]; then fail "two users could not sign in with a code"; else
  pass "two users sign in with a code"
  curl "${curl_options[@]}" --max-time 60 -N "$url/api/v1/events" -H "Authorization: Bearer $recipient" > "$work/events" & stream=$!
  until_event() { for _ in $(seq 1 30); do grep -q "^event: $1" "$work/events" && return 0; sleep 0.1; done; return 1; }
  if until_event sync; then pass "news arrive at once"; else fail "news do not arrive: the reverse proxy collects them. Switch its buffering off for /api/v1/events"; fi

  id="$(api GET me "$recipient" | field user id)"
  call="$(api POST calls "$caller" "{\"requestId\":\"$(python3 -c 'import uuid; print(uuid.uuid4())')\",\"userId\":\"$id\",\"type\":\"audio\"}" | field call id)"
  if [ -n "$call" ] && until_event call; then pass "a call starts, and the other side is told"; else fail "a call does not reach the other side"; fi
  api POST "calls/$call/accept" "$recipient" >/dev/null
  for _ in $(seq 1 60); do
    answer="$(api GET "calls/$call" "$caller")"; state="$(field call state <<<"$answer")"
    [ "$state" = ready ] || [ "$state" = failed ] && break
    sleep 0.5
  done
  link="$(api POST "calls/$call/join" "$caller" | field url)"
  if [ "$state" != ready ]; then
    fail "there is no meeting for the call (${state:-no answer}, $(field call failure <<<"$answer")). See: docker compose logs nexus"
  elif [[ "$link" != "$meety_url"/* ]]; then fail "the link does not lead to $meety_url"
  else
    pass "Meety creates a meeting for the call"
    code="$(status_of "$link")"
    if [ "$code" = 200 ]; then pass "the link opens at $meety_url"; else fail "the link to the meeting answers $code"; fi
  fi
  api POST "calls/$call/hang-up" "$caller" >/dev/null
fi

echo
echo "$failed failed, $warned warnings"
[ "$failed" -eq 0 ]
