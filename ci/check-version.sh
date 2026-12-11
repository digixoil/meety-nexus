#!/usr/bin/env bash
# Fails if a release tag does not fit the code: the version of the build, the changelog, the version in
# the presets of deploy/compose and in deploy/kubernetes, and the versions in README.md and the text for Docker Hub.
#
# Usage: ci/check-version.sh <git tag>
set -euo pipefail

tag="${1:?git tag required}"
cd "$(dirname "${BASH_SOURCE[0]}")/.."
version="$(dotnet msbuild src/Meety.Nexus.Server/Meety.Nexus.Server.csproj -getProperty:Version)"
[ "$tag" = "v$version" ] || { echo "The build has version $version, not ${tag#v} (src/Directory.Build.props)" >&2; exit 1; }
if [[ "$version" == *-* ]]; then
  echo "$tag fits the build. Nothing else is checked for a pre-release"
  exit 0
fi

grep -q "^## \[${version//./\\.}\] - " CHANGELOG.md || { echo "CHANGELOG.md has no section for $version" >&2; exit 1; }
others="$(grep -HnoE 'NEXUS_VERSION=[0-9][^ ]*|newTag: [0-9][^ ]*|meety-nexus(:|/blob/v|/tree/v|/v)[0-9]+\.[0-9]+\.[0-9]+|--branch v[0-9.]+' \
  deploy/compose/presets/*.env.example deploy/kubernetes/base/nexus.yaml deploy/kubernetes/overlays/example/kustomization.yaml deploy/dockerhub/README.md README.md | grep -vE "[=:v ]${version//./\\.}\$" || true)"
[ -z "$others" ] || { printf 'These name another version than %s:\n%s\n' "$version" "$others" >&2; exit 1; }
echo "$tag fits the build, the changelog, the presets, the Kubernetes example and the text for Docker Hub"
