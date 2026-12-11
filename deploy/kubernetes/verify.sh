#!/usr/bin/env bash
# Checks an installation from outside, by its public names: certificates, database, version, headers, and that
# Nexus Admin is only where it belongs. Prints PASS, WARN or FAIL; ends with 0 if nothing failed. Needs curl.
#
# Usage: ./verify.sh nexus.your-domain.org [nexus-admin.your-domain.org]
# It makes no call: do that with two people in two browsers.
set -uo pipefail
nexus="${1:?usage: $0 <name of Nexus> [name of Nexus Admin]}"; admin="${2:-}"
failed=0
pass() { printf 'PASS  %s\n' "$1"; }
fail() { printf 'FAIL  %s\n' "$1"; failed=$((failed + 1)); }
warn() { printf 'WARN  %s\n' "$1"; }
status_of() { curl -s --max-time 10 -o /dev/null -w '%{http_code}' "$1"; }

code="$(status_of "https://$nexus/health/ready")"
case "$code" in
  200) pass "https://$nexus answers, with a valid certificate, and the database is ready" ;;
  000) fail "no answer: $(curl -sS --max-time 10 "https://$nexus/health/ready" 2>&1 | head -1)" ;;
  *) fail "https://$nexus/health/ready answers $code" ;;
esac
version="$(curl -s --max-time 10 "https://$nexus/version" | sed -nE 's/.*"version": ?"([^"]+)".*/\1/p')"
[ -z "$version" ] || pass "version $version"
headers="$(curl -s --max-time 10 -D - -o /dev/null "https://$nexus/")"
if grep -qi '^content-security-policy:' <<<"$headers" && grep -qi '^strict-transport-security:' <<<"$headers"; then
  pass "security headers arrive"
else fail "security headers are missing"; fi

code="$(status_of "https://$nexus/admin/v1/status")"
if [ "$code" = 404 ]; then pass "Nexus Admin is not at the address for users"; else
  fail "https://$nexus/admin/v1/status answers $code instead of 404: the Ingress leads to the wrong port"
fi
if [ -n "$admin" ]; then
  code="$(status_of "https://$admin/admin/v1/status")"
  case "$code" in
    401) pass "https://$admin asks for a sign-in"
         warn "this computer may open Nexus Admin. If strangers may, too, only passwords protect it" ;;
    403) pass "https://$admin refuses this computer. Try it from an allowed network" ;;
    *) fail "https://$admin/admin/v1/status answers $code instead of 401 or 403" ;;
  esac
fi

[ "$failed" -eq 0 ]
