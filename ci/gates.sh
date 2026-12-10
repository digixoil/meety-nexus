#!/usr/bin/env bash
# Quality gates: the same script runs locally and in CI.
#
# Usage: ci/gates.sh [all|dotnet|web] [branch] [repository-url]
#   dotnet  restore (locked), build, format check, tests. Needs the .NET SDK and a PostgreSQL for the
#           tests: Docker, or a server named by NEXUS_IT_POSTGRES
#   web     npm ci, format check, lint, type check, unit tests, production build, audit; type check
#           of the browser tests (ci/apphost-check.sh runs them)
set -euo pipefail

section="${1:-all}"
branch="${2:-}"
repository_url="${3:-}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

step() { printf '\n== %s\n' "$1"; }

run_dotnet() {
  cd "$root/src"
  local props=(-p:ContinuousIntegrationBuild=true)
  [ -n "$branch" ] && props+=("-p:SourceBranch=$branch")
  [ -n "$repository_url" ] && props+=("-p:RepositoryUrl=$repository_url")
  step "dotnet restore (locked)"; dotnet restore Meety.Nexus.slnx --locked-mode
  step "dotnet build";            dotnet build Meety.Nexus.slnx -c Release --no-restore "${props[@]}"
  step "dotnet format";           dotnet format Meety.Nexus.slnx --verify-no-changes --no-restore
  step "dotnet test";             dotnet test --solution Meety.Nexus.slnx -c Release --no-build
  # Tests, CI and the development stack run the same PostgreSQL.
  step "PostgreSQL image pins agree"
  local pins
  # The AppHost writes image and tag as two values.
  pins="$(grep -rhoE 'postgres(:|", ")[0-9][0-9.]*' "$root/.woodpecker" "$root/src" --include='*.yaml' --include='*.cs' \
    | sed 's/", "/:/' | sort -u)"
  if [ "$(printf '%s\n' "$pins" | grep -c .)" -ne 1 ]; then
    printf 'PostgreSQL images differ:\n%s\n' "$pins" >&2
    exit 1
  fi
  echo "$pins"
}

run_web() {
  cd "$root/src/Meety.Nexus.Web"
  step "npm ci";     npm ci --no-audit
  step "format";     npm run format:check
  step "lint";       npm run lint
  step "typecheck";  npm run typecheck
  step "unit tests"; npm test
  step "build";      npx vite build --outDir dist
  step "npm audit";  npm audit --omit=dev --audit-level=high
  cd "$root/src/Meety.Nexus.E2E"
  step "browser tests: npm ci";    npm ci --no-audit
  step "browser tests: typecheck"; npm run typecheck
}

case "$section" in
  all)    run_dotnet; run_web ;;
  dotnet) run_dotnet ;;
  web)    run_web ;;
  *)      echo "unknown section: $section (all|dotnet|web)" >&2; exit 2 ;;
esac

step "gates passed ($section)"
